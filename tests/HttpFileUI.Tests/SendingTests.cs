using System.Net;
using System.Text;
using HttpFileUI.Core.Models;
using HttpFileUI.Core.Services;

namespace HttpFileUI.Tests;

public sealed class SendingTests : IDisposable
{
    private readonly TempDir _temp = new();

    public void Dispose() => _temp.Dispose();

    [Fact]
    public async Task Sends_method_url_headers_and_body_and_reads_the_response()
    {
        var handler = new RecordingHandler(_ => new HttpResponseMessage(HttpStatusCode.Created)
        {
            Content = new StringContent("""{"id":7}""", Encoding.UTF8, "application/json"),
            Headers = { { "Location", "/books/7" } },
        });
        var sender = new HttpSender((_, _) => handler);
        var request = new PreparedRequest
        {
            Method = "POST",
            Url = "https://bookstore.example/books",
            Version = "HTTP/1.1",
            Headers = [new HeaderValue("Content-Type", "application/json"), new HeaderValue("Authorization", "Bearer t"), new HeaderValue("Content-Length", "999")],
            BodyText = """{"title":"Dune"}""",
            Body = Encoding.UTF8.GetBytes("""{"title":"Dune"}"""),
        };

        var response = await sender.SendAsync(request, new SendOptions(), TestContext.Current.CancellationToken);

        Assert.Equal(201, response.StatusCode);
        Assert.Equal("/books/7", response.HeaderValue("location"));
        Assert.Equal("application/json; charset=utf-8", response.ContentType);
        Assert.Equal("""{"id":7}""", Encoding.UTF8.GetString(response.Body));

        var sent = handler.Requests.Single();
        Assert.Equal(HttpMethod.Post, sent.Method);
        Assert.Equal(HttpVersion.Version11, sent.Version);
        Assert.Equal("Bearer t", sent.Headers.Authorization?.ToString());
        Assert.Equal("application/json", sent.ContentType);
        Assert.Equal("""{"title":"Dune"}""", sent.Body);
    }

    [Fact]
    public async Task Body_without_content_type_goes_as_text_and_redirect_flag_reaches_the_handler()
    {
        bool? follow = null;
        var handler = new RecordingHandler(_ => new HttpResponseMessage(HttpStatusCode.Found));
        var sender = new HttpSender((_, f) =>
        {
            follow = f;
            return handler;
        });

        await sender.SendAsync(new PreparedRequest { Method = "PUT", Url = "https://bookstore.example/x", Body = [1], BodyText = "x", NoRedirect = true },
            new SendOptions { FollowRedirects = true }, TestContext.Current.CancellationToken);

        Assert.False(follow);
        Assert.Equal("text/plain; charset=utf-8", handler.Requests[0].ContentType);
    }

    [Fact]
    public async Task Long_bodies_are_cut_and_timeouts_and_errors_are_readable()
    {
        var big = new RecordingHandler(_ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(new byte[5000]) });
        var response = await new HttpSender((_, _) => big).SendAsync(new PreparedRequest { Url = "https://bookstore.example/" },
            new SendOptions { MaxResponseBytes = 1000 }, TestContext.Current.CancellationToken);
        Assert.True(response.Truncated);
        Assert.Equal(1000, response.Body.Length);

        var slow = new RecordingHandler(_ => throw new InvalidOperationException("unused"), delay: TimeSpan.FromSeconds(5));
        var timeout = await Assert.ThrowsAsync<HttpSendException>(() => new HttpSender((_, _) => slow).SendAsync(
            new PreparedRequest { Url = "https://bookstore.example/" }, new SendOptions { Timeout = TimeSpan.FromMilliseconds(100) },
            TestContext.Current.CancellationToken));
        Assert.Contains("No response after", timeout.Message, StringComparison.Ordinal);

        var refused = new RecordingHandler(_ => throw new HttpRequestException(HttpRequestError.ConnectionError, "refused"));
        var error = await Assert.ThrowsAsync<HttpSendException>(() => new HttpSender((_, _) => refused).SendAsync(
            new PreparedRequest { Url = "https://localhost:5001/" }, new SendOptions(), TestContext.Current.CancellationToken));
        Assert.Equal("Couldn't connect to localhost:5001. Is it running?", error.Message);

