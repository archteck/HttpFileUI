namespace HttpFileUI.Core.Models;

/// <summary>A value from an environment file: plain text, or a secret that a provider looks up when it is used.</summary>
public sealed record EnvValue(string? Text, SecretReference? Secret, string Source)
{
    public static EnvValue Plain(string text, string source) => new(text, null, source);

    public bool IsSecret => Secret is not null;
}

/// <summary>
/// A <c>{"provider": ..., ...}</c> value, as Visual Studio writes them: <c>AspnetUserSecrets</c> (secretName),
/// <c>Encrypted</c> (value, DPAPI on Windows) or <c>AzureKeyVault</c> (secretName, resourceId).
/// </summary>
public sealed record SecretReference(string Provider, string? SecretName, string? Value, string? ResourceId);

/// <summary>
/// The environment files that apply to a .http file: <c>http-client.env.json</c> plus the per-user
/// <c>http-client.env.json.user</c> (Visual Studio) and <c>http-client.private.env.json</c> (Rider), all in one folder.
/// </summary>
public sealed class EnvironmentSet
{
    public static EnvironmentSet Empty { get; } = new();

    /// <summary>Folder of the files, or null when none was found.</summary>
    public string? Directory { get; init; }

    /// <summary>The files that were read, most general first.</summary>
    public IReadOnlyList<string> Files { get; init; } = [];

    /// <summary>Environment names in file order, without <c>$shared</c>.</summary>
    public IReadOnlyList<string> Names { get; init; } = [];

    /// <summary>Problems reading the files (bad JSON, ...).</summary>
    public IReadOnlyList<string> Errors { get; init; } = [];

    /// <summary>Layers in precedence order (later wins): file → environment name → variables.</summary>
    internal IReadOnlyList<(string File, IReadOnlyDictionary<string, IReadOnlyDictionary<string, EnvValue>> Environments)> Layers { get; init; } = [];

    /// <summary>
    /// The variables of one environment: <c>$shared</c> first, then the environment itself, each from the shared file
    /// then the per-user files, so a per-user value beats a shared one and a named environment beats <c>$shared</c>.
    /// </summary>
    public IReadOnlyDictionary<string, EnvValue> Resolve(string? environment)
    {
        var result = new Dictionary<string, EnvValue>(StringComparer.Ordinal);
        foreach (var scope in environment is null ? ["$shared"] : new[] { "$shared", environment })
        {
            foreach (var (_, environments) in Layers)
            {
                if (environments.TryGetValue(scope, out var values))
                {
                    foreach (var (key, value) in values)
                    {
                        result[key] = value;
                    }
                }
            }
        }

        return result;
    }
}
