using System.Text.Json;
using HttpFileUI.Core.Models;

namespace HttpFileUI.Core.Services;

/// <summary>Finds and reads the environment files of a .http file, the way Visual Studio and Rider do.</summary>
public static class EnvironmentLoader
{
    public const string SharedFileName = "http-client.env.json";
    public const string UserFileName = "http-client.env.json.user";
    public const string PrivateFileName = "http-client.private.env.json";

    private static readonly JsonDocumentOptions s_jsonOptions = new()
    {
        AllowTrailingCommas = true,
        CommentHandling = JsonCommentHandling.Skip,
    };

    /// <summary>
    /// Looks in the .http file's folder, then each parent folder, and uses the first folder that has any of the
    /// environment files.
    /// </summary>
    public static string? FindDirectory(string httpFilePath)
    {
        var dir = Path.GetDirectoryName(Path.GetFullPath(httpFilePath));
        while (!string.IsNullOrEmpty(dir))
        {
            if (File.Exists(Path.Combine(dir, SharedFileName)) || File.Exists(Path.Combine(dir, UserFileName))
                                                                || File.Exists(Path.Combine(dir, PrivateFileName)))
            {
                return dir;
            }

            dir = Path.GetDirectoryName(dir);
        }

        return null;
    }

    public static EnvironmentSet LoadFor(string httpFilePath) =>
        FindDirectory(httpFilePath) is { } dir ? Load(dir) : EnvironmentSet.Empty;

    public static EnvironmentSet Load(string directory)
    {
        var files = new List<string>();
        var names = new List<string>();
        var errors = new List<string>();
        var layers = new List<(string, IReadOnlyDictionary<string, IReadOnlyDictionary<string, EnvValue>>)>();
        foreach (var fileName in new[] { SharedFileName, PrivateFileName, UserFileName })
        {
            var path = Path.Combine(directory, fileName);
            if (!File.Exists(path))
            {
                continue;
            }

            files.Add(path);
            try
            {
                var environments = Parse(File.ReadAllText(path), fileName);
                layers.Add((path, environments));
                foreach (var name in environments.Keys.Where(n => n != "$shared" && !names.Contains(n)))
                {
                    names.Add(name);
                }
            }
            catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException or InvalidDataException)
            {
                errors.Add($"{fileName}: {ex.Message}");
            }
        }

        return new EnvironmentSet { Directory = directory, Files = files, Names = names, Errors = errors, Layers = layers };
    }

    internal static Dictionary<string, IReadOnlyDictionary<string, EnvValue>> Parse(string json, string source)
    {
        using var doc = JsonDocument.Parse(json, s_jsonOptions);
        if (doc.RootElement.ValueKind != JsonValueKind.Object)
        {
            throw new InvalidDataException("expected a JSON object with one entry per environment.");
        }

        var result = new Dictionary<string, IReadOnlyDictionary<string, EnvValue>>(StringComparer.Ordinal);
        foreach (var environment in doc.RootElement.EnumerateObject())
        {
            if (environment.Value.ValueKind != JsonValueKind.Object)
            {
                continue;
            }

            var values = new Dictionary<string, EnvValue>(StringComparer.Ordinal);
            var label = $"{source} ({environment.Name})";
            foreach (var variable in environment.Value.EnumerateObject())
            {
                values[variable.Name] = ToValue(variable.Value, label);
            }

            result[environment.Name] = values;
        }

        return result;
    }

    private static EnvValue ToValue(JsonElement element, string source)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.String:
                return EnvValue.Plain(element.GetString() ?? string.Empty, source);
            case JsonValueKind.Object when TryGetString(element, "provider") is { } provider:
                return new EnvValue(null, new SecretReference(provider, TryGetString(element, "secretName"),
                    TryGetString(element, "value"), TryGetString(element, "resourceId")), source);
            case JsonValueKind.Null:
                return EnvValue.Plain(string.Empty, source);
            default:
                // Numbers and booleans as written; objects and arrays as JSON (Rider allows them).
                return EnvValue.Plain(element.GetRawText(), source);
        }
    }

    private static string? TryGetString(JsonElement element, string property)
    {
        foreach (var p in element.EnumerateObject())
        {
            if (p.Name.Equals(property, StringComparison.OrdinalIgnoreCase) && p.Value.ValueKind == JsonValueKind.String)
            {
                return p.Value.GetString();
            }
        }

        return null;
    }
}
