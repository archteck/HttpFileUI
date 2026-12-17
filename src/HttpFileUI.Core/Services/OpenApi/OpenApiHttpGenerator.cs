using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.OpenApi;
using Microsoft.OpenApi.Reader;

namespace HttpFileUI.Core.Services.OpenApi;

/// <summary>What came out of an OpenAPI description.</summary>
public sealed record OpenApiHttpResult(string Text, string Title, int RequestCount, IReadOnlyList<string> Warnings);

/// <summary>
/// Writes a .http file with one request per operation of an OpenAPI description (2.0, 3.0, 3.1 or 3.2, JSON or YAML),
/// read with Microsoft.OpenApi, the same library Kiota uses. Path parameters become file variables, required query
/// and header parameters get sample values, and JSON bodies are filled from the schema or its examples.
/// </summary>
public static partial class OpenApiHttpGenerator
{
    private const int MaxDepth = 6;
    private const string BaseUrlVariable = "baseUrl";
    private const string LocalBaseUrl = "https://localhost:5001";

    private static readonly HttpMethod[] s_methodOrder =
        [HttpMethod.Get, HttpMethod.Post, HttpMethod.Put, HttpMethod.Patch, HttpMethod.Delete, HttpMethod.Head, HttpMethod.Options, HttpMethod.Trace];

    private static readonly JsonSerializerOptions s_json = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    [GeneratedRegex(@"\{(?<name>[^{}/]+)\}")]
    private static partial Regex PathParameterRegex();

    [GeneratedRegex(@"[^A-Za-z0-9_]+")]
    private static partial Regex NotIdentifierRegex();

