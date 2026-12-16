using HttpFileUI.Core.Models;
using HttpFileUI.Core.Services;

namespace HttpFileUI.Tests;

public sealed class VariableResolverTests
{
    private static readonly DateTimeOffset s_now = new(2026, 12, 16, 10, 30, 0, TimeSpan.Zero);

    private static VariableResolver Resolver(
        Dictionary<string, string>? file = null,
        Dictionary<string, EnvValue>? env = null,
        Func<string, Exchange?>? named = null,
        ISecretResolver? secrets = null) =>
        new(new VariableContext
        {
            FileVariables = (file ?? []).Select((kv, i) => new FileVariable(kv.Key, kv.Value, i))
                .ToDictionary(v => v.Name, StringComparer.Ordinal),
            Environment = env ?? [],
            EnvironmentName = "dev",
            Secrets = secrets,
            NamedExchange = named ?? (_ => null),
            ProcessEnvironment = name => name == "BOOKSTORE_USER" ? "reader" : null,
            DotEnv = name => name == "DOT" ? "from-dotenv" : null,
            Clock = new FixedClock(s_now),
        });

    [Fact]
    public void File_variables_nest_and_beat_the_environment()
    {
        var resolver = Resolver(
            file: new() { ["host"] = "localhost", ["port"] = "5001", ["base"] = "https://{{host}}:{{port}}" },
            env: new() { ["host"] = EnvValue.Plain("ignored", "env"), ["Path"] = EnvValue.Plain("/books", "env") });

        Assert.Equal("https://localhost:5001/books", resolver.Resolve("{{base}}{{ Path }}"));
        Assert.Empty(resolver.Errors);
        Assert.Contains(resolver.Used, v => v.Name == "Path" && v.Source == "env");
    }

    [Fact]
    public void Unknown_and_self_referencing_variables_are_errors()
    {
        var resolver = Resolver(file: new() { ["loop"] = "{{loop}}" });
        Assert.Equal("{{missing}}", resolver.Resolve("{{missing}}"));
        resolver.Resolve("{{loop}}");
        Assert.Equal(2, resolver.Errors.Count);
        Assert.Contains("Unknown variable {{missing}} in environment \"dev\".", resolver.Errors);
        Assert.Contains(resolver.Errors, e => e.Contains("refers to itself", StringComparison.Ordinal));
    }

    [Fact]
    public void Dynamic_variables()
    {
        var resolver = Resolver();
        Assert.True(Guid.TryParse(resolver.Resolve("{{$guid}}"), out _));
        var random = int.Parse(resolver.Resolve("{{$randomInt 5 10}}"), System.Globalization.CultureInfo.InvariantCulture);
        Assert.InRange(random, 5, 9);
        Assert.Equal(s_now.ToUnixTimeSeconds().ToString(System.Globalization.CultureInfo.InvariantCulture), resolver.Resolve("{{$timestamp}}"));
        Assert.Equal((s_now.ToUnixTimeSeconds() + 3600).ToString(System.Globalization.CultureInfo.InvariantCulture), resolver.Resolve("{{$timestamp 1 h}}"));
        Assert.Equal("2026-12-16T10:30:00.000Z", resolver.Resolve("{{$datetime iso8601}}"));
        Assert.Equal("Wed, 16 Dec 2026 10:30:00 GMT", resolver.Resolve("{{$datetime rfc1123}}"));
        Assert.Equal("16-12-2025", resolver.Resolve("{{$datetime \"dd-MM-yyyy\" -1 y}}"));
        Assert.Equal("17-12-2026", resolver.Resolve("{{$datetime 'dd-MM-yyyy' 1 d}}"));
        Assert.Equal("reader", resolver.Resolve("{{$processEnv BOOKSTORE_USER}}"));
        Assert.Equal("from-dotenv", resolver.Resolve("{{$dotenv DOT}}"));
        Assert.Empty(resolver.Errors);

        resolver.Resolve("{{$processEnv NOPE}} {{$datetime iso8601 1 parsec}} {{$whatever}}");
        Assert.Equal(3, resolver.Errors.Count);
    }

