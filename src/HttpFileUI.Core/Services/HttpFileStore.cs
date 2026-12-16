using System.Security.Cryptography;
using System.Text;

namespace HttpFileUI.Core.Services;

/// <summary>A .http file as read from disk: its text with \n line endings, and how to write it back the same way.</summary>
public sealed record LoadedHttpFile(string Path, string Text, bool HasBom, string NewLine, string Hash);

/// <summary>
/// Reads and writes .http files, keeping the file's line endings and BOM. Writes go to a temp file first, and a file
/// that changed on disk since it was read is not overwritten without asking.
/// </summary>
public static class HttpFileStore
{
    public static LoadedHttpFile Load(string path)
    {
        var bytes = File.ReadAllBytes(path);
        var hasBom = bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF;
        var raw = new UTF8Encoding(false).GetString(bytes, hasBom ? 3 : 0, bytes.Length - (hasBom ? 3 : 0));
        var crlf = raw.Split("\r\n").Length - 1;
        var lf = raw.Split('\n').Length - 1 - crlf;
        var newLine = crlf > lf || (crlf == 0 && lf == 0 && OperatingSystem.IsWindows()) ? "\r\n" : "\n";
        return new LoadedHttpFile(path, Normalize(raw), hasBom, newLine, Hash(bytes));
    }

    /// <summary>True when the file on disk is no longer what was loaded (or was deleted).</summary>
    public static bool ChangedOnDisk(LoadedHttpFile file)
    {
        ArgumentNullException.ThrowIfNull(file);
        try
        {
            return !File.Exists(file.Path) || Hash(File.ReadAllBytes(file.Path)) != file.Hash;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return true;
        }
    }

    /// <summary>Writes <paramref name="text"/> with the file's line endings and BOM, and returns the new state.</summary>
    public static LoadedHttpFile Save(LoadedHttpFile file, string text)
    {
        ArgumentNullException.ThrowIfNull(file);
        var content = Normalize(text).Replace("\n", file.NewLine, StringComparison.Ordinal);
        var bytes = new UTF8Encoding(file.HasBom).GetPreamble().Concat(new UTF8Encoding(false).GetBytes(content)).ToArray();
        var dir = Path.GetDirectoryName(Path.GetFullPath(file.Path))!;
        Directory.CreateDirectory(dir);
        var temp = Path.Combine(dir, $".{Path.GetFileName(file.Path)}.{Guid.NewGuid():N}.tmp");
        try
        {
            File.WriteAllBytes(temp, bytes);
            File.Move(temp, file.Path, overwrite: true);
        }
        finally
        {
            if (File.Exists(temp))
            {
                File.Delete(temp);
            }
        }

        return file with { Text = Normalize(text), Hash = Hash(bytes) };
    }

    /// <summary>A new, empty file's state (not written yet).</summary>
    public static LoadedHttpFile New(string path) =>
        new(path, string.Empty, false, OperatingSystem.IsWindows() ? "\r\n" : "\n", string.Empty);

    public static string Normalize(string text) =>
        (text ?? string.Empty).Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');

    private static string Hash(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes));
}
