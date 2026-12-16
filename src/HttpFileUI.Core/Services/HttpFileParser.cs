using System.Text.RegularExpressions;
using HttpFileUI.Core.Models;

namespace HttpFileUI.Core.Services;

/// <summary>
/// Reads the .http format of Visual Studio, Rider and the VS Code REST Client: requests split by <c>###</c>,
/// <c>#</c>/<c>//</c> comments, <c>@name = value</c> variables, <c># @name</c> request names, headers, a body after a
/// blank line, <c>&lt; file</c> bodies and <c>?</c>/<c>&amp;</c> query continuation lines. Response handler scripts
/// (<c>&gt; {% ... %}</c>) are skipped.
/// </summary>
public static partial class HttpFileParser
{
    public static readonly IReadOnlyList<string> Methods =
        ["GET", "POST", "PUT", "PATCH", "DELETE", "HEAD", "OPTIONS", "TRACE", "CONNECT"];

    [GeneratedRegex(@"^(?<method>[A-Z]+)\s+(?<url>.+?)(?:\s+(?<version>HTTP/\d(?:\.\d)?))?\s*$")]
    private static partial Regex RequestLineRegex();

    [GeneratedRegex(@"^@(?<name>[A-Za-z_][\w.\-]*)\s*=\s?(?<value>.*)$")]
    private static partial Regex VariableRegex();

    [GeneratedRegex(@"^(?:#|//)\s*@(?<tag>[\w\-]+)(?:\s*=?\s*(?<value>.*))?$")]
    private static partial Regex MetaCommentRegex();

    public static IReadOnlyList<string> SplitLines(string text) =>
        (text ?? string.Empty).Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n').Split('\n');

    public static HttpFileDocument Parse(string text)
    {
        var lines = SplitLines(text);
        var variables = new List<FileVariable>();
        var requests = new List<HttpRequestBlock>();

        var blockStart = 0;
        string? title = null;
        for (var i = 0; i <= lines.Count; i++)
        {
            var isSeparator = i < lines.Count && lines[i].TrimStart().StartsWith("###", StringComparison.Ordinal);
            if (i < lines.Count && !isSeparator)
            {
                continue;
            }

            if (ParseBlock(lines, blockStart, i - 1, title, requests.Count, variables) is { } request)
            {
                requests.Add(request);
            }

            if (isSeparator)
            {
                var rest = lines[i].TrimStart()[3..].Trim().TrimStart('#').Trim();
                title = rest.Length > 0 ? rest : null;
                blockStart = i + 1;
            }
        }

        return new HttpFileDocument { Variables = variables, Requests = requests };
    }

