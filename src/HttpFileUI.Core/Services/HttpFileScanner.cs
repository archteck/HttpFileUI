namespace HttpFileUI.Core.Services;

/// <summary>Finds .http and .rest files under a folder, skipping build output, dependencies and hidden folders.</summary>
public static class HttpFileScanner
{
    private static readonly HashSet<string> s_skip = new(StringComparer.OrdinalIgnoreCase)
    {
        "bin", "obj", "node_modules", "packages", "artifacts", "TestResults",
    };

    public static bool IsHttpFile(string path) =>
        path.EndsWith(".http", StringComparison.OrdinalIgnoreCase) || path.EndsWith(".rest", StringComparison.OrdinalIgnoreCase);

    public static IReadOnlyList<string> Scan(string root, int maxFiles = 2000)
    {
        var result = new List<string>();
        if (!Directory.Exists(root))
        {
            return result;
        }

        var pending = new Stack<string>();
        pending.Push(root);
        while (pending.Count > 0 && result.Count < maxFiles)
        {
            var dir = pending.Pop();
            try
            {
                result.AddRange(Directory.EnumerateFiles(dir).Where(IsHttpFile));
                foreach (var sub in Directory.EnumerateDirectories(dir))
                {
                    var name = Path.GetFileName(sub);
                    if (!name.StartsWith('.') && !s_skip.Contains(name)
                                              && !new DirectoryInfo(sub).Attributes.HasFlag(FileAttributes.ReparsePoint))
                    {
                        pending.Push(sub);
                    }
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Unreadable folder: skip it.
            }
        }

        return [.. result.Order(StringComparer.OrdinalIgnoreCase)];
    }
}
