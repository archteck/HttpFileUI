namespace HttpFileUI.Core.Services.Syntax;

/// <summary>A forgiving JSON tokenizer: it colours what it recognises and skips the rest, so half-typed bodies still look right.</summary>
public static class JsonSyntax
{
    public static void Tokenize(string text, int start, int end, List<SyntaxSpan> spans)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(spans);
        var i = start;
        while (i < end)
        {
            var c = text[i];
            if (c == '"')
            {
                var stringEnd = StringEnd(text, i, end);
                var next = stringEnd;
                while (next < end && text[next] is ' ' or '\t' or '\r' or '\n')
                {
                    next++;
                }

                var kind = next < end && text[next] == ':' ? SyntaxKind.PropertyName : SyntaxKind.StringLiteral;
                spans.Add(new SyntaxSpan(i, stringEnd - i, kind));
                i = stringEnd;
            }
            else if (c == '-' || char.IsAsciiDigit(c))
            {
                var numberEnd = NumberEnd(text, i, end);
                if (numberEnd > i + (c == '-' ? 1 : 0) && (i == start || !IsWordChar(text[i - 1])))
                {
                    spans.Add(new SyntaxSpan(i, numberEnd - i, SyntaxKind.Number));
                    i = numberEnd;
                }
                else
                {
                    i++;
                }
            }
            else if (char.IsAsciiLetter(c))
            {
                var wordEnd = i;
                while (wordEnd < end && IsWordChar(text[wordEnd]))
                {
                    wordEnd++;
                }

                var word = text.AsSpan(i, wordEnd - i);
                if (word is "true" or "false" or "null")
                {
                    spans.Add(new SyntaxSpan(i, wordEnd - i, SyntaxKind.Keyword));
                }

                i = wordEnd;
            }
            else if (c is '{' or '}' or '[' or ']' or ',' or ':')
            {
                spans.Add(new SyntaxSpan(i, 1, SyntaxKind.Punctuation));
                i++;
            }
            else
            {
                i++;
            }
        }
    }

    /// <summary>The index after the closing quote, or the end of the line when the string isn't closed.</summary>
    private static int StringEnd(string text, int start, int end)
    {
        var i = start + 1;
        while (i < end)
        {
            var c = text[i];
            if (c == '\\')
            {
                i += 2;
                continue;
            }

            if (c == '"')
            {
                return i + 1;
            }

            if (c == '\n')
            {
                return i;
            }

            i++;
        }

        return Math.Min(i, end);
    }

    private static int NumberEnd(string text, int start, int end)
    {
        var i = start;
        if (i < end && text[i] == '-')
        {
            i++;
        }

        while (i < end && (char.IsAsciiDigit(text[i]) || text[i] is '.' or 'e' or 'E' or '+' || (text[i] == '-' && text[i - 1] is 'e' or 'E')))
        {
            i++;
        }

        return i;
    }

    private static bool IsWordChar(char c) => char.IsAsciiLetterOrDigit(c) || c is '_' or '$';
}