    /// <summary>Reads a description from a file path or an http(s) URL and writes the .http text.</summary>
    public static async Task<OpenApiHttpResult> GenerateAsync(string pathOrUrl, HttpClient? http = null, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(pathOrUrl);
        pathOrUrl = pathOrUrl.Trim();
        byte[] bytes;
        Uri? source = null;
        if (Uri.TryCreate(pathOrUrl, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https")
        {
            source = uri;
            if (http is null)
            {
                using var client = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
                bytes = await client.GetByteArrayAsync(uri, cancellationToken).ConfigureAwait(false);
            }
            else
            {
                bytes = await http.GetByteArrayAsync(uri, cancellationToken).ConfigureAwait(false);
            }
        }
        else
        {
            bytes = await File.ReadAllBytesAsync(pathOrUrl, cancellationToken).ConfigureAwait(false);
        }

        return await GenerateAsync(bytes, source, Path.GetFileName(source?.AbsolutePath ?? pathOrUrl), cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Reads a description from its bytes. <paramref name="source"/> resolves relative server URLs.</summary>
    public static async Task<OpenApiHttpResult> GenerateAsync(byte[] description, Uri? source, string sourceName, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(description);
        var settings = new OpenApiReaderSettings
        {
            // Never fetch other files or URLs that the description points to.
            LoadExternalRefs = false,
        };
        settings.AddYamlReader();
        using var stream = new MemoryStream(description);
        var format = LooksLikeJson(description) ? OpenApiConstants.Json : OpenApiConstants.Yaml;
        var result = await OpenApiDocument.LoadAsync(stream, format, settings, cancellationToken).ConfigureAwait(false);
        if (result.Document is not { } document || document.Paths is null)
        {
            var errors = result.Diagnostic?.Errors.Select(e => e.Message).Take(3) ?? [];
            throw new InvalidDataException($"Not an OpenAPI description. {string.Join(" ", errors)}".Trim());
        }

        var warnings = new List<string>();
        if (result.Diagnostic?.Errors is { Count: > 0 } readErrors)
        {
            warnings.Add($"The description has {readErrors.Count} problem(s); the first: {readErrors[0].Message}");
        }

        return Generate(document, source, sourceName, warnings);
    }

    internal static OpenApiHttpResult Generate(OpenApiDocument document, Uri? source, string sourceName, List<string> warnings)
    {
        var title = document.Info?.Title is { Length: > 0 } t ? t : Path.GetFileNameWithoutExtension(sourceName);
        var header = new StringBuilder();
        var requests = new StringBuilder();
        var pathVariables = new SortedDictionary<string, string>(StringComparer.Ordinal);
        var authHeaders = new List<string>();
        var authVariables = new SortedDictionary<string, string>(StringComparer.Ordinal);
        var usedNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var count = 0;

        foreach (var (path, item) in document.Paths)
        {
            if (item.Operations is null)
            {
                continue;
            }

            foreach (var (method, operation) in item.Operations.OrderBy(o => MethodRank(o.Key)))
            {
                count++;
                var parameters = MergeParameters(item.Parameters, operation.Parameters);
                WriteRequest(requests, document, path, method, operation, parameters, pathVariables, authHeaders, authVariables, usedNames);
            }
        }

        var baseUrl = BaseUrl(document, source, out var baseUrlNote);
        header.Append("# ").Append(title);
        if (document.Info?.Version is { Length: > 0 } version)
        {
            header.Append(' ').Append(version);
        }

        header.Append('\n').Append("# Generated by HttpFileUI from ").Append(sourceName).Append('\n');
        if (baseUrlNote is not null)
        {
            header.Append("# ").Append(baseUrlNote).Append('\n');
        }

        header.Append('\n').Append('@').Append(BaseUrlVariable).Append(" = ").Append(baseUrl).Append('\n');
        foreach (var (name, value) in authVariables)
        {
            header.Append('@').Append(name).Append(" = ").Append(value).Append('\n');
        }

        foreach (var (name, value) in pathVariables)
        {
            header.Append('@').Append(name).Append(" = ").Append(value).Append('\n');
        }

        if (count == 0)
        {
            warnings.Add("The description has no operations.");
        }

        return new OpenApiHttpResult(header.Append(requests).ToString(), title, count, warnings);
    }

    private static void WriteRequest(StringBuilder text, OpenApiDocument document, string path, HttpMethod method, OpenApiOperation operation,
        IReadOnlyList<IOpenApiParameter> parameters, SortedDictionary<string, string> pathVariables, List<string> authHeaders,
        SortedDictionary<string, string> authVariables, HashSet<string> usedNames)
    {
        var heading = OneLine(operation.Summary) ?? $"{method.Method} {path}";
        text.Append("\n### ").Append(heading).Append('\n');
        if (RequestName(operation, method, path, usedNames) is { } name)
        {
            text.Append("# @name ").Append(name).Append('\n');
        }

        if (OneLine(operation.Description) is { } description && description != heading)
        {
            text.Append("# ").Append(description).Append('\n');
        }

        if (operation.Deprecated)
        {
            text.Append("# Deprecated.\n");
        }

        var url = PathParameterRegex().Replace(path, m =>
        {
            var parameterName = m.Groups["name"].Value;
            var variable = VariableName(parameterName);
            var parameter = parameters.FirstOrDefault(p => p.In == ParameterLocation.Path && p.Name == parameterName);
            pathVariables.TryAdd(variable, Sample(parameter));
            return "{{" + variable + "}}";
        });

        var optional = new List<string>();
        var query = new List<string>();
        var headers = new List<string>();
        foreach (var parameter in parameters)
        {
            if (parameter.Name is not { Length: > 0 } parameterName)
            {
                continue;
            }

            switch (parameter.In)
            {
                case ParameterLocation.Query when parameter.Required:
                    query.Add($"{Uri.EscapeDataString(parameterName)}={Uri.EscapeDataString(Sample(parameter))}");
                    break;
                case ParameterLocation.Header when parameter.Required:
                    headers.Add($"{parameterName}: {Sample(parameter)}");
                    break;
                case ParameterLocation.Query or ParameterLocation.Header or ParameterLocation.Cookie:
                    optional.Add($"{parameterName} ({parameter.In.ToString()!.ToLowerInvariant()})");
                    break;
            }
        }

        if (optional.Count > 0)
        {
            text.Append("# Optional: ").Append(string.Join(", ", optional)).Append('\n');
        }

        text.Append(method.Method).Append(" {{").Append(BaseUrlVariable).Append("}}").Append(url).Append('\n');
        for (var i = 0; i < query.Count; i++)
        {
            text.Append("    ").Append(i == 0 ? '?' : '&').Append(query[i]).Append('\n');
        }

        if (AcceptHeader(operation) is { } accept)
        {
            text.Append("Accept: ").Append(accept).Append('\n');
        }

        foreach (var line in Auth(document, operation, authVariables))
        {
            text.Append(line).Append('\n');
        }

        foreach (var line in headers)
        {
            text.Append(line).Append('\n');
        }

        if (operation.RequestBody?.Content is { Count: > 0 } content)
        {
            WriteBody(text, content);
        }
    }

    private static void WriteBody(StringBuilder text, IDictionary<string, IOpenApiMediaType> content)
    {
        var (mediaType, media) = content.FirstOrDefault(c => IsJson(c.Key));
        if (mediaType is not null)
        {
            text.Append("Content-Type: ").Append(mediaType).Append("\n\n");
            var body = Example(media) ?? SampleJson(media.Schema, new Stack<IOpenApiSchema>(), forRequest: true) ?? new JsonObject();
            text.Append(body.ToJsonString(s_json).Replace("\r\n", "\n", StringComparison.Ordinal)).Append('\n');
            return;
        }

        (mediaType, media) = content.FirstOrDefault(c => c.Key.Equals("application/x-www-form-urlencoded", StringComparison.OrdinalIgnoreCase));
        if (mediaType is not null)
        {
            text.Append("Content-Type: ").Append(mediaType).Append("\n\n");
            var fields = Properties(media.Schema)
                .Where(p => !p.Value.ReadOnly)
                .Select(p => $"{Uri.EscapeDataString(p.Key)}={Uri.EscapeDataString(Scalar(p.Value))}");
            text.Append(string.Join('&', fields)).Append('\n');
            return;
        }

        (mediaType, media) = content.First();
        text.Append("Content-Type: ").Append(mediaType).Append("\n\n");
        if (mediaType.StartsWith("text/", StringComparison.OrdinalIgnoreCase))
        {
            text.Append(Example(media)?.ToString() ?? "text").Append('\n');
        }
        else
        {
            text.Append("# Fill in the ").Append(mediaType).Append(" body, or send a file with: < ./path/to/file\n");
        }
    }

    private static IEnumerable<string> Auth(OpenApiDocument document, OpenApiOperation operation, SortedDictionary<string, string> variables)
    {
        var requirements = operation.Security ?? document.Security;
        if (requirements is null || requirements.Count == 0)
        {
            yield break;
        }

        // An empty requirement means "anonymous is fine": then no header is needed.
        if (requirements.Any(r => r.Count == 0))
        {
            yield break;
        }

        foreach (var scheme in requirements[0].Keys)
        {
            switch (scheme.Type)
            {
                case SecuritySchemeType.Http when string.Equals(scheme.Scheme, "basic", StringComparison.OrdinalIgnoreCase):
                    // The value is base64 of "user:password".
                    variables.TryAdd("basicCredentials", string.Empty);
                    yield return "Authorization: Basic {{basicCredentials}}";
                    break;
                case SecuritySchemeType.Http:
                case SecuritySchemeType.OAuth2:
                case SecuritySchemeType.OpenIdConnect:
                    variables.TryAdd("token", string.Empty);
                    yield return "Authorization: Bearer {{token}}";
                    break;
                case SecuritySchemeType.ApiKey when scheme.In == ParameterLocation.Header && scheme.Name is { Length: > 0 } header:
                    variables.TryAdd("apiKey", string.Empty);
                    yield return $"{header}: {{{{apiKey}}}}";
                    break;
            }
        }
    }

    private static string? AcceptHeader(OpenApiOperation operation)
    {
        var types = operation.Responses?
            .Where(r => r.Key.StartsWith('2') || r.Key == "default")
            .SelectMany(r => r.Value.Content?.Keys ?? [])
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList() ?? [];
        return types.FirstOrDefault(IsJson) ?? types.FirstOrDefault();
    }

    private static string BaseUrl(OpenApiDocument document, Uri? source, out string? note)
    {
        note = null;
        var server = document.Servers?.FirstOrDefault(s => !string.IsNullOrWhiteSpace(s.Url));
        if (server?.Url is not { } url)
        {
            if (source is not null)
            {
                return source.GetLeftPart(UriPartial.Authority);
            }

            note = "The description names no server: change baseUrl.";
            return LocalBaseUrl;
        }

        if (server.Variables is not null)
        {
            foreach (var (name, variable) in server.Variables)
            {
                url = url.Replace("{" + name + "}", variable.Default ?? variable.Enum?.FirstOrDefault() ?? string.Empty, StringComparison.Ordinal);
            }
        }

        url = url.TrimEnd('/');
        if (Uri.TryCreate(url, UriKind.Absolute, out var absolute) && absolute.Scheme is "http" or "https")
        {
            return url;
        }

        if (source is not null && Uri.TryCreate(source, url, out var resolved))
        {
            return resolved.ToString().TrimEnd('/');
        }

        note = $"The server URL \"{url}\" is relative: check baseUrl.";
        return LocalBaseUrl + (url.StartsWith('/') ? url : "/" + url);
    }

    private static List<IOpenApiParameter> MergeParameters(IList<IOpenApiParameter>? pathLevel, IList<IOpenApiParameter>? operationLevel)
    {
        var merged = new List<IOpenApiParameter>(operationLevel ?? []);
        foreach (var parameter in pathLevel ?? [])
        {
            if (!merged.Any(p => p.Name == parameter.Name && p.In == parameter.In))
            {
                merged.Add(parameter);
            }
        }

        return merged;
    }

    private static string? RequestName(OpenApiOperation operation, HttpMethod method, string path, HashSet<string> used)
    {
        var raw = operation.OperationId is { Length: > 0 } id ? id : $"{method.Method.ToLowerInvariant()} {path.Trim('/')}";
        var name = NotIdentifierRegex().Replace(raw, "_").Trim('_');
        if (name.Length == 0)
        {
            return null;
        }

        if (char.IsAsciiDigit(name[0]))
        {
            name = "op_" + name;
        }

        var unique = name;
        for (var i = 2; !used.Add(unique); i++)
        {
            unique = $"{name}_{i}";
        }

        return unique;
    }

    private static string VariableName(string parameter)
    {
        var name = NotIdentifierRegex().Replace(parameter, "_").Trim('_');
        return name.Length == 0 || char.IsAsciiDigit(name[0]) ? "p_" + name : name;
    }

    private static string? OneLine(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        var line = text.Trim().Split('\n')[0].Trim();
        return line.Length > 120 ? line[..117] + "..." : line;
    }

    private static int MethodRank(HttpMethod method)
    {
        var index = Array.IndexOf(s_methodOrder, method);
        return index < 0 ? s_methodOrder.Length : index;
    }

    private static bool IsJson(string mediaType) =>
        mediaType.Split(';')[0].Trim() is var type
        && (type.Equals("application/json", StringComparison.OrdinalIgnoreCase)
            || type.EndsWith("+json", StringComparison.OrdinalIgnoreCase)
            || type.Equals("text/json", StringComparison.OrdinalIgnoreCase));

    private static bool LooksLikeJson(byte[] bytes)
    {
        foreach (var b in bytes)
        {
            if (b is (byte)' ' or (byte)'\t' or (byte)'\r' or (byte)'\n' or 0xEF or 0xBB or 0xBF)
            {
                continue;
            }

            return b is (byte)'{' or (byte)'[';
        }

        return false;
    }

    private static JsonNode? Example(IOpenApiMediaType? media)
    {
        if (media?.Example is { } example)
        {
            return example.DeepClone();
        }

        return media?.Examples?.Values.Select(e => e.Value).FirstOrDefault(v => v is not null)?.DeepClone();
    }

    /// <summary>A sample for a path, query or header parameter, as text.</summary>
    private static string Sample(IOpenApiParameter? parameter)
    {
        if (parameter?.Example is { } example)
        {
            return AsText(example);
        }

        if (parameter?.Examples?.Values.Select(e => e.Value).FirstOrDefault(v => v is not null) is { } named)
        {
            return AsText(named);
        }

        return parameter?.Schema is { } schema ? Scalar(schema) : "1";
    }

    private static string Scalar(IOpenApiSchema schema) =>
        SampleJson(schema, new Stack<IOpenApiSchema>(), forRequest: true) is { } node ? AsText(node) : "value";

    private static string AsText(JsonNode node) =>
        node.GetValueKind() == JsonValueKind.String ? node.GetValue<string>() : node.ToJsonString(s_json);

    private static IEnumerable<KeyValuePair<string, IOpenApiSchema>> Properties(IOpenApiSchema? schema)
    {
        schema = Resolve(schema);
        if (schema is null)
        {
            yield break;
        }

        foreach (var part in schema.AllOf ?? [])
        {
            foreach (var property in Properties(part))
            {
                yield return property;
            }
        }

        foreach (var property in schema.Properties ?? new Dictionary<string, IOpenApiSchema>())
        {
            yield return property;
        }
    }

    internal static JsonNode? SampleJson(IOpenApiSchema? schema, Stack<IOpenApiSchema> path, bool forRequest)
    {
        var target = Resolve(schema);
        if (target is null || path.Count >= MaxDepth || path.Contains(target, ReferenceEqualityComparer.Instance))
        {
            return null;
        }

#pragma warning disable CS0618 // "example" of OpenAPI 3.0 still lands here
        if (target.Example is { } example)
        {
            return example.DeepClone();
        }
#pragma warning restore CS0618

        if (target.Examples?.FirstOrDefault(e => e is not null) is { } first)
        {
            return first.DeepClone();
        }

        if (target.Default is { } defaultValue)
        {
            return defaultValue.DeepClone();
        }

        if (target.Enum?.FirstOrDefault(e => e is not null) is { } enumValue)
        {
            return enumValue.DeepClone();
        }

        path.Push(target);
        try
        {
            if (target.OneOf is { Count: > 0 } oneOf)
            {
                return SampleJson(oneOf[0], path, forRequest);
            }

            if (target.AnyOf is { Count: > 0 } anyOf)
            {
                return SampleJson(anyOf[0], path, forRequest);
            }

            var type = (target.Type ?? 0) & ~JsonSchemaType.Null;
            var properties = Properties(target).ToList();
            if (type == 0 && properties.Count == 0 && target.AllOf is { Count: > 0 } allOf)
            {
                return SampleJson(allOf[0], path, forRequest);
            }

            if (type.HasFlag(JsonSchemaType.Object) || (type == 0 && properties.Count > 0))
            {
                var result = new JsonObject();
                foreach (var (name, property) in properties)
                {
                    var resolved = Resolve(property);
                    if (resolved is null || (forRequest && resolved.ReadOnly) || result.ContainsKey(name))
                    {
                        continue;
                    }

                    result[name] = SampleJson(property, path, forRequest);
                }

                return result;
            }

            if (type.HasFlag(JsonSchemaType.Array))
            {
                return SampleJson(target.Items, path, forRequest) is { } item ? new JsonArray(item) : new JsonArray();
            }

            if (type.HasFlag(JsonSchemaType.Integer))
            {
                return JsonValue.Create(Minimum(target) ?? 1);
            }

            if (type.HasFlag(JsonSchemaType.Number))
            {
                return JsonValue.Create(Minimum(target) ?? 1.5);
            }

            if (type.HasFlag(JsonSchemaType.Boolean))
            {
                return JsonValue.Create(true);
            }

            if (type.HasFlag(JsonSchemaType.String) || type == 0)
            {
                return JsonValue.Create(StringSample(target.Format));
            }

            return null;
        }
        finally
        {
            path.Pop();
        }
    }

    private static int? Minimum(IOpenApiSchema schema) =>
        int.TryParse(schema.Minimum, NumberStyles.Integer, CultureInfo.InvariantCulture, out var min) && min > 0 ? min : null;

    private static string StringSample(string? format) => format?.ToLowerInvariant() switch
    {
        "date-time" => "2026-01-01T12:00:00Z",
        "date" => "2026-01-01",
        "time" => "12:00:00",
        "uuid" => "00000000-0000-0000-0000-000000000001",
        "email" => "someone@example.com",
        "uri" or "url" => "https://example.com",
        "hostname" => "example.com",
        "ipv4" => "192.0.2.1",
        "ipv6" => "2001:db8::1",
        "byte" => "ZXhhbXBsZQ==",
        "password" => "",
        _ => "string",
    };

    private static IOpenApiSchema? Resolve(IOpenApiSchema? schema) =>
        schema is OpenApiSchemaReference reference ? reference.Target : schema;
}
