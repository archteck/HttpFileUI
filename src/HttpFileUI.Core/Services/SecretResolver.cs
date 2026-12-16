using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using HttpFileUI.Core.Models;

namespace HttpFileUI.Core.Services;

/// <summary>Looks up secret values of environment files (<c>"provider": ...</c>).</summary>
public interface ISecretResolver
{
    /// <summary>The secret's value. Throws <see cref="SecretException"/> with a readable reason when it can't.</summary>
    string Resolve(SecretReference secret, string? environmentDirectory);
}

public sealed class SecretException : Exception
{
    public SecretException()
    {
    }

    public SecretException(string message)
        : base(message)
    {
    }

    public SecretException(string message, Exception inner)
        : base(message, inner)
    {
    }
}

/// <summary>
/// The providers that work without any account or extra package: <c>AspnetUserSecrets</c> (the project's
/// secrets.json, as <c>dotnet user-secrets</c> keeps it) and <c>Encrypted</c> (DPAPI, Windows only).
/// Azure Key Vault needs an Azure sign-in, so it is reported instead of used.
/// </summary>
public sealed partial class SecretResolver : ISecretResolver
{
    private readonly Func<string, string?> _userSecretsFolder;
    private readonly Dictionary<string, Dictionary<string, string>> _cache = new(StringComparer.Ordinal);

    /// <param name="userSecretsRoot">Folder that holds the UserSecretsId folders; defaults to the platform's.</param>
    public SecretResolver(string? userSecretsRoot = null)
    {
        var root = userSecretsRoot ?? DefaultUserSecretsRoot();
        _userSecretsFolder = id => root is null ? null : Path.Combine(root, id);
    }

    [GeneratedRegex(@"<UserSecretsId>\s*([^<]+?)\s*</UserSecretsId>", RegexOptions.IgnoreCase)]
    private static partial Regex UserSecretsIdRegex();

    public static string? DefaultUserSecretsRoot()
    {
        if (OperatingSystem.IsWindows())
        {
            var appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            return string.IsNullOrEmpty(appData) ? null : Path.Combine(appData, "Microsoft", "UserSecrets");
        }

        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        return string.IsNullOrEmpty(home) ? null : Path.Combine(home, ".microsoft", "usersecrets");
    }

    /// <summary>Forget the secrets read so far (after the user edits them).</summary>
    public void ClearCache() => _cache.Clear();

    public string Resolve(SecretReference secret, string? environmentDirectory)
    {
        ArgumentNullException.ThrowIfNull(secret);
        return secret.Provider.ToUpperInvariant() switch
        {
            "ASPNETUSERSECRETS" => ResolveUserSecret(secret, environmentDirectory),
            "ENCRYPTED" => ResolveEncrypted(secret),
            "AZUREKEYVAULT" => throw new SecretException(
                $"\"{secret.SecretName}\" is in Azure Key Vault, which needs an Azure sign-in. HttpFileUI doesn't sign in to Azure: put the value in {EnvironmentLoader.UserFileName} instead."),
            _ => throw new SecretException($"Unknown secret provider \"{secret.Provider}\"."),
        };
    }

    private string ResolveUserSecret(SecretReference secret, string? environmentDirectory)
    {
        if (string.IsNullOrWhiteSpace(secret.SecretName))
        {
            throw new SecretException("An AspnetUserSecrets value needs a \"secretName\".");
        }

        if (environmentDirectory is null || FindUserSecretsId(environmentDirectory) is not { } id)
        {
            throw new SecretException(
                $"No UserSecretsId found for \"{secret.SecretName}\": the environment file must be in (or under) the folder of a project that has user secrets.");
        }

        if (!_cache.TryGetValue(id, out var values))
        {
            values = LoadSecrets(id);
            _cache[id] = values;
        }

        return values.TryGetValue(secret.SecretName, out var value)
            ? value
            : throw new SecretException($"\"{secret.SecretName}\" isn't in the project's user secrets ({id}).");
    }

