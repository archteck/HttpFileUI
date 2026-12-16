namespace HttpFileUI.Core.Models;

/// <summary>A <c>@name = value</c> line of a .http file. <see cref="Line"/> is 0-based.</summary>
public sealed record FileVariable(string Name, string Value, int Line);

/// <summary>A header as written in the file (before variables are replaced).</summary>
public sealed record HttpHeader(string Name, string Value);

/// <summary>One request of a .http file, as written (variables not replaced yet). Line numbers are 0-based.</summary>
public sealed class HttpRequestBlock
{
    public int Index { get; init; }

    /// <summary>From a <c># @name login</c> comment: lets later requests use this one's response.</summary>
    public string? Name { get; init; }

    /// <summary>Text after the <c>###</c> separator, if any.</summary>
    public string? Title { get; init; }

    /// <summary>The first plain comment above the request line, if any.</summary>
    public string? Comment { get; init; }

    public string Method { get; init; } = "GET";

    /// <summary>The URL, with <c>?</c>/<c>&amp;</c> continuation lines joined.</summary>
    public string Url { get; init; } = string.Empty;

    /// <summary><c>HTTP/1.1</c>, <c>HTTP/2</c> or <c>HTTP/3</c> if written on the request line.</summary>
    public string? Version { get; init; }

    public IReadOnlyList<HttpHeader> Headers { get; init; } = [];

    /// <summary>Body text, or null when there is none.</summary>
    public string? Body { get; init; }

    /// <summary>Path from a <c>&lt; ./file.json</c> body line, relative to the .http file.</summary>
    public string? BodyFile { get; init; }

    /// <summary>True for <c>&lt;@ ./file</c>: variables in the file are replaced too.</summary>
    public bool BodyFileHasVariables { get; init; }

    /// <summary><c># @no-redirect</c>: don't follow redirects for this request.</summary>
    public bool NoRedirect { get; init; }

    /// <summary>First line of the block (after the separator).</summary>
    public int StartLine { get; init; }

    public int RequestLine { get; init; }

    /// <summary>Last line of the block, before the next separator.</summary>
    public int EndLine { get; init; }

    /// <summary>Things the parser skipped or didn't understand in this request.</summary>
    public IReadOnlyList<string> Warnings { get; init; } = [];

    public string DisplayName => Name ?? Title ?? Comment ?? $"{Method} {Url}";
}

/// <summary>A parsed .http file.</summary>
public sealed class HttpFileDocument
{
    public IReadOnlyList<FileVariable> Variables { get; init; } = [];

    public IReadOnlyList<HttpRequestBlock> Requests { get; init; } = [];

    /// <summary>The request whose block holds <paramref name="line"/> (0-based), if any.</summary>
    public HttpRequestBlock? RequestAtLine(int line) =>
        Requests.FirstOrDefault(r => line >= r.StartLine && line <= r.EndLine);

    /// <summary>File variables a request can use: those defined above its request line, last definition wins.</summary>
    public IReadOnlyDictionary<string, FileVariable> VariablesFor(HttpRequestBlock request)
    {
        ArgumentNullException.ThrowIfNull(request);
        var result = new Dictionary<string, FileVariable>(StringComparer.Ordinal);
        foreach (var variable in Variables.Where(v => v.Line < request.RequestLine))
        {
            result[variable.Name] = variable;
        }

        return result;
    }
}
