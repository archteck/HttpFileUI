using ArchTeck.AppKit.Updates;
using HttpFileUI.Core.Models;
using HttpFileUI.Core.Services;
using HttpFileUI.Services;
using HttpFileUI.ViewModels;

namespace HttpFileUI.Tests;

public sealed class MainWindowViewModelTests : IDisposable
{
    private readonly TempDir _temp = new();
    private readonly FakeSender _sender = new();
    private readonly string _repo;
    private readonly string _http;

    public MainWindowViewModelTests()
    {
        _repo = _temp.Create("repos");
        _temp.Write("repos/Bookstore.Api/Bookstore.Api.csproj", """
            <Project Sdk="Microsoft.NET.Sdk.Web">
              <PropertyGroup><UserSecretsId>bookstore-api</UserSecretsId></PropertyGroup>
            </Project>
            """);
        _temp.Write("usersecrets/bookstore-api/secrets.json", """{ "Bookstore": { "ApiKey": "example-only-key" } }""");
        _temp.Write("repos/Bookstore.Api/http-client.env.json", """
            {
              "$shared": { "HostAddress": "https://localhost:5001" },
              "dev": { "ApiKey": { "provider": "AspnetUserSecrets", "secretName": "Bookstore:ApiKey" } },
              "staging": { "HostAddress": "https://staging.bookstore.example" }
            }
            """);
        _http = _temp.Write("repos/Bookstore.Api/Bookstore.Api.http", """
            # @name login
            POST {{HostAddress}}/token
            X-Api-Key: {{ApiKey}}

            ###
            GET {{HostAddress}}/books
            Authorization: Bearer {{login.response.body.$.token}}

            ###
            """.Replace("\n", "\r\n", StringComparison.Ordinal));
        _temp.Write("repos/Other/other.http", "GET https://bookstore.example/\n");
    }

    public void Dispose() => _temp.Dispose();

    private MainWindowViewModel CreateViewModel() =>
        new(new NoUpdates(), new SettingsStore(Path.Combine(_temp.Root, "settings.json")), _sender,
            new SecretResolver(Path.Combine(_temp.Root, "usersecrets")));

    private async Task<MainWindowViewModel> OpenAsync()
    {
        var vm = CreateViewModel();
        await vm.InitializeAsync();
        vm.RootFolder = _repo;
        vm.ScanCommand.Execute(null);
        vm.SelectedFile = vm.Files.Single(f => f.Path == _http);
        return vm;
    }

    [Fact]
    public async Task Finds_files_requests_and_environments()
    {
        var vm = await OpenAsync();

        Assert.Equal(2, vm.Files.Count);
        Assert.Equal(_http, vm.FilePath);
        Assert.Equal(["login", "/books"], vm.Requests.Select(r => r.Title.Replace("{{HostAddress}}", string.Empty, StringComparison.Ordinal)));
        Assert.Equal([MainWindowViewModel.NoEnvironment, "dev", "staging"], vm.EnvironmentNames);
        Assert.Equal("dev", vm.SelectedEnvironment);
        Assert.False(vm.IsDirty);
    }

    [Fact]
    public async Task Sends_with_secrets_hidden_and_chains_named_requests()
    {
        var vm = await OpenAsync();
        _sender.Next = new ReceivedResponse
        {
            StatusCode = 200,
            ReasonPhrase = "OK",
            Version = "HTTP/1.1",
            Headers = [new HeaderValue("Content-Type", "application/json")],
            Body = """{"token":"example-token"}"""u8.ToArray(),
        };

        vm.SelectedRequest = vm.Requests[0];
        await vm.SendCommand.ExecuteAsync(null);

        var sent = _sender.Sent.Single();
        Assert.Equal("https://localhost:5001/token", sent.Url);
        Assert.Equal("example-only-key", sent.HeaderValue("X-Api-Key"));
        Assert.Equal("200 OK", vm.ResponseStatus);
        Assert.True(vm.ResponseIsGood);
        Assert.Contains("\"token\": \"example-token\"", vm.ResponseBody, StringComparison.Ordinal);
        Assert.DoesNotContain("example-only-key", vm.RequestText, StringComparison.Ordinal);
        Assert.Contains("X-Api-Key: ••••••", vm.RequestText, StringComparison.Ordinal);
        Assert.Contains(vm.UsedVariables, v => v.Name == "ApiKey" && v.Value.Contains("hidden", StringComparison.Ordinal));
        Assert.DoesNotContain("example-only-key", File.ReadAllText(Path.Combine(_temp.Root, "settings.json")), StringComparison.Ordinal);

        vm.SetCaretLine(6);
        Assert.Equal(vm.Requests[1], vm.SelectedRequest);
        await vm.SendCommand.ExecuteAsync(null);
        Assert.Equal("Bearer example-token", _sender.Sent[1].HeaderValue("Authorization"));
    }

