using HttpFileUI.Core.Models;

namespace HttpFileUI.Core.Services;

/// <summary>
/// The last exchange of each named request, per .http file, for request variables. Kept in memory only: responses
/// (which can hold tokens) are never written to disk.
/// </summary>
public sealed class ExchangeStore
{
    private readonly Dictionary<(string File, string Name), Exchange> _byName = [];
    private readonly Lock _lock = new();

    public void Record(string file, string? name, Exchange exchange)
    {
        if (name is null)
        {
            return;
        }

        lock (_lock)
        {
            _byName[(Key(file), name)] = exchange;
        }
    }

    public Exchange? Find(string file, string name)
    {
        lock (_lock)
        {
            return _byName.GetValueOrDefault((Key(file), name));
        }
    }

    public void Clear()
    {
        lock (_lock)
        {
            _byName.Clear();
        }
    }

    private static string Key(string file) => OperatingSystem.IsWindows() ? file.ToUpperInvariant() : file;
}
