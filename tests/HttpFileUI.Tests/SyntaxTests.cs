using HttpFileUI.Core.Services.Syntax;

namespace HttpFileUI.Tests;

public sealed class SyntaxTests
{
    private static List<(string Text, SyntaxKind Kind)> Tokens(string text, SyntaxLanguage language) =>
        SyntaxHighlighter.Highlight(text, language).Select(s => (text.Substring(s.Start, s.Length), s.Kind)).ToList();

    [Fact]
    public void Http_file_parts_get_their_kinds()
    {
        var text = "@host = https://localhost:5001\n\n### List the books\n# @name list\nGET {{host}}/books HTTP/1.1\n    ?page=2\nAccept: application/json\n\n";
        var tokens = Tokens(text, SyntaxLanguage.Http);

        Assert.Contains(("@host", SyntaxKind.VariableName), tokens);
        Assert.Contains(("### List the books", SyntaxKind.Separator), tokens);
        Assert.Contains(("# @name list", SyntaxKind.Comment), tokens);
        Assert.Contains(("@name", SyntaxKind.Directive), tokens);
        Assert.Contains(("GET", SyntaxKind.Method), tokens);
        Assert.Contains(("{{host}}/books", SyntaxKind.Url), tokens);
        Assert.Contains(("{{host}}", SyntaxKind.Variable), tokens);
        Assert.Contains(("HTTP/1.1", SyntaxKind.Version), tokens);
        Assert.Contains(("?page=2", SyntaxKind.Url), tokens);
        Assert.Contains(("Accept", SyntaxKind.HeaderName), tokens);
        Assert.Contains((" application/json", SyntaxKind.HeaderValue), tokens);
    }

    [Fact]
    public void Http_json_body_is_coloured_and_variables_stay_variables()
    {
        var text = "POST /books\nContent-Type: application/json\n\n{\n  \"title\": \"Dune\",\n  \"id\": {{id}},\n  \"ok\": true\n}\n###\nGET /next";
        var tokens = Tokens(text, SyntaxLanguage.Http);

        Assert.Contains(("\"title\"", SyntaxKind.PropertyName), tokens);
        Assert.Contains(("\"Dune\"", SyntaxKind.StringLiteral), tokens);
        Assert.Contains(("true", SyntaxKind.Keyword), tokens);
        Assert.Contains(("{{id}}", SyntaxKind.Variable), tokens);
        Assert.DoesNotContain(tokens, t => t is { Kind: SyntaxKind.Punctuation, Text: "{" } && text.IndexOf("{{id}}", StringComparison.Ordinal) is var at
                                           && SyntaxHighlighter.Highlight(text, SyntaxLanguage.Http).Any(s => s.Kind == SyntaxKind.Punctuation && s.Start == at));
        Assert.Contains(("GET", SyntaxKind.Method), tokens);
    }

    [Fact]
    public void Body_file_references_and_scripts_are_marked()
    {
        var text = "POST /upload\n\n< ./data.json\n\n> {% client.log(1) %}\n";
        var tokens = Tokens(text, SyntaxLanguage.Http);

        Assert.Contains(("<", SyntaxKind.Directive), tokens);
        Assert.Contains((" ./data.json", SyntaxKind.StringLiteral), tokens);
        Assert.Contains(("> {% client.log(1) %}", SyntaxKind.Comment), tokens);
    }

    [Fact]
    public void Json_numbers_keywords_and_nested_keys()
    {
        var tokens = Tokens("{\"a\": -1.5e3, \"b\": [null, false], \"c\": {\"d\": \"x\\\"y\"}}", SyntaxLanguage.Json);

        Assert.Contains(("-1.5e3", SyntaxKind.Number), tokens);
        Assert.Contains(("null", SyntaxKind.Keyword), tokens);
        Assert.Contains(("false", SyntaxKind.Keyword), tokens);
        Assert.Contains(("\"d\"", SyntaxKind.PropertyName), tokens);
        Assert.Contains(("\"x\\\"y\"", SyntaxKind.StringLiteral), tokens);
    }

    [Fact]
    public void Xml_tags_attributes_and_comments()
    {
        var tokens = Tokens("<?xml version=\"1.0\"?>\n<!-- hi -->\n<book id='1'>Dune</book>", SyntaxLanguage.Xml);

        Assert.Contains(("<?xml", SyntaxKind.Tag), tokens);
        Assert.Contains(("version", SyntaxKind.AttributeName), tokens);
        Assert.Contains(("\"1.0\"", SyntaxKind.StringLiteral), tokens);
        Assert.Contains(("<!-- hi -->", SyntaxKind.Comment), tokens);
        Assert.Contains(("<book", SyntaxKind.Tag), tokens);
        Assert.Contains(("'1'", SyntaxKind.StringLiteral), tokens);
        Assert.Contains(("</book", SyntaxKind.Tag), tokens);
        Assert.DoesNotContain(tokens, t => t.Text.Contains("Dune", StringComparison.Ordinal));
    }

    [Fact]
    public void Spans_are_sorted_with_outer_spans_first()
    {
        var spans = SyntaxHighlighter.Highlight("GET {{host}}/a\n", SyntaxLanguage.Http);
        var url = spans.Single(s => s.Kind == SyntaxKind.Url);
        var variable = spans.Single(s => s.Kind == SyntaxKind.Variable);

        Assert.Equal(url.Start, variable.Start);
        Assert.True(spans.ToList().IndexOf(url) < spans.ToList().IndexOf(variable));
    }

    [Fact]
    public void Huge_text_is_left_plain() =>
        Assert.Empty(SyntaxHighlighter.Highlight(new string('1', SyntaxHighlighter.MaxLength + 1), SyntaxLanguage.Json));
}
