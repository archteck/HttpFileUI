namespace HttpFileUI.Core.Models;

/// <summary>A header as sent or received.</summary>
public sealed record HeaderValue(string Name, string Value);

/// <summary>A request with every variable replaced, ready to send.</summary>
public sealed class PreparedRequest
{
    public string Method { get; init; } = "GET";

    public string Url { get; init; } = string.Empty;

    public string? Version { get; init; }

    public IReadOnlyList<HeaderValue> Headers { get; init; } = [];

    /// <summary>The body as text, for showing and for request variables (null when there is no body).</summary>
    public string? BodyText { get; init; }

    /// <summary>The bytes to send (null when there is no body).</summary>
    public byte[]? Body { get; init; }

    public bool NoRedirect { get; init; }

    /// <summary>Values that came from secret providers: hidden wherever the request is shown.</summary>
    public IReadOnlySet<string> SecretValues { get; init; } = new HashSet<string>();

    /// <summary>Problems that stop the request from being sent (unknown variables, unreadable files, ...).</summary>
    public IReadOnlyList<string> Errors { get; init; } = [];

    /// <summary>Things worth knowing that don't stop the request.</summary>
    public IReadOnlyList<string> Warnings { get; init; } = [];

    /// <summary>The variables the request used, with where each value came from.</summary>
    public IReadOnlyList<UsedVariable> Variables { get; init; } = [];

    public bool CanSend => Errors.Count == 0;

    public string? HeaderValue(string name) =>
        Headers.FirstOrDefault(h => h.Name.Equals(name, StringComparison.OrdinalIgnoreCase))?.Value;
}

/// <summary>A variable a request used: its name, value and source (file, environment, secret, dynamic, response).</summary>
public sealed record UsedVariable(string Name, string Value, string Source, bool IsSecret);

/// <summary>What came back.</summary>
public sealed class ReceivedResponse
{
    public int StatusCode { get; init; }

    public string ReasonPhrase { get; init; } = string.Empty;

    public string Version { get; init; } = string.Empty;

    public IReadOnlyList<HeaderValue> Headers { get; init; } = [];

    public byte[] Body { get; init; } = [];

    /// <summary>True when the body was longer than the app keeps and was cut.</summary>
    public bool Truncated { get; init; }

    public long? ContentLength { get; init; }

    public TimeSpan Elapsed { get; init; }

    /// <summary>The final URL (after redirects).</summary>
    public string? FinalUrl { get; init; }

    public string? ContentType =>
        Headers.FirstOrDefault(h => h.Name.Equals("Content-Type", StringComparison.OrdinalIgnoreCase))?.Value;

    public string? HeaderValue(string name) =>
        Headers.FirstOrDefault(h => h.Name.Equals(name, StringComparison.OrdinalIgnoreCase))?.Value;

    public bool IsSuccess => StatusCode is >= 200 and < 300;
}

/// <summary>A request that was sent and the response it got (null if it failed before one came back).</summary>
public sealed record Exchange(PreparedRequest Request, ReceivedResponse? Response, string? Error, DateTimeOffset At);
