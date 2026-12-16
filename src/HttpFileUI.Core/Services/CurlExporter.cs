using System.Text;
using HttpFileUI.Core.Models;

namespace HttpFileUI.Core.Services;

/// <summary>A prepared request as a curl command line (POSIX shell quoting, works in bash, zsh and PowerShell 7).</summary>
public static class CurlExporter
{
    public static string ToCurl(PreparedRequest request, string? bodyFilePath = null)
    {
        ArgumentNullException.ThrowIfNull(request);
        var sb = new StringBuilder("curl");
        if (request.Method != "GET" || request.Body is not null)
        {
            sb.Append(" -X ").Append(request.Method);
        }

        sb.Append(' ').Append(Quote(request.Url));
        if (request.Version is "HTTP/2" or "HTTP/2.0")
        {
            sb.Append(" --http2");
        }
        else if (request.Version is "HTTP/1.1")
        {
            sb.Append(" --http1.1");
        }

        foreach (var header in request.Headers)
        {
            sb.Append(" \\\n  -H ").Append(Quote($"{header.Name}: {header.Value}"));
        }

        if (bodyFilePath is not null)
        {
            sb.Append(" \\\n  --data-binary ").Append(Quote("@" + bodyFilePath));
        }
        else if (request.BodyText is { } body && request.Body is not null)
        {
            sb.Append(" \\\n  --data-raw ").Append(Quote(body));
        }

        return sb.ToString();
    }

    /// <summary>Single quotes; a ' inside becomes '\''.</summary>
    public static string Quote(string value) => "'" + (value ?? string.Empty).Replace("'", "'\\''", StringComparison.Ordinal) + "'";
}
