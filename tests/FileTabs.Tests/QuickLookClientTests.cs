using System.IO;
using System.IO.Pipes;
using FileTabs;

namespace FileTabs.Tests;

public sealed class QuickLookClientTests : IDisposable
{
    private readonly string _pipeName = "FileTabs.Tests.QuickLook." + Guid.NewGuid().ToString("N");
    private readonly string _file = Path.Combine(Path.GetTempPath(), $"预览-{Guid.NewGuid():N}.txt");

    public QuickLookClientTests() => File.WriteAllText(_file, "hello");

    public void Dispose()
    {
        File.SetAttributes(_file, FileAttributes.Normal);
        File.Delete(_file);
    }

    [Fact]
    public void MissingQuickLookFallsBackImmediately()
    {
        Assert.False(QuickLookClient.IsAvailable(_pipeName));
        Assert.Equal(QuickLookHandoff.Unavailable,
            QuickLookClient.TryHandOff(_pipeName, QuickLookClient.Toggle, _file));
        Assert.False(QuickLookClient.TrySend(_pipeName, QuickLookClient.Close, null));
    }

    [Fact]
    public async Task RunningQuickLookReceivesToggleAfterProbe()
    {
        // 与 QuickLook 服务端相同：单实例、只读管道、按行读取。
        using var server = new NamedPipeServerStream(_pipeName, PipeDirection.In);
        var received = Task.Run(() =>
        {
            using var reader = new StreamReader(server);
            server.WaitForConnection();
            return reader.ReadLine();
        });

        Assert.True(QuickLookClient.IsAvailable(_pipeName));
        Assert.Equal(QuickLookHandoff.Sent,
            QuickLookClient.TryHandOff(_pipeName, QuickLookClient.Toggle, _file));
        Assert.Equal($"QuickLook.App.PipeMessages.Toggle|{_file}|",
            await received.WaitAsync(TimeSpan.FromSeconds(5)));
    }

    [Fact]
    public void CloudPlaceholderAndMissingPathStayBuiltIn()
    {
        using var server = new NamedPipeServerStream(_pipeName, PipeDirection.In);
        Assert.Equal(QuickLookHandoff.UseBuiltIn,
            QuickLookClient.TryHandOff(_pipeName, QuickLookClient.Toggle, _file + ".missing"));

        File.SetAttributes(_file, FileAttributes.Offline);
        Assert.Equal(QuickLookHandoff.UseBuiltIn,
            QuickLookClient.TryHandOff(_pipeName, QuickLookClient.Toggle, _file));
    }

    [Fact]
    public void UnresponsiveQuickLookFallsBack()
    {
        // 服务端从不接受连接，模拟 QuickLook 卡住。
        using var server = new NamedPipeServerStream(_pipeName, PipeDirection.In);
        using var blocker = new NamedPipeClientStream(".", _pipeName, PipeDirection.Out);
        blocker.Connect(2000);
        Assert.Equal(QuickLookHandoff.Unavailable,
            QuickLookClient.TryHandOff(_pipeName, QuickLookClient.Toggle, _file));
    }

    [Theory]
    [InlineData(@"C:\a|b")]
    [InlineData("C:\\a\nb")]
    public void ProtocolBreakingPathsAreRejected(string path)
    {
        using var server = new NamedPipeServerStream(_pipeName, PipeDirection.In);
        Assert.False(QuickLookClient.TrySend(_pipeName, QuickLookClient.Toggle, path));
    }

    [Fact]
    public void SpaceRightAfterTypingStaysWithFileList()
    {
        Assert.False(QuickLookClient.IsPreviewSpace(5_500, 5_000));
        Assert.True(QuickLookClient.IsPreviewSpace(6_000, 5_000));
        Assert.True(QuickLookClient.IsTypingKey('A'));
        Assert.True(QuickLookClient.IsTypingKey('1'));
        Assert.False(QuickLookClient.IsTypingKey(0x28)); // 方向键
        Assert.False(QuickLookClient.IsTypingKey(QuickLookClient.VkSpace));
    }
}
