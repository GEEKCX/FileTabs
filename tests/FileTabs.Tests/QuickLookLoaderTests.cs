using System.IO;
using System.Linq;
using System.Text;
using FileTabs;

namespace FileTabs.Tests;

public sealed class QuickLookLoaderTests
{
    // 1x1 PNG（有效头 + IDAT + IEND），足够让 WPF 真正解码并冻结。
    private static readonly byte[] OnePixelPng = Convert.FromBase64String(
        "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8BQDwAEhQGAhKmMIQAAAABJRU5ErkJggg==");

    [Fact]
    public async Task ImageIsDecodedAndFrozen()
    {
        var directory = Directory.CreateTempSubdirectory("filetabs-quicklook-");
        try
        {
            var path = Path.Combine(directory.FullName, "pixel.png");
            await File.WriteAllBytesAsync(path, OnePixelPng);

            var content = await QuickLookLoader.LoadAsync(path, CancellationToken.None);

            Assert.Equal(QuickLookContentKind.Image, content.Kind);
            Assert.Equal("pixel.png", content.FileName);
            Assert.NotNull(content.Image);
            Assert.True(content.Image!.IsFrozen);
            Assert.Contains("B", content.InfoText);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task TextUsesUtf16Bom()
    {
        var directory = Directory.CreateTempSubdirectory("filetabs-quicklook-");
        try
        {
            var path = Path.Combine(directory.FullName, "notes.txt");
            var body = Encoding.Unicode.GetBytes("你好\nFileTabs");
            var bytes = new byte[] { 0xFF, 0xFE }.Concat(body).ToArray();
            await File.WriteAllBytesAsync(path, bytes);

            var content = await QuickLookLoader.LoadAsync(path, CancellationToken.None);

            Assert.Equal(QuickLookContentKind.Text, content.Kind);
            Assert.Equal("你好\nFileTabs", content.Text);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task AlreadyCancelledTokenReturnsCancelledTask()
    {
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => QuickLookLoader.LoadAsync("anything.png", cancellation.Token));
    }

    [Fact]
    public async Task DirectoryFallsBackInsteadOfThrowing()
    {
        var directory = Directory.CreateTempSubdirectory("filetabs-quicklook-");
        try
        {
            var content = await QuickLookLoader.LoadAsync(
                directory.FullName, CancellationToken.None);

            Assert.Equal(QuickLookContentKind.Fallback, content.Kind);
            Assert.Contains("文件夹", content.Message);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task UnsupportedFileFallsBackInsteadOfThrowing()
    {
        var directory = Directory.CreateTempSubdirectory("filetabs-quicklook-");
        try
        {
            var path = Path.Combine(directory.FullName, "archive.zip");
            await File.WriteAllBytesAsync(path, [0x50, 0x4B, 0x03, 0x04]);

            var content = await QuickLookLoader.LoadAsync(path, CancellationToken.None);

            Assert.Equal(QuickLookContentKind.Fallback, content.Kind);
            Assert.Contains("暂不支持", content.Message);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task MissingFileFallsBackInsteadOfThrowing()
    {
        var directory = Directory.CreateTempSubdirectory("filetabs-quicklook-");
        try
        {
            var path = Path.Combine(directory.FullName, "missing.txt");

            var content = await QuickLookLoader.LoadAsync(path, CancellationToken.None);

            Assert.Equal(QuickLookContentKind.Fallback, content.Kind);
            Assert.Contains("不存在", content.Message);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }
}
