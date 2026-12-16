using HttpFileUI.Core.Services;

namespace HttpFileUI.Tests;

public sealed class HttpFileParserTests
{
    [Fact]
    public void Parses_requests_variables_headers_and_body()
    {
        var doc = HttpFileParser.Parse("""
            @HostAddress = https://localhost:5001
            @ApiVersion=v2

            ### List the books
            GET {{HostAddress}}/books HTTP/1.1
            Accept: application/json

            ###

            # Adds a book
            POST {{HostAddress}}/books
            Content-Type: application/json

            {
              "title": "Dune"
            }


            ###
            """);

        Assert.Equal(2, doc.Variables.Count);
        Assert.Equal(("HostAddress", "https://localhost:5001"), (doc.Variables[0].Name, doc.Variables[0].Value));
        Assert.Equal("v2", doc.Variables[1].Value);

        Assert.Equal(2, doc.Requests.Count);
        var list = doc.Requests[0];
        Assert.Equal("List the books", list.Title);
        Assert.Equal("GET", list.Method);
        Assert.Equal("{{HostAddress}}/books", list.Url);
        Assert.Equal("HTTP/1.1", list.Version);
        Assert.Equal([new("Accept", "application/json")], list.Headers);
        Assert.Null(list.Body);
        Assert.Equal(4, list.RequestLine);

        var add = doc.Requests[1];
        Assert.Null(add.Title);
        Assert.Equal("Adds a book", add.Comment);
        Assert.Equal("POST", add.Method);
        Assert.Equal("{\n  \"title\": \"Dune\"\n}", add.Body);
        Assert.Empty(add.Warnings);
    }

    [Fact]
    public void Reads_request_names_and_no_redirect()
    {
        var doc = HttpFileParser.Parse("""
            # @name login
            // @no-redirect
            POST https://example.com/token
            """);

        var request = Assert.Single(doc.Requests);
        Assert.Equal("login", request.Name);
        Assert.True(request.NoRedirect);
        Assert.Equal("login", request.DisplayName);
    }

    [Fact]
    public void A_url_alone_is_a_get_and_query_lines_are_joined()
    {
        var doc = HttpFileParser.Parse("""
            https://example.com/books
                ?page=2
                &size=10
            Accept: */*
            """);

        var request = Assert.Single(doc.Requests);
        Assert.Equal("GET", request.Method);
        Assert.Equal("https://example.com/books?page=2&size=10", request.Url);
        Assert.Single(request.Headers);
    }

    [Fact]
    public void Body_from_file_and_scripts_are_handled()
    {
        var doc = HttpFileParser.Parse("""
            POST https://example.com/books
            Content-Type: application/json

            < ./book.json

            > {%
                client.global.set("id", response.body.id);
            %}

            ###
            PUT https://example.com/books/1

            <@ ./book-template.json
            """);

        Assert.Equal("./book.json", doc.Requests[0].BodyFile);
        Assert.False(doc.Requests[0].BodyFileHasVariables);
        Assert.Null(doc.Requests[0].Body);
        Assert.Contains(doc.Requests[0].Warnings, w => w.Contains("not run", StringComparison.Ordinal));
        Assert.True(doc.Requests[1].BodyFileHasVariables);
        Assert.Equal("./book-template.json", doc.Requests[1].BodyFile);
    }

    [Fact]
    public void Variables_apply_only_to_later_requests_and_last_definition_wins()
    {
        var doc = HttpFileParser.Parse("""
            @id = 1
            GET https://example.com/books/{{id}}

            ###
            @id = 2
            GET https://example.com/books/{{id}}
            """);

        Assert.Equal("1", doc.VariablesFor(doc.Requests[0])["id"].Value);
        Assert.Equal("2", doc.VariablesFor(doc.Requests[1])["id"].Value);
    }

    [Fact]
    public void Comments_in_headers_are_skipped_and_bad_lines_warned()
    {
        var doc = HttpFileParser.Parse("""
            GET https://example.com/
            # a comment
            X-Trace: 1
            not a header
            """);

        var request = Assert.Single(doc.Requests);
        Assert.Single(request.Headers);
        Assert.Single(request.Warnings);
    }

    [Fact]
    public void Text_that_is_not_a_request_is_flagged()
    {
        var request = Assert.Single(HttpFileParser.Parse("hello world").Requests);
        Assert.Contains("expected a request line", request.Warnings[0], StringComparison.Ordinal);
    }

    [Fact]
    public void Blocks_without_a_request_are_ignored_and_lines_are_crlf_safe()
    {
        var doc = HttpFileParser.Parse("@a=1\r\n\r\n###\r\n# only a comment\r\n###\r\nDELETE https://example.com/x\r\n");
        var request = Assert.Single(doc.Requests);
        Assert.Equal("DELETE", request.Method);
        Assert.Equal("https://example.com/x", request.Url);
        Assert.Equal(request, doc.RequestAtLine(5));
        Assert.Null(doc.RequestAtLine(0));
    }

    [Fact]
    public void Method_must_be_known_and_upper_case()
    {
        Assert.Equal((null, "FETCH https://example.com", null), HttpFileParser.ParseRequestLine("FETCH https://example.com"));
        Assert.Equal(("PATCH", "https://example.com/a b", "HTTP/2"), HttpFileParser.ParseRequestLine("PATCH https://example.com/a b HTTP/2"));
        Assert.Equal(("GET", "{{Host}}/x", null), HttpFileParser.ParseRequestLine("{{Host}}/x"));
    }
}
