using HttpFileUI.Core.Models;
using HttpFileUI.Core.Services;

namespace HttpFileUI.Tests;

public sealed class EnvironmentTests : IDisposable
{
    private readonly TempDir _temp = new();

    public void Dispose() => _temp.Dispose();

    [Fact]
    public void Finds_the_nearest_folder_with_environment_files()
    {
        _temp.Write("repo/http-client.env.json", "{}");
        var http = _temp.Write("repo/src/Api/requests/books.http", "GET https://example.com");
        Assert.Equal(Path.Combine(_temp.Root, "repo"), EnvironmentLoader.FindDirectory(http));

        _temp.Write("repo/src/Api/http-client.env.json.user", "{}");
        Assert.Equal(Path.Combine(_temp.Root, "repo", "src", "Api"), EnvironmentLoader.FindDirectory(http));
    }

    [Fact]
    public void User_and_private_files_override_and_named_environments_beat_shared()
    {
        _temp.Write("http-client.env.json", """
            {
              // comments are fine
              "$shared": { "HostAddress": "https://localhost:5001", "Path": "/books", "Retries": 3 },
              "dev": { "Path": "/books/dev" },
              "staging": { "HostAddress": "https://staging.bookstore.example", },
            }
            """);
        _temp.Write("http-client.private.env.json", """{ "dev": { "Token": "private-token" } }""");
        _temp.Write("http-client.env.json.user", """
            { "$shared": { "Path": "/user-shared" }, "dev": { "Token": "user-token" }, "local": { "HostAddress": "http://localhost:8080" } }
            """);

        var set = EnvironmentLoader.Load(_temp.Root);
        Assert.Equal(["dev", "staging", "local"], set.Names);
        Assert.Empty(set.Errors);
        Assert.Equal(3, set.Files.Count);

        var dev = set.Resolve("dev");
        Assert.Equal("https://localhost:5001", dev["HostAddress"].Text);
        Assert.Equal("/books/dev", dev["Path"].Text);
        Assert.Equal("user-token", dev["Token"].Text);
        Assert.Equal("3", dev["Retries"].Text);

        var staging = set.Resolve("staging");
        Assert.Equal("https://staging.bookstore.example", staging["HostAddress"].Text);
        Assert.Equal("/user-shared", staging["Path"].Text);

        Assert.Equal("/user-shared", set.Resolve(null)["Path"].Text);
    }

    [Fact]
    public void Secrets_are_read_as_references()
    {
        var values = EnvironmentLoader.Parse("""
            { "dev": {
                "ApiKey": { "provider": "AspnetUserSecrets", "secretName": "Bookstore:ApiKey" },
                "Vault": { "provider": "AzureKeyVault", "secretName": "key", "resourceId": "/subscriptions/x" },
                "Dpapi": { "provider": "Encrypted", "value": "AQAA" }
            } }
            """, "test");

        var dev = values["dev"];
        Assert.Equal(new SecretReference("AspnetUserSecrets", "Bookstore:ApiKey", null, null), dev["ApiKey"].Secret);
        Assert.Equal("AzureKeyVault", dev["Vault"].Secret!.Provider);
        Assert.Equal("AQAA", dev["Dpapi"].Secret!.Value);
    }

    [Fact]
    public void Bad_json_is_reported_not_thrown()
    {
        _temp.Write("http-client.env.json", "{ not json");
        var set = EnvironmentLoader.Load(_temp.Root);
        Assert.Single(set.Errors);
        Assert.Empty(set.Names);
    }

    [Fact]
    public void User_secrets_are_found_from_the_project_next_to_the_environment_file()
    {
        var secretsRoot = _temp.Create("usersecrets");
        _temp.Write("usersecrets/bookstore-123/secrets.json", """{ "Bookstore": { "ApiKey": "key-from-secrets" }, "Flat:Value": "flat" }""");
        _temp.Write("repo/Bookstore.Api/Bookstore.Api.csproj", """
            <Project Sdk="Microsoft.NET.Sdk.Web">
              <PropertyGroup><UserSecretsId>bookstore-123</UserSecretsId></PropertyGroup>
            </Project>
            """);
        var envDir = Path.Combine(_temp.Root, "repo", "Bookstore.Api");
        var resolver = new SecretResolver(secretsRoot);

        Assert.Equal("key-from-secrets", resolver.Resolve(new SecretReference("AspnetUserSecrets", "Bookstore:ApiKey", null, null), envDir));
        Assert.Equal("flat", resolver.Resolve(new SecretReference("aspnetusersecrets", "flat:value", null, null), envDir));

        var missing = Assert.Throws<SecretException>(() => resolver.Resolve(new SecretReference("AspnetUserSecrets", "Nope", null, null), envDir));
        Assert.Contains("isn't in the project's user secrets", missing.Message, StringComparison.Ordinal);

        var noProject = Assert.Throws<SecretException>(() =>
            resolver.Resolve(new SecretReference("AspnetUserSecrets", "Bookstore:ApiKey", null, null), _temp.Create("elsewhere")));
        Assert.Contains("No UserSecretsId", noProject.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Key_vault_and_unknown_providers_explain_themselves()
    {
        var resolver = new SecretResolver(_temp.Root);
        var vault = Assert.Throws<SecretException>(() => resolver.Resolve(new SecretReference("AzureKeyVault", "key", null, "/x"), _temp.Root));
        Assert.Contains("Azure sign-in", vault.Message, StringComparison.Ordinal);
        Assert.Throws<SecretException>(() => resolver.Resolve(new SecretReference("Other", null, null, null), _temp.Root));
        if (!OperatingSystem.IsWindows())
        {
            var dpapi = Assert.Throws<SecretException>(() => resolver.Resolve(new SecretReference("Encrypted", null, "AQAA", null), _temp.Root));
            Assert.Contains("Windows", dpapi.Message, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void DotEnv_files_are_parsed()
    {
        var values = DotEnvFile.Parse("# comment\nAPI_USER=reader\nexport QUOTED=\"a b\"\nEMPTY=\nbad line\n");
        Assert.Equal("reader", values["API_USER"]);
        Assert.Equal("a b", values["QUOTED"]);
        Assert.Equal(string.Empty, values["EMPTY"]);
        Assert.Equal(3, values.Count);
    }
}
