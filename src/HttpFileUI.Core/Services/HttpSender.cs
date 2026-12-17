using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Security;
using System.Security.Authentication;
using HttpFileUI.Core.Models;

namespace HttpFileUI.Core.Services;

/// <summary>How requests are sent.</summary>
public sealed record SendOptions
{
    public TimeSpan Timeout { get; init; } = TimeSpan.FromSeconds(100);

    public bool FollowRedirects { get; init; } = true;

    /// <summary>
    /// Accept certificates that fail validation, but only for localhost / 127.0.0.1 / ::1 (the ASP.NET development
    /// certificate before <c>dotnet dev-certs https --trust</c>). Other hosts are always validated.
    /// </summary>
    public bool TrustLocalhostCertificates { get; init; }

    /// <summary>Response bodies longer than this are cut.</summary>
    public int MaxResponseBytes { get; init; } = 20 * 1024 * 1024;
}

public interface IHttpSender
{
    /// <summary>Sends the request. Network failures and timeouts throw <see cref="HttpSendException"/>.</summary>
    Task<ReceivedResponse> SendAsync(PreparedRequest request, SendOptions options, CancellationToken ct = default);
}

public sealed class HttpSendException(string message, Exception? inner = null) : Exception(message, inner)
{
    public HttpSendException()
        : this("The request failed.")
    {
    }

    public HttpSendException(string message)
        : this(message, null)
    {
    }
}

/// <summary>Sends requests with HttpClient. No cookies are kept between requests.</summary>
public sealed class HttpSender(Func<SendOptions, bool, HttpMessageHandler>? handlerFactory = null) : IHttpSender
{
    private readonly Func<SendOptions, bool, HttpMessageHandler> _handlerFactory = handlerFactory ?? CreateHandler;

    public async Task<ReceivedResponse> SendAsync(PreparedRequest request, SendOptions options, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(options);
        if (!request.CanSend)
        {
            throw new HttpSendException(request.Errors[0]);
        }

        using var message = BuildMessage(request);
        var follow = options.FollowRedirects && !request.NoRedirect;
        using var handler = _handlerFactory(options, follow);
        using var client = new HttpClient(handler, disposeHandler: false) { Timeout = Timeout.InfiniteTimeSpan };
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(options.Timeout);

        var watch = Stopwatch.StartNew();
        try
        {
            using var response = await client.SendAsync(message, HttpCompletionOption.ResponseHeadersRead, timeout.Token).ConfigureAwait(false);
            var (body, truncated) = await ReadBodyAsync(response.Content, options.MaxResponseBytes, timeout.Token).ConfigureAwait(false);
            watch.Stop();

            var headers = response.Headers.Concat(response.Content.Headers)
                .SelectMany(h => h.Value.Select(v => new HeaderValue(h.Key, v)))
                .ToList();
            if (response.TrailingHeaders.Any())
            {
                headers.AddRange(response.TrailingHeaders.SelectMany(h => h.Value.Select(v => new HeaderValue(h.Key, v))));
            }

            return new ReceivedResponse
            {
                StatusCode = (int)response.StatusCode,
                ReasonPhrase = response.ReasonPhrase ?? response.StatusCode.ToString(),
                Version = $"HTTP/{response.Version}",
                Headers = headers,
                Body = body,
                Truncated = truncated,
                ContentLength = response.Content.Headers.ContentLength,
                Elapsed = watch.Elapsed,
                FinalUrl = response.RequestMessage?.RequestUri?.ToString(),
            };
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new HttpSendException($"No response after {options.Timeout.TotalSeconds:0} s (the timeout is in View > Timeout).");
        }
        catch (HttpRequestException ex)
        {
            throw new HttpSendException(Describe(ex, request.Url), ex);
        }
    }

