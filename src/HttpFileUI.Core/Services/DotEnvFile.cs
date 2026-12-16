namespace HttpFileUI.Core.Services;

/// <summary>A <c>.env</c> file (<c>NAME=value</c> lines), for <c>{{$dotenv NAME}}</c>.</summary>
public static class DotEnvFile
{
    /// <summary>The nearest .env at or above the .http file's folder, stopping at <paramref name="stopAt"/> if given.</summary>
    public static string? Find(string httpFilePath, string? stopAt = null)
    {
        var dir = Path.GetDirectoryName(Path.GetFullPath(httpFilePath));
        var stop = stopAt is null ? null : Path.GetFullPath(stopAt).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        while (!string.IsNullOrEmpty(dir))
        {
            var path = Path.Combine(dir, ".env");
            if (File.Exists(path))
            {
                return path;
            }

            if (stop is not null && string.Equals(dir.TrimEnd(Path.DirectorySeparatorChar), stop, StringComparison.Ordinal))
            {
                break;
            }

            dir = Path.GetDirectoryName(dir);
        }

        return null;
    }

    public static Dictionary<string, string> Parse(string text)
    {
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var raw in HttpFileParser.SplitLines(text))
        {
            var line = raw.Trim();
            if (line.Length == 0 || line.StartsWith('#'))
            {
                continue;
            }

            if (line.StartsWith("export ", StringComparison.Ordinal))
            {
                line = line[7..].TrimStart();
            }

            var eq = line.IndexOf('=', StringComparison.Ordinal);
            if (eq <= 0)
            {
                continue;
            }

            var value = line[(eq + 1)..].Trim();
            if (value.Length >= 2 && (value[0] == '"' || value[0] == '\'') && value[^1] == value[0])
            {
                value = value[1..^1];
            }

            values[line[..eq].Trim()] = value;
        }

        return values;
    }

    public static Dictionary<string, string> Load(string? path)
    {
        try
        {
            return path is not null && File.Exists(path) ? Parse(File.ReadAllText(path)) : new Dictionary<string, string>(StringComparer.Ordinal);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new Dictionary<string, string>(StringComparer.Ordinal);
        }
    }
}
