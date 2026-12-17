using HttpFileUI.Core.Models;

namespace HttpFileUI.ViewModels;

/// <summary>A .http file in the list.</summary>
public sealed class FileItemViewModel(string path, string? root)
{
    public string Path { get; } = path;

    public string Title => System.IO.Path.GetFileName(Path);

    public string Subtitle
    {
        get
        {
            var dir = System.IO.Path.GetDirectoryName(Path) ?? string.Empty;
            if (root is null)
            {
                return dir;
            }

            var relative = System.IO.Path.GetRelativePath(root, dir);
            return relative == "." ? "(top folder)" : relative;
        }
    }
}

/// <summary>A request of the open file.</summary>
public sealed class RequestItemViewModel(HttpRequestBlock block)
{
    public HttpRequestBlock Block { get; } = block;

    public string Method => Block.Method;

    public string Title => Block.Name ?? Block.Title ?? Block.Comment ?? Block.Url;

    /// <summary>The URL as written, unless it is already the title.</summary>
    public string Subtitle => Title == Block.Url ? $"line {Block.RequestLine + 1}" : Block.Url;

    public bool HasWarnings => Block.Warnings.Count > 0;

    // The colour of the method badge.
    public bool IsCreate => Block.Method == "POST";

    public bool IsChange => Block.Method is "PUT" or "PATCH";

    public bool IsDelete => Block.Method == "DELETE";

    public bool IsRead => !IsCreate && !IsChange && !IsDelete;

    public string Tip => string.Join(Environment.NewLine,
        new[] { $"{Block.Method} {Block.Url}", Block.Name is null ? null : $"@name {Block.Name}" }
            .Concat(Block.Warnings).OfType<string>());
}

/// <summary>A row of the headers or variables table.</summary>
public sealed record NameValueRow(string Name, string Value, string? Source = null)
{
    public bool HasSource => Source is not null;
}