    [Fact]
    public async Task Problems_stop_the_request()
    {
        var vm = await OpenAsync();
        vm.EnvironmentIndex = 2; // staging: no ApiKey
        vm.SelectedRequest = vm.Requests[1];
        await vm.SendCommand.ExecuteAsync(null);

        Assert.Empty(_sender.Sent);
        Assert.Contains("send the request named \"login\" first", vm.ProblemText, StringComparison.Ordinal);

        vm.SelectedRequest = vm.Requests[0];
        await vm.SendCommand.ExecuteAsync(null);
        Assert.Contains("Unknown variable {{ApiKey}} in environment \"staging\".", vm.ProblemText, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Failed_sends_show_the_reason()
    {
        var vm = await OpenAsync();
        _sender.Error = new HttpSendException("Couldn't connect to localhost:5001. Is it running?");
        vm.SelectedRequest = vm.Requests[0];
        await vm.SendCommand.ExecuteAsync(null);

        Assert.Equal("Failed", vm.ResponseStatus);
        Assert.True(vm.ResponseIsBad);
        Assert.Equal("Couldn't connect to localhost:5001. Is it running?", vm.ProblemText);
    }

    [Fact]
    public async Task Edits_are_parsed_and_saved_with_the_files_line_endings()
    {
        var vm = await OpenAsync();
        vm.EditorText = vm.EditorText + "\nDELETE {{HostAddress}}/books/1\n";

        Assert.True(vm.IsDirty);
        Assert.Equal(3, vm.Requests.Count);
        Assert.EndsWith(" •", vm.FileTitle, StringComparison.Ordinal);

        await vm.SaveCommand.ExecuteAsync(null);
        Assert.False(vm.IsDirty);
        var text = File.ReadAllText(_http);
        Assert.EndsWith("DELETE {{HostAddress}}/books/1\r\n", text, StringComparison.Ordinal);
        Assert.DoesNotContain("\r\r", text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Leaving_unsaved_changes_asks_first()
    {
        var vm = await OpenAsync();
        var answers = new Queue<int>([2, 1]);
        vm.Ask = (_, _, _) => Task.FromResult(answers.Dequeue());
        vm.EditorText += "\n# changed";
        var other = vm.Files.Single(f => f.Path != _http);

        vm.SelectedFile = other; // Cancel
        await Task.Delay(50, TestContext.Current.CancellationToken);
        Assert.Equal(_http, vm.FilePath);
        Assert.True(vm.IsDirty);

        vm.SelectedFile = other; // Don't save
        await Task.Delay(50, TestContext.Current.CancellationToken);
        Assert.EndsWith("other.http", vm.FilePath, StringComparison.Ordinal);
        Assert.DoesNotContain("# changed", File.ReadAllText(_http), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Settings_are_remembered_without_values()
    {
        var vm = await OpenAsync();
        vm.EnvironmentIndex = 2;
        vm.FollowRedirects = false;
        vm.SetTimeoutCommand.Execute("30");

        var again = CreateViewModel();
        await again.InitializeAsync();
        Assert.Equal(_http, again.FilePath);
        Assert.Equal("staging", again.SelectedEnvironment);
        Assert.False(again.FollowRedirects);
        Assert.Equal(30, again.TimeoutSeconds);
        Assert.False(again.CurrentSendOptions().FollowRedirects);
    }

    [Fact]
    public async Task Curl_has_the_real_values()
    {
        var vm = await OpenAsync();
        vm.SelectedRequest = vm.Requests[0];
        var curl = vm.BuildCurl();
        Assert.NotNull(curl);
        Assert.Contains("-H 'X-Api-Key: example-only-key'", curl, StringComparison.Ordinal);
    }

    [Fact]
    public void Sizes_and_durations()
    {
        Assert.Equal("512 B", MainWindowViewModel.FormatSize(512));
        Assert.Equal("1.5 KB", MainWindowViewModel.FormatSize(1536));
        Assert.Equal("2.0 MB", MainWindowViewModel.FormatSize(2 * 1024 * 1024));
        Assert.Equal("42 ms", MainWindowViewModel.FormatDuration(TimeSpan.FromMilliseconds(42)));
        Assert.Equal("1.50 s", MainWindowViewModel.FormatDuration(TimeSpan.FromMilliseconds(1500)));
    }

    private sealed class FakeSender : IHttpSender
    {
        public List<PreparedRequest> Sent { get; } = [];

        public ReceivedResponse Next { get; set; } = new() { StatusCode = 204, ReasonPhrase = "No Content" };

        public HttpSendException? Error { get; set; }

        public Task<ReceivedResponse> SendAsync(PreparedRequest request, SendOptions options, CancellationToken ct = default)
        {
            Sent.Add(request);
            return Error is { } error ? Task.FromException<ReceivedResponse>(error) : Task.FromResult(Next);
        }
    }

    private sealed class NoUpdates : IUpdateService
    {
        public Task<ReleaseInfo?> GetLatestReleaseAsync(CancellationToken ct = default) => Task.FromResult<ReleaseInfo?>(null);

        public bool IsUpdateAvailable(Version latest) => false;

        public Task<string> DownloadAssetAsync(string url, IProgress<double>? progress = null, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public string ExtractToNewFolder(string zipPath, string? versionLabel = null) => throw new NotSupportedException();

        public bool StartUpdaterAndExit(string extractedDir) => throw new NotSupportedException();
    }
}
