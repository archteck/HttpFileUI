using System.Text.Json;
using System.Text.Json.Serialization;

namespace HttpFileUI.Services;

/// <summary>What the app remembers between runs. Never any variable or secret values.</summary>
public sealed class AppSettings
{
    /// <summary>Folder searched for .http files (a repository or a folder of repositories).</summary>
    public string? RootFolder { get; set; }

    /// <summary>The .http file open last time.</summary>
    public string? LastFile { get; set; }

    /// <summary>Name of the environment picked last time.</summary>
    public string? Environment { get; set; }

    public int TimeoutSeconds { get; set; } = 100;

    public bool FollowRedirects { get; set; } = true;

    /// <summary>Accept untrusted certificates from localhost only (the ASP.NET development certificate).</summary>
    public bool TrustLocalhostCertificates { get; set; }

    public bool WrapResponse { get; set; }
}

[JsonSerializable(typeof(AppSettings))]
[JsonSourceGenerationOptions(WriteIndented = true)]
internal sealed partial class SettingsJsonContext : JsonSerializerContext;

/// <summary>Small JSON settings file in the user's app data folder.</summary>
public sealed class SettingsStore(string? filePath = null)
{
    private readonly string _filePath = filePath ?? Path.Combine(
        System.Environment.GetFolderPath(System.Environment.SpecialFolder.ApplicationData), "HttpFileUI", "settings.json");

    public AppSettings Load()
    {
        try
        {
            return File.Exists(_filePath)
                ? JsonSerializer.Deserialize(File.ReadAllText(_filePath), SettingsJsonContext.Default.AppSettings) ?? new AppSettings()
                : new AppSettings();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return new AppSettings();
        }
    }

    public void Save(AppSettings settings)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_filePath)!);
            File.WriteAllText(_filePath, JsonSerializer.Serialize(settings, SettingsJsonContext.Default.AppSettings));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Settings are a convenience: never fail the app over them.
        }
    }
}
