namespace HttpFileUI.Core.Services.Syntax;

/// <summary>Colours XML and HTML: comments, tags, attribute names and their values.</summary>
public static class XmlSyntax
{
    public static void Tokenize(string text, int start, int end, List<SyntaxSpan> spans)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(spans);
        var i = start;
        while (i < end)
        {
            if (text[i] != '<')
            {
                i++;
                continue;
            }

            if (string.CompareOrdinal(text, i, "<!--", 0, 4) == 0)
            {
                var close = text.IndexOf("-->", i + 4, end - i - 4, StringComparison.Ordinal);
                var commentEnd = close < 0 ? end : close + 3;
                spans.Add(new SyntaxSpan(i, commentEnd - i, SyntaxKind.Comment));
                i = commentEnd;
                continue;
            }

            if (string.CompareOrdinal(text, i, "<![CDATA[", 0, 9) == 0)
            {
                var close = text.IndexOf("]]>", i + 9, end - i - 9, StringComparison.Ordinal);
                var cdataEnd = close < 0 ? end : close + 3;
                spans.Add(new SyntaxSpan(i, cdataEnd - i, SyntaxKind.StringLiteral));
                i = cdataEnd;
                continue;
            }

            i = Tag(text, i, end, spans);
        }
    }

    private static int Tag(string text, int start, int end, List<SyntaxSpan> spans)
    {
        var i = start + 1;
        while (i < end && text[i] is '/' or '?' or '!')
        {
            i++;
        }

        while (i < end && IsNameChar(text[i]))
        {
            i++;
        }

        if (i == start + 1)
        {
            // A lone "<" in text.
            return i;
        }

        spans.Add(new SyntaxSpan(start, i - start, SyntaxKind.Tag));
        while (i < end)
        {
            var c = text[i];
            if (c == '>' || (c is '/' or '?' && i + 1 < end && text[i + 1] == '>'))
            {
                var close = c == '>' ? 1 : 2;
                spans.Add(new SyntaxSpan(i, close, SyntaxKind.Tag));
                return i + close;
            }

            if (c == '<')
            {
                return i;
            }

            if (c is '"' or '\'')
            {
                var close = text.IndexOf(c, i + 1, end - i - 1);
                var valueEnd = close < 0 ? end : close + 1;
                spans.Add(new SyntaxSpan(i, valueEnd - i, SyntaxKind.StringLiteral));
                i = valueEnd;
                continue;
            }

            if (IsNameChar(c))
            {
                var nameStart = i;
                while (i < end && IsNameChar(text[i]))
                {
                    i++;
                }

                spans.Add(new SyntaxSpan(nameStart, i - nameStart, SyntaxKind.AttributeName));
                continue;
            }

            i++;
        }

        return i;
    }

    private static bool IsNameChar(char c) => char.IsLetterOrDigit(c) || c is '_' or '-' or ':' or '.';
}
