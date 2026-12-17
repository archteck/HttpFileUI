using System.Text.RegularExpressions;

namespace HttpFileUI.Core.Services.Syntax;

/// <summary>
/// Colours a .http file the way <see cref="HttpFileParser"/> reads it: <c>###</c> separators, comments and
/// <c># @name</c> directives, <c>@variable =</c> lines, the request line, headers, and a JSON or XML body.
/// <c>{{variables}}</c> are marked wherever they are used.
/// </summary>
public static partial class HttpSyntax
{
    [GeneratedRegex(@"\{\{.*?\}\}")]
    private static partial Regex VariableUseRegex();

    [GeneratedRegex(@"^(?<lead>\s*)@(?<name>[A-Za-z_][\w.\-]*)\s*=")]
    private static partial Regex VariableDefinitionRegex();

    [GeneratedRegex(@"^(?<lead>\s*(?:#|//)\s*)(?<tag>@[\w\-]+)")]
    private static partial Regex DirectiveRegex();

    [GeneratedRegex(@"^(?<method>[A-Z]+)(?<gap>\s+)(?<url>.+?)(?:(?<sp>\s+)(?<version>HTTP/\d(?:\.\d)?))?\s*$")]
    private static partial Regex RequestLineRegex();

    [GeneratedRegex(@"^(?<lead>\s*)(?<name>[!#$%&'*+\-.^_`|~0-9A-Za-z]+)\s*:")]
    private static partial Regex HeaderRegex();

    private enum State
    {
        BeforeRequest,
        Headers,
        Body,
    }

    public static void Tokenize(string text, List<SyntaxSpan> spans)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(spans);
        var state = State.BeforeRequest;
        var bodyStart = -1;
        var bodyEnd = -1;
        var offset = 0;
        while (offset <= text.Length)
        {
            var newline = text.IndexOf('\n', offset);
            var lineEnd = newline < 0 ? text.Length : newline;
            var contentEnd = lineEnd > offset && text[lineEnd - 1] == '\r' ? lineEnd - 1 : lineEnd;
            var line = text[offset..contentEnd];
            var trimmed = line.TrimStart();
            var lead = line.Length - trimmed.Length;

            if (trimmed.StartsWith("###", StringComparison.Ordinal))
            {
                FlushBody(text, bodyStart, bodyEnd, spans);
                bodyStart = bodyEnd = -1;
                spans.Add(new SyntaxSpan(offset + lead, trimmed.TrimEnd().Length, SyntaxKind.Separator));
                state = State.BeforeRequest;
            }
            else if (state != State.Body && IsComment(trimmed))
            {
                Comment(line, offset, spans);
            }
            else if (state == State.BeforeRequest)
            {
                if (VariableDefinitionRegex().Match(line) is { Success: true } definition)
                {
                    var name = definition.Groups["name"];
                    spans.Add(new SyntaxSpan(offset + name.Index - 1, name.Length + 1, SyntaxKind.VariableName));
                    Variables(line, offset, spans);
                }
                else if (trimmed.Length > 0)
                {
                    RequestLine(line, offset, lead, spans);
                    state = State.Headers;
                }
            }
            else if (state == State.Headers)
            {
                if (trimmed.Length == 0)
                {
                    state = State.Body;
                }
                else if (trimmed[0] is '?' or '&')
                {
                    spans.Add(new SyntaxSpan(offset + lead, trimmed.TrimEnd().Length, SyntaxKind.Url));
                    Variables(line, offset, spans);
                }
                else if (HeaderRegex().Match(line) is { Success: true } header)
                {
                    var name = header.Groups["name"];
                    spans.Add(new SyntaxSpan(offset + name.Index, name.Length, SyntaxKind.HeaderName));
                    var valueStart = line.IndexOf(':', name.Index + name.Length) + 1;
                    if (valueStart < line.Length)
                    {
                        spans.Add(new SyntaxSpan(offset + valueStart, line.Length - valueStart, SyntaxKind.HeaderValue));
                    }

                    Variables(line, offset, spans);
                }
                else
                {
                    // No blank line before the body: the parser takes it as the body too.
                    state = State.Body;
                }
            }

            if (state == State.Body && trimmed.Length > 0 && !trimmed.StartsWith("###", StringComparison.Ordinal))
            {
                if (trimmed.StartsWith("> ", StringComparison.Ordinal) || trimmed.StartsWith(">{%", StringComparison.Ordinal)
                                                                         || trimmed.StartsWith("%}", StringComparison.Ordinal))
                {
                    // A Rider response handler: not run, shown as a comment.
                    spans.Add(new SyntaxSpan(offset + lead, trimmed.Length, SyntaxKind.Comment));
                }
                else if (trimmed.StartsWith('<') && trimmed.Length > 1 && trimmed[1] is ' ' or '@')
                {
                    var marker = trimmed[1] == '@' ? 2 : 1;
                    spans.Add(new SyntaxSpan(offset + lead, marker, SyntaxKind.Directive));
                    spans.Add(new SyntaxSpan(offset + lead + marker, trimmed.Length - marker, SyntaxKind.StringLiteral));
                }
                else
                {
                    if (bodyStart < 0)
                    {
                        bodyStart = offset;
                    }

                    bodyEnd = contentEnd;
                }

                Variables(line, offset, spans);
            }

            if (newline < 0)
            {
                break;
            }

            offset = newline + 1;
        }

