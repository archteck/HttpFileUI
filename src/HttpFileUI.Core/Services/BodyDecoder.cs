using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Xml;
using System.Xml.Linq;
using HttpFileUI.Core.Models;

namespace HttpFileUI.Core.Services;

public enum BodyKind
{
    Empty,
    Text,
    Json,
    Xml,
    Html,
    Binary,
}

/// <summary>A response body turned into text.</summary>
public sealed record DecodedBody(BodyKind Kind, string Text, string? Pretty)
{
    public string Display => Pretty ?? Text;
}

/// <summary>Turns response bytes into text, by the charset of Content-Type (UTF-8 otherwise), and pretty-prints JSON and XML.</summary>
public static class BodyDecoder
{
    private static readonly JsonWriterOptions s_writerOptions = new()
    {
        Indented = true,
        // The text is only shown, never put in a web page: keep non-ASCII and <>& readable.
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    public static DecodedBody Decode(ReceivedResponse response)
    {
        ArgumentNullException.ThrowIfNull(response);
        return Decode(response.Body, response.ContentType);
    }

    public static DecodedBody Decode(byte[] body, string? contentType)
    {
        ArgumentNullException.ThrowIfNull(body);
        if (body.Length == 0)
        {
            return new DecodedBody(BodyKind.Empty, string.Empty, null);
        }

        var mediaType = (contentType ?? string.Empty).Split(';')[0].Trim().ToLowerInvariant();
        if (IsBinary(mediaType, body))
        {
            return new DecodedBody(BodyKind.Binary, string.Empty, null);
        }

        var text = GetEncoding(contentType, body, out var preamble).GetString(body, preamble, body.Length - preamble);
        var trimmed = text.TrimStart();
        if (mediaType.Contains("json", StringComparison.Ordinal)
            || (mediaType is "" or "text/plain" && (trimmed.StartsWith('{') || trimmed.StartsWith('['))))
        {
            return new DecodedBody(BodyKind.Json, text, PrettyJson(text));
        }

        if (mediaType.Contains("html", StringComparison.Ordinal))
        {
            return new DecodedBody(BodyKind.Html, text, null);
        }

        if (mediaType.EndsWith("xml", StringComparison.Ordinal) || mediaType.Contains("+xml", StringComparison.Ordinal)
                                                                || (mediaType.Length == 0 && trimmed.StartsWith('<')))
        {
            return new DecodedBody(BodyKind.Xml, text, PrettyXml(text));
        }

        return new DecodedBody(BodyKind.Text, text, null);
    }

    public static string? PrettyJson(string text)
    {
        try
        {
            using var doc = JsonDocument.Parse(text);
            using var stream = new MemoryStream();
            using (var writer = new Utf8JsonWriter(stream, s_writerOptions))
            {
                doc.WriteTo(writer);
            }

            return Encoding.UTF8.GetString(stream.ToArray());
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public static string? PrettyXml(string text)
    {
        try
        {
            using var reader = XmlReader.Create(new StringReader(text),
                new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null });
            var doc = XDocument.Load(reader);
            return doc.Declaration is null ? doc.ToString() : doc.Declaration + Environment.NewLine + doc;
        }
        catch (XmlException)
        {
            return null;
        }
    }

    private static bool IsBinary(string mediaType, byte[] body)
    {
        if (mediaType.StartsWith("text/", StringComparison.Ordinal) || mediaType.Contains("json", StringComparison.Ordinal)
                                                                    || mediaType.Contains("xml", StringComparison.Ordinal)
                                                                    || mediaType.Contains("javascript", StringComparison.Ordinal)
                                                                    || mediaType is "application/x-www-form-urlencoded" or "application/graphql")
        {
            return false;
        }

        if (mediaType.StartsWith("image/", StringComparison.Ordinal) || mediaType.StartsWith("audio/", StringComparison.Ordinal)
                                                                     || mediaType.StartsWith("video/", StringComparison.Ordinal)
                                                                     || mediaType is "application/octet-stream" or "application/pdf" or "application/zip")
        {
            return true;
        }

        // Unknown type: binary if the start has NUL bytes.
        return body.AsSpan(0, Math.Min(body.Length, 512)).Contains((byte)0);
    }

    private static Encoding GetEncoding(string? contentType, byte[] body, out int preamble)
    {
        preamble = 0;
        if (body.Length >= 3 && body[0] == 0xEF && body[1] == 0xBB && body[2] == 0xBF)
        {
            preamble = 3;
            return Encoding.UTF8;
        }

        var charset = (contentType ?? string.Empty).Split(';').Skip(1).Select(p => p.Trim())
            .FirstOrDefault(p => p.StartsWith("charset=", StringComparison.OrdinalIgnoreCase))?[8..].Trim('"', ' ');
        if (!string.IsNullOrEmpty(charset))
        {
            try
            {
                return Encoding.GetEncoding(charset);
            }
            catch (ArgumentException)
            {
                // Unknown charset: fall back to UTF-8.
            }
        }

        return Encoding.UTF8;
    }
}
