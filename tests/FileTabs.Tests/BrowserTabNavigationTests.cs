using System.IO;
using Microsoft.WindowsAPICodePack.Shell;

namespace FileTabs.Tests;

public sealed class BrowserTabNavigationTests
{
    [Fact]
    public async Task NavigateToAsync_SupersedesSlowEarlierNavigation()
    {
        var tab = new BrowserTab(@"C:\Initial", "Initial")
        {
            IsReadyForDirectNavigationOverride = true,
        };

        var navigated = new List<string>();
        var slowTcs = new TaskCompletionSource<ShellObject?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var fastTcs = new TaskCompletionSource<ShellObject?>(TaskCreationOptions.RunContinuationsAsynchronously);

        tab.ParseLocationOverride = path => path.Contains("Slow", StringComparison.Ordinal)
            ? slowTcs.Task
            : fastTcs.Task;
        tab.NavigateOverride = loc => navigated.Add(loc.ParsingName);

        var slowNav = tab.NavigateToAsync(@"C:\Slow");
        var fastNav = tab.NavigateToAsync(@"C:\Windows");

        // 后发的导航先解析完成
        using var fastShell = ShellObject.FromParsingName(@"C:\Windows");
        fastTcs.SetResult(fastShell);
        await fastNav;

        // 先发的慢解析后来才返回，应被 generation 丢弃
        var slowShell = ShellObject.FromParsingName(@"C:\");
        slowTcs.SetResult(slowShell);
        await slowNav;

        Assert.Single(navigated);
        Assert.Equal(@"C:\Windows", navigated[0], ignoreCase: true);
        Assert.Equal(@"C:\Windows", tab.CurrentPath);
        Assert.Equal("Windows", tab.Title);
    }

    [Fact]
    public void UnavailableMark_KeepsSessionPathAndIgnoresStaleGeneration()
    {
        var tab = new BrowserTab(@"D:\SavedShare", "Saved");
        var current = tab.NavigationGeneration;

        Assert.False(tab.TryMarkUnavailableForGeneration(current - 1));
        Assert.Equal(@"D:\SavedShare", tab.SessionPath);
        Assert.False(tab.IsShowingUnavailableFallback);

        Assert.True(tab.TryMarkUnavailableForGeneration(current));
        Assert.Equal(@"D:\SavedShare", tab.SessionPath);
        Assert.True(tab.IsShowingUnavailableFallback);

        tab.BumpNavigationGenerationForTests();
        Assert.False(tab.TryMarkUnavailableForGeneration(current));
        Assert.Equal(@"D:\SavedShare", tab.SessionPath);
    }

    [Fact]
    public async Task NavigateToAsync_SupersededFailureDoesNotOverwriteNewerNavigation()
    {
        var tab = new BrowserTab(@"C:\Initial", "Initial")
        {
            IsReadyForDirectNavigationOverride = true,
        };

        var navigated = new List<string>();
        var slowFailTcs = new TaskCompletionSource<ShellObject?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var fastTcs = new TaskCompletionSource<ShellObject?>(TaskCreationOptions.RunContinuationsAsynchronously);

        tab.ParseLocationOverride = path => path.Contains("OfflineUnc", StringComparison.Ordinal)
            ? slowFailTcs.Task
            : fastTcs.Task;
        tab.NavigateOverride = loc => navigated.Add(loc.ParsingName);

        var slowNav = tab.NavigateToAsync(@"\\OfflineUnc\Share");
        var fastNav = tab.NavigateToAsync(@"C:\Windows");

        using var fastShell = ShellObject.FromParsingName(@"C:\Windows");
        fastTcs.SetResult(fastShell);
        await fastNav;

        // 旧的离线 UNC 最终超时报错：应静默丢弃，既不抛出也不污染新路径
        slowFailTcs.SetException(new IOException("network timeout"));
        await slowNav;

        Assert.Single(navigated);
        Assert.Equal(@"C:\Windows", tab.CurrentPath);
        Assert.Equal("Windows", tab.Title);
    }

    [Fact]
    public async Task NavigateToAsync_RapidSequenceDiscardsAllStaleGenerations()
    {
        var tab = new BrowserTab(@"C:\Initial", "Initial")
        {
            IsReadyForDirectNavigationOverride = true,
        };
        var navigated = new List<string>();
        var slow1 = new TaskCompletionSource<ShellObject?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var slow2 = new TaskCompletionSource<ShellObject?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var latest = new TaskCompletionSource<ShellObject?>(TaskCreationOptions.RunContinuationsAsynchronously);
        tab.ParseLocationOverride = path => path.Contains("Slow1", StringComparison.Ordinal)
            ? slow1.Task
            : path.Contains("Slow2", StringComparison.Ordinal)
                ? slow2.Task
                : latest.Task;
        tab.NavigateOverride = loc => navigated.Add(loc.ParsingName);

        var first = tab.NavigateToAsync(@"C:\Slow1");
        var second = tab.NavigateToAsync(@"C:\Slow2");
        var third = tab.NavigateToAsync(@"C:\Windows");

        using var latestShell = ShellObject.FromParsingName(@"C:\Windows");
        latest.SetResult(latestShell);
        await third;

        // 后完成的两条旧导航都必须被 generation 丢弃，不能覆盖最新路径。
        using var stale2 = ShellObject.FromParsingName(@"C:\");
        slow2.SetResult(stale2);
        await second;
        using var stale1 = ShellObject.FromParsingName(@"C:\");
        slow1.SetResult(stale1);
        await first;

        Assert.Single(navigated);
        Assert.Equal(@"C:\Windows", navigated[0], ignoreCase: true);
        Assert.Equal(@"C:\Windows", tab.CurrentPath);
        Assert.Equal("Windows", tab.Title);
    }

    [Fact]
    public async Task NavigateToAsync_CurrentFailureRestoresCommittedMetadataAndThrows()
    {
        var tab = new BrowserTab(@"C:\Initial", "Initial")
        {
            IsReadyForDirectNavigationOverride = true,
            ParseLocationOverride = _ => Task.FromException<ShellObject?>(new IOException("not found")),
            NavigateOverride = _ => { },
        };

        await Assert.ThrowsAsync<IOException>(() => tab.NavigateToAsync(@"C:\DoesNotExist"));

        Assert.Equal(@"C:\Initial", tab.CurrentPath);
        Assert.Equal("Initial", tab.Title);
    }

    [Fact]
    public async Task FolderSizeCache_GetOrComputeAsync_ComputesAccurateSizeAndRespectsCancellation()
    {
        var root = Path.Combine(Path.GetTempPath(), "filetabs_size_" + Guid.NewGuid().ToString("N"));
        var sub = Path.Combine(root, "sub");
        Directory.CreateDirectory(sub);
        try
        {
            await File.WriteAllBytesAsync(Path.Combine(root, "a.bin"), new byte[1234]);
            await File.WriteAllBytesAsync(Path.Combine(sub, "b.bin"), new byte[5678]);
            FolderSizeCache.Invalidate(root);

            var size = await FolderSizeCache.GetOrComputeAsync(root, CancellationToken.None);
            Assert.Equal(1234 + 5678, size);
            Assert.Equal(1234 + 5678, FolderSizeCache.TryGet(root));

            // 已取消的令牌不会把半成品写入缓存
            var root2 = Path.Combine(Path.GetTempPath(), "filetabs_size_cancel_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root2);
            try
            {
                using var cts = new CancellationTokenSource();
                cts.Cancel();
                await Assert.ThrowsAnyAsync<OperationCanceledException>(
                    () => FolderSizeCache.GetOrComputeAsync(root2, cts.Token));
                Assert.Null(FolderSizeCache.TryGet(root2));

                // 已取消的等待者不能污染共享计算：随后正常请求仍能算出结果。
                await File.WriteAllBytesAsync(Path.Combine(root2, "c.bin"), new byte[42]);
                var size2 = await FolderSizeCache.GetOrComputeAsync(root2, CancellationToken.None);
                Assert.Equal(42, size2);
                Assert.Equal(42, FolderSizeCache.TryGet(root2));
            }
            finally
            {
                FolderSizeCache.Invalidate(root2);
                Directory.Delete(root2, recursive: true);
            }
        }
        finally
        {
            FolderSizeCache.Invalidate(root);
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task FolderSizeCache_SumsWideTreesAndSurvivesOneCancelledWaiter()
    {
        var root = Path.Combine(Path.GetTempPath(), "filetabs_wide_" + Guid.NewGuid().ToString("N"));
        try
        {
            for (var index = 0; index < 60; index++)
            {
                var dir = Directory.CreateDirectory(Path.Combine(root, $"d{index}", "inner")).FullName;
                File.WriteAllBytes(Path.Combine(dir, "f.bin"), new byte[10]);
            }
            Assert.Equal(600, FolderSizeCache.ComputeSize(root));

            using var cts = new CancellationTokenSource();
            var first = FolderSizeCache.GetOrComputeAsync(root, cts.Token);
            var second = FolderSizeCache.GetOrComputeAsync(root, CancellationToken.None);
            cts.Cancel();
            try { await first; } catch (OperationCanceledException) { }
            Assert.Equal(600, await second);

            FolderSizeCache.Invalidate(root);
            using var only = new CancellationTokenSource();
            var abandoned = FolderSizeCache.GetOrComputeAsync(root, only.Token);
            only.Cancel();
            try { await abandoned; } catch (OperationCanceledException) { }
            Assert.Equal(600, await FolderSizeCache.GetOrComputeAsync(root, CancellationToken.None));
        }
        finally
        {
            FolderSizeCache.Invalidate(root);
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void NormalizeNavigationPath_ConvertsForwardSlashesToShellForm()
    {
        // SHParseDisplayName 不接受正斜杠；API / settings 里的 C:/... 如果
        // 不归一，导航会静默回落到“此电脑”。
        Assert.Equal(@"C:\Users\11713\AppData",
            BrowserTab.NormalizeNavigationPath("C:/Users/11713/AppData"));
        Assert.Equal(@"\\server\share\folder",
            BrowserTab.NormalizeNavigationPath("//server/share/folder"));

        // 已经是反斜杠的路径保持不变。
        Assert.Equal(@"C:\Windows\System32",
            BrowserTab.NormalizeNavigationPath(@"C:\Windows\System32"));
    }

    [Fact]
    public void NormalizeNavigationPath_LeavesShellNamespacesAndRelativeInputAlone()
    {
        const string thisPc = "::{20D04FE0-3AEA-1069-A2D8-08002B30309D}";
        Assert.Equal(thisPc, BrowserTab.NormalizeNavigationPath(thisPc));
        Assert.Equal("relative-folder", BrowserTab.NormalizeNavigationPath("relative-folder"));
        Assert.Equal(string.Empty, BrowserTab.NormalizeNavigationPath(string.Empty));
    }
}