        await Assert.ThrowsAsync<HttpSendException>(() => new HttpSender().SendAsync(
            new PreparedRequest { Errors = ["Unknown variable"] }, new SendOptions(), TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Talks_to_a_real_local_server()
    {
        var port = FreePort();
        using var listener = new HttpListener();
        listener.Prefixes.Add($"http://127.0.0.1:{port}/");
        listener.Start();
        var serve = Task.Run(async () =>
        {
            var ctx = await listener.GetContextAsync();
            using var reader = new StreamReader(ctx.Request.InputStream);
            var body = await reader.ReadToEndAsync();
            var bytes = Encoding.UTF8.GetBytes($"{ctx.Request.HttpMethod} {ctx.Request.Url!.PathAndQuery} {ctx.Request.Headers["X-Test"]} {body}");
            ctx.Response.ContentType = "text/plain";
            await ctx.Response.OutputStream.WriteAsync(bytes);
            ctx.Response.Close();
        }, TestContext.Current.CancellationToken);

        var response = await new HttpSender().SendAsync(new PreparedRequest
        {
            Method = "PATCH",
            Url = $"http://127.0.0.1:{port}/books/1?x=1",
            Headers = [new HeaderValue("X-Test", "yes")],
            Body = "hi"u8.ToArray(),
            BodyText = "hi",
        }, new SendOptions(), TestContext.Current.CancellationToken);
        await serve;

        Assert.Equal("PATCH /books/1?x=1 yes hi", Encoding.UTF8.GetString(response.Body));
    }

    [Fact]
    public void Prepare_reads_body_files_and_checks_the_url()
    {
        var http = _temp.Write("api/books.http", string.Empty);
        _temp.Write("api/book.json", """{"title":"{{title}}"}""");
        var doc = HttpFileParser.Parse("""
            @title = Dune
            POST https://bookstore.example/books

            <@ ./book.json

            ###
            POST https://bookstore.example/books

            < ./book.json

            ###
            GET {{nope}}/books

            ###
            GET ftp://bookstore.example/
            """);

        var withVariables = RequestPreparer.Prepare(doc, doc.Requests[0], http, new VariableContext());
        Assert.True(withVariables.CanSend);
        Assert.Equal("""{"title":"Dune"}""", Encoding.UTF8.GetString(withVariables.Body!));

        var raw = RequestPreparer.Prepare(doc, doc.Requests[1], http, new VariableContext());
        Assert.Equal("""{"title":"{{title}}"}""", Encoding.UTF8.GetString(raw.Body!));

        var unknown = RequestPreparer.Prepare(doc, doc.Requests[2], http, new VariableContext());
        Assert.Equal(["Unknown variable {{nope}} (no environment selected)."], unknown.Errors);

        var ftp = RequestPreparer.Prepare(doc, doc.Requests[3], http, new VariableContext());
        Assert.Contains("isn't an http:// or https:// URL", ftp.Errors[0], StringComparison.Ordinal);

        _temp.Write("api/missing.http", string.Empty);
        var missingDoc = HttpFileParser.Parse("POST https://bookstore.example/\n\n< ./nothing.json");
        Assert.Contains("Body file not found", RequestPreparer.Prepare(missingDoc, missingDoc.Requests[0], http, new VariableContext()).Errors[0], StringComparison.Ordinal);
    }

    [Fact]
    public void Body_decoder_pretty_prints_and_detects_binary()
    {
        var json = BodyDecoder.Decode("""{"a":1,"b":"é"}"""u8.ToArray(), "application/problem+json");
        Assert.Equal(BodyKind.Json, json.Kind);
        Assert.Contains("\n  \"a\": 1", json.Display.ReplaceLineEndings("\n"), StringComparison.Ordinal);
        Assert.Contains("é", json.Display, StringComparison.Ordinal);

        var xml = BodyDecoder.Decode("<a><b>1</b></a>"u8.ToArray(), "application/xml");
        Assert.Equal(BodyKind.Xml, xml.Kind);
        Assert.Contains("  <b>1</b>", xml.Display, StringComparison.Ordinal);

        Assert.Equal(BodyKind.Binary, BodyDecoder.Decode([0x89, 0x50, 0x4E, 0x47], "image/png").Kind);
        Assert.Equal(BodyKind.Empty, BodyDecoder.Decode([], null).Kind);
        Assert.Equal(BodyKind.Text, BodyDecoder.Decode("not { json"u8.ToArray(), "text/plain").Kind);

        var latin1 = BodyDecoder.Decode([0x63, 0x61, 0x66, 0xE9], "text/plain; charset=iso-8859-1");
        Assert.Equal("café", latin1.Text);
    }

    [Fact]
    public void Curl_command_quotes_everything()
    {
        var curl = CurlExporter.ToCurl(new PreparedRequest
        {
            Method = "POST",
            Url = "https://bookstore.example/books?q=a&b=c",
            Headers = [new HeaderValue("Content-Type", "application/json")],
            BodyText = """{"title":"It's"}""",
            Body = [1],
        });

        Assert.Equal("""
            curl -X POST 'https://bookstore.example/books?q=a&b=c' \
              -H 'Content-Type: application/json' \
              --data-raw '{"title":"It'\''s"}'
            """.ReplaceLineEndings("\n"), curl);
        Assert.Equal("curl 'https://bookstore.example/'", CurlExporter.ToCurl(new PreparedRequest { Url = "https://bookstore.example/" }));
    }

    [Fact]
    public void Loopback_hosts()
    {
        Assert.True(HttpSender.IsLoopback("localhost"));
        Assert.True(HttpSender.IsLoopback("api.localhost"));
        Assert.True(HttpSender.IsLoopback("127.0.0.1"));
        Assert.True(HttpSender.IsLoopback("[::1]"));
        Assert.False(HttpSender.IsLoopback("bookstore.example"));
        Assert.False(HttpSender.IsLoopback("localhost.bookstore.example"));
    }

    private static int FreePort()
    {
        using var socket = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0);
        socket.Start();
        return ((IPEndPoint)socket.LocalEndpoint).Port;
    }
}

internal sealed record SentMessage(HttpMethod Method, Version Version, System.Net.Http.Headers.HttpRequestHeaders Headers, string? ContentType, string? Body);

internal sealed class RecordingHandler(Func<HttpRequestMessage, HttpResponseMessage> respond, TimeSpan? delay = null) : HttpMessageHandler
{
    public List<SentMessage> Requests { get; } = [];

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        if (delay is { } wait)
        {
            await Task.Delay(wait, cancellationToken);
        }

        var body = request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken);
        Requests.Add(new SentMessage(request.Method, request.Version, request.Headers, request.Content?.Headers.ContentType?.ToString(), body));
        var response = respond(request);
        response.RequestMessage = request;
        return response;
    }
}