    internal static HttpRequestMessage BuildMessage(PreparedRequest request)
    {
        var message = new HttpRequestMessage(new HttpMethod(request.Method), request.Url);
        switch (request.Version)
        {
            case "HTTP/1.0":
                message.Version = HttpVersion.Version10;
                message.VersionPolicy = HttpVersionPolicy.RequestVersionExact;
                break;
            case "HTTP/1.1":
                message.Version = HttpVersion.Version11;
                message.VersionPolicy = HttpVersionPolicy.RequestVersionExact;
                break;
            case "HTTP/2" or "HTTP/2.0":
                message.Version = HttpVersion.Version20;
                message.VersionPolicy = HttpVersionPolicy.RequestVersionOrLower;
                break;
            case "HTTP/3" or "HTTP/3.0":
                message.Version = HttpVersion.Version30;
                message.VersionPolicy = HttpVersionPolicy.RequestVersionOrLower;
                break;
        }

        if (request.Body is { } body)
        {
            message.Content = new ByteArrayContent(body);
        }

        foreach (var header in request.Headers)
        {
            if (message.Headers.TryAddWithoutValidation(header.Name, header.Value))
            {
                continue;
            }

            // Content-Type, Content-Length & co. belong to the content.
            message.Content ??= new ByteArrayContent([]);
            if (header.Name.Equals("Content-Length", StringComparison.OrdinalIgnoreCase))
            {
                continue; // HttpClient sets it from the body.
            }

            message.Content.Headers.TryAddWithoutValidation(header.Name, header.Value);
        }

        if (message.Content is not null && message.Content.Headers.ContentType is null && request.Body is { Length: > 0 }
            && !request.Headers.Any(h => h.Name.Equals("Content-Type", StringComparison.OrdinalIgnoreCase)))
        {
            // Like Visual Studio: without a Content-Type, the body goes as plain text.
            message.Content.Headers.ContentType = new MediaTypeHeaderValue("text/plain") { CharSet = "utf-8" };
        }

        return message;
    }

    private static async Task<(byte[] Body, bool Truncated)> ReadBodyAsync(HttpContent content, int max, CancellationToken ct)
    {
        await using var stream = await content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        using var buffer = new MemoryStream();
        var chunk = new byte[81920];
        int read;
        while ((read = await stream.ReadAsync(chunk, ct).ConfigureAwait(false)) > 0)
        {
            var room = max - (int)buffer.Length;
            if (read > room)
            {
                buffer.Write(chunk, 0, room);
                return (buffer.ToArray(), true);
            }

            buffer.Write(chunk, 0, read);
        }

        return (buffer.ToArray(), false);
    }

    private static string Describe(HttpRequestException ex, string url)
    {
        var host = Uri.TryCreate(url, UriKind.Absolute, out var uri) ? uri.Authority : url;
        if (ex.InnerException is AuthenticationException)
        {
            return uri is not null && IsLoopback(uri.Host)
                ? $"The certificate of {host} isn't trusted. Run \"dotnet dev-certs https --trust\", or turn on View > Accept localhost certificates."
                : $"The certificate of {host} isn't trusted: {ex.InnerException.Message}";
        }

        return ex.HttpRequestError switch
        {
            HttpRequestError.NameResolutionError => $"Couldn't find {host} (DNS).",
            HttpRequestError.ConnectionError => $"Couldn't connect to {host}. Is it running?",
            _ => ex.InnerException is { } inner ? $"{ex.Message} {inner.Message}" : ex.Message,
        };
    }

    internal static bool IsLoopback(string host) =>
        host.Equals("localhost", StringComparison.OrdinalIgnoreCase)
        || host.EndsWith(".localhost", StringComparison.OrdinalIgnoreCase)
        || (IPAddress.TryParse(host.Trim('[', ']'), out var ip) && IPAddress.IsLoopback(ip));

    /// <summary>A plain client with the same certificate and redirect rules, for downloads such as an OpenAPI description.</summary>
    public static HttpClient CreateClient(SendOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        return new HttpClient(CreateHandler(options, followRedirects: true)) { Timeout = options.Timeout };
    }

    private static SocketsHttpHandler CreateHandler(SendOptions options, bool followRedirects)
    {
        var handler = new SocketsHttpHandler
        {
            AllowAutoRedirect = followRedirects,
            AutomaticDecompression = DecompressionMethods.All,
            UseCookies = false,
            ConnectTimeout = TimeSpan.FromSeconds(Math.Min(30, options.Timeout.TotalSeconds)),
        };
        if (options.TrustLocalhostCertificates)
        {
            handler.SslOptions = new SslClientAuthenticationOptions
            {
                RemoteCertificateValidationCallback = (sender, _, _, errors) =>
                    errors == SslPolicyErrors.None
                    || (sender is SslStream stream && IsLoopback(stream.TargetHostName)),
            };
        }

        return handler;
    }
}
