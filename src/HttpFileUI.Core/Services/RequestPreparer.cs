using System.Text;
using HttpFileUI.Core.Models;

namespace HttpFileUI.Core.Services;

/// <summary>Turns a request of a .http file into one ready to send: variables replaced, body read.</summary>
public static class RequestPreparer
{
    /// <summary>Bodies from files bigger than this aren't sent.</summary>
    public const long MaxBodyFileBytes = 100L * 1024 * 1024;

    /// <param name="httpFilePath">The .http file, for relative <c>&lt; file</c> bodies (null for an unsaved file).</param>
    public static PreparedRequest Prepare(HttpFileDocument document, HttpRequestBlock block, string? httpFilePath,
        VariableContext context)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(block);
        ArgumentNullException.ThrowIfNull(context);

        var fileVariables = document.VariablesFor(block);
        var resolver = new VariableResolver(new VariableContext
        {
            FileVariables = fileVariables,
            Environment = context.Environment,
            EnvironmentName = context.EnvironmentName,
            EnvironmentDirectory = context.EnvironmentDirectory,
            Secrets = context.Secrets,
            NamedExchange = context.NamedExchange,
            ProcessEnvironment = context.ProcessEnvironment,
            DotEnv = context.DotEnv,
            Clock = context.Clock,
        });

        var errors = new List<string>();
        var warnings = new List<string>(block.Warnings);

        var url = resolver.Resolve(block.Url).Trim();
        var headers = block.Headers.Select(h => new HeaderValue(resolver.Resolve(h.Name), resolver.Resolve(h.Value))).ToList();

        string? bodyText = null;
        byte[]? body = null;
        if (block.BodyFile is { } bodyFile)
        {
            var path = resolver.Resolve(bodyFile);
            var full = Path.IsPathRooted(path) || httpFilePath is null
                ? path
                : Path.GetFullPath(Path.Combine(Path.GetDirectoryName(Path.GetFullPath(httpFilePath))!, path));
            try
            {
                var info = new FileInfo(full);
                if (!info.Exists)
                {
                    errors.Add($"Body file not found: {full}");
                }
                else if (info.Length > MaxBodyFileBytes)
                {
                    errors.Add($"Body file is bigger than {MaxBodyFileBytes / 1024 / 1024} MB: {full}");
                }
                else if (block.BodyFileHasVariables)
                {
                    bodyText = resolver.Resolve(File.ReadAllText(full));
                    body = Encoding.UTF8.GetBytes(bodyText);
                }
                else
                {
                    body = File.ReadAllBytes(full);
                    bodyText = $"< {full} ({body.Length:N0} bytes)";
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                errors.Add($"Couldn't read the body file {full}: {ex.Message}");
            }
        }
        else if (block.Body is { } text)
        {
            bodyText = resolver.Resolve(text);
            body = Encoding.UTF8.GetBytes(bodyText);
        }

        errors.AddRange(resolver.Errors);
        if (!errors.Any(e => e.Contains("{{", StringComparison.Ordinal)))
        {
            CheckUrl(url, errors);
        }

        return new PreparedRequest
        {
            Method = block.Method,
            Url = url,
            Version = block.Version,
            Headers = headers,
            BodyText = bodyText,
            Body = body,
            NoRedirect = block.NoRedirect,
            SecretValues = new HashSet<string>(resolver.SecretValues, StringComparer.Ordinal),
            Errors = errors,
            Warnings = warnings,
            Variables = resolver.Used,
        };
    }

    private static void CheckUrl(string url, List<string> errors)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            errors.Add($"\"{url}\" isn't an http:// or https:// URL.");
        }
    }

    /// <summary>Replaces each secret value in <paramref name="text"/> with dots, for showing a request on screen.</summary>
    public static string Mask(string text, IReadOnlySet<string> secrets)
    {
        ArgumentNullException.ThrowIfNull(secrets);
        if (string.IsNullOrEmpty(text) || secrets.Count == 0)
        {
            return text;
        }

        foreach (var secret in secrets.Where(s => s.Length > 0).OrderByDescending(s => s.Length))
        {
            text = text.Replace(secret, "••••••", StringComparison.Ordinal);
        }

        return text;
    }
}