    private static HttpRequestBlock? ParseBlock(IReadOnlyList<string> lines, int start, int end, string? title, int index,
        List<FileVariable> variables)
    {
        string? name = null;
        string? comment = null;
        var noRedirect = false;
        var warnings = new List<string>();
        var i = start;

        // Before the request line: comments, metadata and variables.
        for (; i <= end; i++)
        {
            var line = lines[i].Trim();
            if (line.Length == 0)
            {
                continue;
            }

            if (IsComment(line))
            {
                var meta = MetaCommentRegex().Match(line);
                if (meta.Success)
                {
                    var tag = meta.Groups["tag"].Value;
                    var value = meta.Groups["value"].Value.Trim();
                    if (tag.Equals("name", StringComparison.OrdinalIgnoreCase) && value.Length > 0)
                    {
                        name = value.Split(' ', 2)[0];
                    }
                    else if (tag.Equals("no-redirect", StringComparison.OrdinalIgnoreCase))
                    {
                        noRedirect = true;
                    }

                    continue;
                }

                var text = line.StartsWith("//", StringComparison.Ordinal) ? line[2..] : line[1..];
                text = text.Trim();
                if (comment is null && text.Length > 0)
                {
                    comment = text;
                }

                continue;
            }

            if (line.StartsWith('@'))
            {
                var match = VariableRegex().Match(line);
                if (match.Success)
                {
                    variables.Add(new FileVariable(match.Groups["name"].Value, match.Groups["value"].Value.Trim(), i));
                }

                continue;
            }

            break;
        }

        if (i > end)
        {
            return null;
        }

        var requestLine = i;
        var (method, url, version) = ParseRequestLine(lines[i].Trim());
        i++;

        // Query continuation lines (REST Client / Rider): lines starting with ? or & right after the request line.
        for (; i <= end; i++)
        {
            var line = lines[i].Trim();
            if (line.StartsWith('?') || line.StartsWith('&'))
            {
                url += line;
                continue;
            }

            break;
        }

        // Headers, up to the first blank line.
        var headers = new List<HttpHeader>();
        for (; i <= end; i++)
        {
            var line = lines[i].Trim();
            if (line.Length == 0)
            {
                i++;
                break;
            }

            if (IsComment(line))
            {
                continue;
            }

            var colon = line.IndexOf(':', StringComparison.Ordinal);
            if (colon > 0)
            {
                headers.Add(new HttpHeader(line[..colon].Trim(), line[(colon + 1)..].Trim()));
            }
            else
            {
                warnings.Add($"Line {i + 1}: \"{line}\" isn't a header (Name: value). Put a blank line before the body.");
            }
        }

        // Body, up to the end of the block, without response handler scripts.
        var body = new List<string>();
        var inScript = false;
        for (; i <= end; i++)
        {
            var raw = lines[i];
            var trimmed = raw.Trim();
            if (inScript)
            {
                inScript = !trimmed.Contains("%}", StringComparison.Ordinal);
                continue;
            }

            if (trimmed.StartsWith("> {%", StringComparison.Ordinal))
            {
                inScript = !trimmed.Contains("%}", StringComparison.Ordinal);
                warnings.Add("Response handler scripts (> {% ... %}) are not run.");
                continue;
            }

            if (trimmed.StartsWith(">> ", StringComparison.Ordinal) || trimmed.StartsWith(">>! ", StringComparison.Ordinal)
                || (trimmed.StartsWith("> ", StringComparison.Ordinal) && trimmed.EndsWith(".js", StringComparison.OrdinalIgnoreCase)))
            {
                warnings.Add($"Line {i + 1}: response handlers and redirects to files are not supported.");
                continue;
            }

            body.Add(raw);
        }

        while (body.Count > 0 && body[^1].Trim().Length == 0)
        {
            body.RemoveAt(body.Count - 1);
        }

        string? bodyFile = null;
        var bodyFileHasVariables = false;
        var nonEmpty = body.Where(l => l.Trim().Length > 0).ToList();
        if (nonEmpty.Count == 1 && nonEmpty[0].TrimStart() is var only
                                && (only.StartsWith("< ", StringComparison.Ordinal) || only.StartsWith("<@ ", StringComparison.Ordinal)))
        {
            bodyFileHasVariables = only.StartsWith("<@", StringComparison.Ordinal);
            bodyFile = only[(bodyFileHasVariables ? 2 : 1)..].Trim();
            body.Clear();
        }

        if (method is null)
        {
            warnings.Insert(0, $"Line {requestLine + 1}: expected a request line like \"GET https://example.com\".");
        }

        return new HttpRequestBlock
        {
            Index = index,
            Name = name,
            Title = title,
            Comment = comment,
            Method = method ?? "GET",
            Url = url,
            Version = version,
            Headers = headers,
            Body = body.Count > 0 ? string.Join('\n', body) : null,
            BodyFile = bodyFile,
            BodyFileHasVariables = bodyFileHasVariables,
            NoRedirect = noRedirect,
            StartLine = start,
            RequestLine = requestLine,
            EndLine = end,
            Warnings = warnings,
        };
    }

    private static bool IsComment(string line) =>
        line.StartsWith('#') || line.StartsWith("//", StringComparison.Ordinal);

    /// <summary>Method (null if the line isn't a request line), URL and optional HTTP version.</summary>
    internal static (string? Method, string Url, string? Version) ParseRequestLine(string line)
    {
        var match = RequestLineRegex().Match(line);
        if (match.Success && Methods.Contains(match.Groups["method"].Value))
        {
            var version = match.Groups["version"].Success ? match.Groups["version"].Value : null;
            return (match.Groups["method"].Value, match.Groups["url"].Value.Trim(), version);
        }

        // A URL alone means GET (Visual Studio and the REST Client allow this).
        var parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var first = parts.Length > 0 ? parts[0] : line;
        if (first.Contains("://", StringComparison.Ordinal) || first.StartsWith("{{", StringComparison.Ordinal)
                                                             || first.StartsWith('/'))
        {
            var version = parts.Length == 2 && parts[1].StartsWith("HTTP/", StringComparison.Ordinal) ? parts[1] : null;
            return ("GET", version is null ? line : first, version);
        }

        return (null, line, null);
    }
}
