using System.Text;
using HttpFileUI.Core.Services;

namespace HttpFileUI.Tests;

public sealed class HttpFileStoreTests : IDisposable
{
    private readonly TempDir _temp = new();

    public void Dispose() => _temp.Dispose();

    [Fact]
    public void Keeps_crlf_and_bom_when_saving()
    {
        var path = Path.Combine(_temp.Root, "books.http");
        File.WriteAllBytes(path, [0xEF, 0xBB, 0xBF, .. Encoding.UTF8.GetBytes("GET https://example.com\r\nAccept: */*\r\n")]);

        var file = HttpFileStore.Load(path);
        Assert.True(file.HasBom);
        Assert.Equal("\r\n", file.NewLine);
        Assert.Equal("GET https://example.com\nAccept: */*\n", file.Text);

        var saved = HttpFileStore.Save(file, "GET https://example.com/2\nAccept: */*\n");
        var bytes = File.ReadAllBytes(path);
        Assert.Equal([0xEF, 0xBB, 0xBF], bytes[..3]);
        Assert.Equal("GET https://example.com/2\r\nAccept: */*\r\n", Encoding.UTF8.GetString(bytes[3..]));
        Assert.False(HttpFileStore.ChangedOnDisk(saved));
        Assert.Single(Directory.GetFiles(_temp.Root));
    }

    [Fact]
    public void Notices_changes_made_by_other_programs()
    {
        var path = _temp.Write("a.http", "GET https://example.com\n");
        var file = HttpFileStore.Load(path);
        Assert.Equal("\n", file.NewLine);
        Assert.False(file.HasBom);
        Assert.False(HttpFileStore.ChangedOnDisk(file));

        File.WriteAllText(path, "GET https://example.com/changed\n");
        Assert.True(HttpFileStore.ChangedOnDisk(file));
        File.Delete(path);
        Assert.True(HttpFileStore.ChangedOnDisk(file));
    }

    [Fact]
    public void Scanner_skips_build_output_and_hidden_folders()
    {
        _temp.Write("repo/src/Api/Api.http");
        _temp.Write("repo/tests/smoke.rest");
        _temp.Write("repo/src/Api/bin/Debug/Api.http");
        _temp.Write("repo/.vs/old.http");
        _temp.Write("repo/node_modules/x/y.http");
        _temp.Write("repo/readme.md");

        var files = HttpFileScanner.Scan(Path.Combine(_temp.Root, "repo")).Select(f => Path.GetRelativePath(_temp.Root, f).Replace('\\', '/'));
        Assert.Equal(["repo/src/Api/Api.http", "repo/tests/smoke.rest"], files);
    }
}