    [Fact]
    public void Secrets_are_tracked_for_masking()
    {
        var secrets = new FakeSecrets(new() { ["Bookstore:ApiKey"] = "s3cr3t-value" });
        var resolver = Resolver(
            env: new() { ["ApiKey"] = new EnvValue(null, new SecretReference("AspnetUserSecrets", "Bookstore:ApiKey", null, null), "env") },
            file: new() { ["auth"] = "Key {{ApiKey}}" },
            secrets: secrets);

        Assert.Equal("Key s3cr3t-value", resolver.Resolve("{{auth}}"));
        Assert.Contains("s3cr3t-value", resolver.SecretValues);
        Assert.All(resolver.Used, v => Assert.True(v.IsSecret));
        Assert.Equal("Key ••••••", RequestPreparer.Mask("Key s3cr3t-value", resolver.SecretValues));
    }

    [Fact]
    public void Secret_failures_become_errors()
    {
        var resolver = Resolver(
            env: new() { ["ApiKey"] = new EnvValue(null, new SecretReference("AspnetUserSecrets", "Missing", null, null), "env") },
            secrets: new FakeSecrets([]));
        resolver.Resolve("{{ApiKey}}");
        Assert.Single(resolver.Errors);
    }

    [Fact]
    public void Request_variables_read_the_last_exchange()
    {
        var exchange = new Exchange(
            new PreparedRequest { Method = "POST", Url = "https://example.com/token", BodyText = """{"user":"reader"}""",
                Headers = [new HeaderValue("X-Trace", "abc")] },
            new ReceivedResponse
            {
                StatusCode = 200,
                Headers = [new HeaderValue("Content-Type", "application/json"), new HeaderValue("Location", "/books/7")],
                Body = """{"token":"tok-1","items":[{"id":7}],"odd key":true}"""u8.ToArray(),
            },
            null, DateTimeOffset.Now);
        var resolver = Resolver(named: name => name == "login" ? exchange : null);

        Assert.Equal("tok-1", resolver.Resolve("{{login.response.body.$.token}}"));
        Assert.Equal("7", resolver.Resolve("{{login.response.body.$.items[0].id}}"));
        Assert.Equal("true", resolver.Resolve("{{login.response.body.$['odd key']}}"));
        Assert.Equal("/books/7", resolver.Resolve("{{login.response.headers.location}}"));
        Assert.Equal("reader", resolver.Resolve("{{login.request.body.$.user}}"));
        Assert.Equal("abc", resolver.Resolve("{{login.request.headers.X-Trace}}"));
        Assert.StartsWith("{\"token\"", resolver.Resolve("{{login.response.body.*}}"), StringComparison.Ordinal);
        Assert.Empty(resolver.Errors);

        resolver.Resolve("{{other.response.body.$.token}}");
        Assert.Contains(resolver.Errors, e => e.Contains("send the request named \"other\" first", StringComparison.Ordinal));
        resolver.Resolve("{{login.response.body.$.nope}}");
        Assert.Equal(2, resolver.Errors.Count);
    }

    [Fact]
    public void XPath_works_on_xml_bodies()
    {
        Assert.Equal("tok-2", RequestVariables.XPath("<auth><token>tok-2</token></auth>", "/auth/token"));
        Assert.Throws<InvalidOperationException>(() => RequestVariables.XPath("not xml", "/a"));
    }

    [Fact]
    public void Tokenize_keeps_quoted_parts()
    {
        Assert.Equal(["$datetime", "dd MM yyyy", "1", "d"], VariableResolver.Tokenize("$datetime \"dd MM yyyy\" 1 d"));
    }

    private sealed class FakeSecrets(Dictionary<string, string> values) : ISecretResolver
    {
        public string Resolve(SecretReference secret, string? environmentDirectory) =>
            values.TryGetValue(secret.SecretName ?? string.Empty, out var value) ? value : throw new SecretException("not found");
    }
}

internal sealed class FixedClock(DateTimeOffset now) : TimeProvider
{
    public override DateTimeOffset GetUtcNow() => now;

    public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;
}
