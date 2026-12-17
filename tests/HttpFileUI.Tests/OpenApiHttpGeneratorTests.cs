using System.Text;
using HttpFileUI.Core.Services;
using HttpFileUI.Core.Services.OpenApi;
using HttpFileUI.ViewModels;

namespace HttpFileUI.Tests;

public sealed class OpenApiHttpGeneratorTests
{
    private const string BookstoreYaml = """
        openapi: 3.0.3
        info:
          title: Bookstore
          version: 2.1.0
        servers:
          - url: https://{region}.bookstore.example/api
            variables:
              region:
                default: eu
        security:
          - bearer: []
        paths:
          /books:
            get:
              operationId: listBooks
              summary: List the books
              parameters:
                - name: limit
                  in: query
                  required: true
                  schema: { type: integer, minimum: 5 }
                - name: genre
                  in: query
                  schema: { type: string }
              responses:
                '200':
                  description: ok
                  content:
                    application/json:
                      schema:
                        type: array
                        items: { $ref: '#/components/schemas/Book' }
            post:
              operationId: addBook
              requestBody:
                content:
                  application/json:
                    schema: { $ref: '#/components/schemas/Book' }
              responses:
                '201': { description: created }
          /books/{bookId}:
            parameters:
              - name: bookId
                in: path
                required: true
                schema: { type: string, format: uuid }
            delete:
              security: []
              responses:
                '204': { description: gone }
          /login:
            post:
              operationId: login
              requestBody:
                content:
                  application/x-www-form-urlencoded:
                    schema:
                      type: object
                      properties:
                        user: { type: string, example: reader }
                        remember: { type: boolean }
              responses:
                '200': { description: ok }
        components:
          securitySchemes:
            bearer: { type: http, scheme: bearer }
          schemas:
            Book:
              type: object
              properties:
                id: { type: integer, readOnly: true }
                title: { type: string, example: Dune }
                published: { type: string, format: date }
                author: { $ref: '#/components/schemas/Author' }
            Author:
              type: object
              properties:
                name: { type: string }
                books:
                  type: array
                  items: { $ref: '#/components/schemas/Book' }
        """;

    private static Task<OpenApiHttpResult> GenerateAsync(string text, Uri? source = null) =>
        OpenApiHttpGenerator.GenerateAsync(Encoding.UTF8.GetBytes(text), source, "bookstore.yaml");

    [Fact]
    public async Task Writes_one_request_per_operation_that_the_parser_reads()
    {
        var result = await GenerateAsync(BookstoreYaml);
        var doc = HttpFileParser.Parse(result.Text);

        Assert.Equal("Bookstore", result.Title);
        Assert.Equal(4, result.RequestCount);
        Assert.Equal(["GET", "POST", "DELETE", "POST"], doc.Requests.Select(r => r.Method));
        Assert.Equal(["listBooks", "addBook", "delete_books_bookId", "login"], doc.Requests.Select(r => r.Name));
        Assert.Contains(doc.Variables, v => v is { Name: "baseUrl", Value: "https://eu.bookstore.example/api" });
        Assert.Contains(doc.Variables, v => v is { Name: "bookId", Value: "00000000-0000-0000-0000-000000000001" });
        Assert.Contains(doc.Variables, v => v.Name == "token");
    }

    [Fact]
    public async Task Required_query_goes_in_the_url_and_optional_ones_in_a_comment()
    {
        var result = await GenerateAsync(BookstoreYaml);
        var list = HttpFileParser.Parse(result.Text).Requests[0];

        Assert.Equal("{{baseUrl}}/books?limit=5", list.Url);
        Assert.Contains("# Optional: genre (query)", result.Text, StringComparison.Ordinal);
        Assert.Contains(list.Headers, h => h is { Name: "Accept", Value: "application/json" });
        Assert.Contains(list.Headers, h => h is { Name: "Authorization", Value: "Bearer {{token}}" });
    }

    [Fact]
    public async Task Json_body_follows_the_schema_without_read_only_fields_or_endless_cycles()
    {
        var result = await GenerateAsync(BookstoreYaml);
        var add = HttpFileParser.Parse(result.Text).Requests[1];

        Assert.Contains(add.Headers, h => h is { Name: "Content-Type", Value: "application/json" });
        using var json = System.Text.Json.JsonDocument.Parse(add.Body!);
        var body = json.RootElement;
        Assert.False(body.TryGetProperty("id", out _));
        Assert.Equal("Dune", body.GetProperty("title").GetString());
        Assert.Equal("2026-01-01", body.GetProperty("published").GetString());
        Assert.Equal("string", body.GetProperty("author").GetProperty("name").GetString());
        // Book -> Author -> books[] -> Book stops: the inner array is empty.
        Assert.Equal(0, body.GetProperty("author").GetProperty("books").GetArrayLength());
    }

    [Fact]
    public async Task Anonymous_operations_and_form_bodies()
    {
        var result = await GenerateAsync(BookstoreYaml);
        var requests = HttpFileParser.Parse(result.Text).Requests;

        Assert.DoesNotContain(requests[2].Headers, h => h.Name == "Authorization");
        Assert.Equal("{{baseUrl}}/books/{{bookId}}", requests[2].Url);
        Assert.Equal("user=reader&remember=true", requests[3].Body?.Trim());
    }

    [Fact]
    public async Task Relative_server_is_resolved_against_the_url_it_came_from()
    {
        const string json = """
            {"openapi":"3.1.0","info":{"title":"Shop","version":"v1"},"servers":[{"url":"/api"}],
             "paths":{"/items":{"get":{"responses":{"200":{"description":"ok"}}}}}}
            """;
        var fromUrl = await GenerateAsync(json, new Uri("https://localhost:7001/openapi/v1.json"));
        var fromFile = await GenerateAsync(json);

        Assert.Contains("@baseUrl = https://localhost:7001/api", fromUrl.Text, StringComparison.Ordinal);
        Assert.Contains("@baseUrl = https://localhost:5001/api", fromFile.Text, StringComparison.Ordinal);
        Assert.Contains("is relative", fromFile.Text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Swagger_2_is_read_too()
    {
        const string json = """
            {"swagger":"2.0","info":{"title":"Old","version":"1"},"host":"old.example","basePath":"/v1","schemes":["https"],
             "paths":{"/pets/{id}":{"get":{"parameters":[{"name":"id","in":"path","required":true,"type":"integer"}],
             "responses":{"200":{"description":"ok"}}}}}}
            """;
        var result = await GenerateAsync(json);
        var request = Assert.Single(HttpFileParser.Parse(result.Text).Requests);

        Assert.Equal("{{baseUrl}}/pets/{{id}}", request.Url);
        Assert.Contains("@baseUrl = https://old.example/v1", result.Text, StringComparison.Ordinal);
        Assert.Contains("@id = 1", result.Text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Something_else_is_refused() =>
        await Assert.ThrowsAnyAsync<Exception>(() => GenerateAsync("just: some yaml"));

    [Fact]
    public async Task Reads_a_file_from_disk()
    {
        using var dir = new TempDir();
        var path = dir.Write("api.yaml", BookstoreYaml);
        var result = await OpenApiHttpGenerator.GenerateAsync(path, cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal(4, result.RequestCount);
        Assert.Contains("from api.yaml", result.Text, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Bookstore API", "Bookstore-API.http")]
    [InlineData("  ", "requests.http")]
    [InlineData("Pets / v2 (beta)", "Pets-v2-beta.http")]
    public void Suggests_a_file_name_from_the_title(string title, string expected) =>
        Assert.Equal(expected, MainWindowViewModel.SuggestFileName(title));
}