        FlushBody(text, bodyStart, bodyEnd, spans);
    }

    private static bool IsComment(string trimmed) =>
        trimmed.StartsWith('#') || trimmed.StartsWith("//", StringComparison.Ordinal);

    private static void Comment(string line, int offset, List<SyntaxSpan> spans)
    {
        var lead = line.Length - line.TrimStart().Length;
        spans.Add(new SyntaxSpan(offset + lead, line.Length - lead, SyntaxKind.Comment));
        if (DirectiveRegex().Match(line) is { Success: true } directive)
        {
            var tag = directive.Groups["tag"];
            spans.Add(new SyntaxSpan(offset + tag.Index, tag.Length, SyntaxKind.Directive));
        }
    }

    private static void RequestLine(string line, int offset, int lead, List<SyntaxSpan> spans)
    {
        var content = line[lead..];
        if (RequestLineRegex().Match(content) is { Success: true } match
            && HttpFileParser.Methods.Contains(match.Groups["method"].Value))
        {
            var method = match.Groups["method"];
            spans.Add(new SyntaxSpan(offset + lead + method.Index, method.Length, SyntaxKind.Method));
            var url = match.Groups["url"];
            spans.Add(new SyntaxSpan(offset + lead + url.Index, url.Length, SyntaxKind.Url));
            if (match.Groups["version"] is { Success: true } version)
            {
                spans.Add(new SyntaxSpan(offset + lead + version.Index, version.Length, SyntaxKind.Version));
            }
        }
        else
        {
            spans.Add(new SyntaxSpan(offset + lead, content.TrimEnd().Length, SyntaxKind.Url));
        }

        Variables(line, offset, spans);
    }

    private static void Variables(string line, int offset, List<SyntaxSpan> spans)
    {
        foreach (Match match in VariableUseRegex().Matches(line))
        {
            spans.Add(new SyntaxSpan(offset + match.Index, match.Length, SyntaxKind.Variable));
        }
    }

    private static void FlushBody(string text, int start, int end, List<SyntaxSpan> spans)
    {
        if (start < 0 || end <= start)
        {
            return;
        }

        var first = start;
        while (first < end && char.IsWhiteSpace(text[first]))
        {
            first++;
        }

        if (first >= end)
        {
            return;
        }

        if (text[first] is '{' or '[')
        {
            // Variables in the body are added by the caller; skip their braces here so they don't read as JSON.
            var bodySpans = new List<SyntaxSpan>();
            JsonSyntax.Tokenize(text, start, end, bodySpans);
            var uses = VariableUseRegex().Matches(text[start..end]);
            spans.AddRange(bodySpans.Where(s => !uses.Any(u => s.Start >= start + u.Index && s.End <= start + u.Index + u.Length)));
        }
        else if (text[first] == '<' && first + 1 < end && (char.IsLetter(text[first + 1]) || text[first + 1] is '?' or '!'))
        {
            XmlSyntax.Tokenize(text, start, end, spans);
        }
    }
}