    private Dictionary<string, string> LoadSecrets(string id)
    {
        var folder = _userSecretsFolder(id) ?? throw new SecretException("Couldn't find the user secrets folder.");
        var path = Path.Combine(folder, "secrets.json");
        if (!File.Exists(path))
        {
            throw new SecretException($"The project's user secrets file doesn't exist yet ({id}).");
        }

        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(path),
                new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
            var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            Flatten(doc.RootElement, null, values);
            return values;
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            throw new SecretException($"Couldn't read the user secrets ({id}): {ex.Message}", ex);
        }
    }

    /// <summary>secrets.json keys as configuration sees them: nested objects become <c>Section:Key</c>.</summary>
    internal static void Flatten(JsonElement element, string? prefix, Dictionary<string, string> values)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                foreach (var p in element.EnumerateObject())
                {
                    Flatten(p.Value, prefix is null ? p.Name : $"{prefix}:{p.Name}", values);
                }

                break;
            case JsonValueKind.Array:
                var i = 0;
                foreach (var item in element.EnumerateArray())
                {
                    Flatten(item, $"{prefix}:{i++}", values);
                }

                break;
            case JsonValueKind.String:
                values[prefix ?? string.Empty] = element.GetString() ?? string.Empty;
                break;
            case JsonValueKind.Null:
                values[prefix ?? string.Empty] = string.Empty;
                break;
            default:
                values[prefix ?? string.Empty] = element.GetRawText();
                break;
        }
    }

    /// <summary>The UserSecretsId of the project in <paramref name="directory"/> (or the nearest folder above it).</summary>
    internal static string? FindUserSecretsId(string directory)
    {
        var dir = directory;
        for (var depth = 0; depth < 6 && !string.IsNullOrEmpty(dir); depth++)
        {
            foreach (var file in SafeProjectFiles(dir).Append(Path.Combine(dir, "Directory.Build.props")))
            {
                if (File.Exists(file) && ReadUserSecretsId(file) is { } id)
                {
                    return id;
                }
            }

            dir = Path.GetDirectoryName(dir);
        }

        return null;
    }

    private static List<string> SafeProjectFiles(string dir)
    {
        try
        {
            return Directory.GetFiles(dir, "*.*proj").Order(StringComparer.OrdinalIgnoreCase).ToList();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    private static string? ReadUserSecretsId(string file)
    {
        try
        {
            var text = File.ReadAllText(file);
            if (!text.Contains("UserSecretsId", StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }

            var element = XDocument.Parse(text).Descendants().FirstOrDefault(e => e.Name.LocalName == "UserSecretsId");
            var id = element?.Value.Trim();
            return string.IsNullOrEmpty(id) || id.Contains("$(", StringComparison.Ordinal) ? null : id;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Xml.XmlException)
        {
            var match = UserSecretsIdRegex().Match(SafeRead(file));
            return match.Success ? match.Groups[1].Value : null;
        }
    }

    private static string SafeRead(string file)
    {
        try
        {
            return File.ReadAllText(file);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return string.Empty;
        }
    }

    private static string ResolveEncrypted(SecretReference secret)
    {
        if (string.IsNullOrWhiteSpace(secret.Value))
        {
            throw new SecretException("An Encrypted value needs a \"value\".");
        }

        if (!OperatingSystem.IsWindows())
        {
            throw new SecretException("Encrypted values use Windows DPAPI: they can only be read on Windows, by the user that encrypted them.");
        }

        try
        {
            var bytes = WindowsDataProtection.Unprotect(Convert.FromBase64String(secret.Value));
            var text = Encoding.Unicode.GetString(bytes);
            Array.Clear(bytes);
            return text;
        }
        catch (FormatException)
        {
            throw new SecretException("The Encrypted value isn't base64.");
        }
        catch (InvalidOperationException ex)
        {
            throw new SecretException($"Couldn't decrypt the value ({ex.Message}). It can only be read by the Windows user that encrypted it.", ex);
        }
    }
}
