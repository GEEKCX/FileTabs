using System.IO;
using System.Runtime.ExceptionServices;
using System.Threading;
using FileTabs;

namespace FileTabs.Tests;

public sealed class ShellFileOperationsTests : IDisposable
{
    private readonly string _root =
        Path.Combine(Path.GetTempPath(), $"filetabs-shell-{Guid.NewGuid():N}");

    public ShellFileOperationsTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Best effort; a leftover temp directory is harmless.
        }
    }

    [Fact]
    public void RenameChangesCaseAndUndoRestoresIt()
    {
        var source = Path.Combine(_root, "abc.txt");
        File.WriteAllText(source, "x");

        RunSta(() => ShellFileOperations.Rename(source, "ABC.txt"));
        Assert.Contains("ABC.txt", Directory.GetFiles(_root).Select(Path.GetFileName));

        var renamed = Path.Combine(_root, "ABC.txt");
        RunSta(() => ShellFileOperations.Rename(renamed, "abc.txt"));
        Assert.Contains("abc.txt", Directory.GetFiles(_root).Select(Path.GetFileName));
    }

    [Fact]
    public void RenameBatchRenamesAllItemsAndReportsMissingOnes()
    {
        var first = Path.Combine(_root, "one.txt");
        var second = Path.Combine(_root, "two.txt");
        var folder = Path.Combine(_root, "dir");
        var missing = Path.Combine(_root, "missing.txt");
        File.WriteAllText(first, "1");
        File.WriteAllText(second, "2");
        Directory.CreateDirectory(folder);

        Exception?[] outcomes = [];
        RunSta(() => outcomes = ShellFileOperations.RenameBatch(
            [(first, "uno.txt"), (missing, "gone.txt"), (second, "TWO.txt"), (folder, "moved")]));

        Assert.Null(outcomes[0]);
        Assert.NotNull(outcomes[1]);
        Assert.Null(outcomes[2]);
        Assert.Null(outcomes[3]);
        Assert.Equal("1", File.ReadAllText(Path.Combine(_root, "uno.txt")));
        Assert.Contains("TWO.txt", Directory.GetFiles(_root).Select(Path.GetFileName));
        Assert.True(Directory.Exists(Path.Combine(_root, "moved")));
    }

    [Fact]
    public void DependentRenamesAreNotBatched()
    {
        Assert.True(ShellFileOperations.AreIndependentRenames([(@"C:\d\a", "x"), (@"C:\d\b", "y")]));
        Assert.False(ShellFileOperations.AreIndependentRenames([(@"C:\d\a", "x"), (@"C:\d\b", "a")]));
        Assert.False(ShellFileOperations.AreIndependentRenames([(@"C:\d\a", "x"), (@"C:\d\a\b", "y")]));
        Assert.False(ShellFileOperations.AreIndependentRenames([(@"C:\d\a", "x"), (@"C:\d\b", "X")]));
    }

    [Fact]
    public void MoveTransfersFileOutOfSourceFolder()
    {
        var sourceDir = Path.Combine(_root, "move-src");
        var targetDir = Path.Combine(_root, "move-dst");
        Directory.CreateDirectory(sourceDir);
        Directory.CreateDirectory(targetDir);
        var source = Path.Combine(sourceDir, "mv.txt");
        File.WriteAllText(source, "x");

        RunSta(() => ShellFileOperations.Move(new[] { source }, targetDir));

        // 剪切粘贴的核心语义：源文件消失，目标目录出现同名文件。
        Assert.False(File.Exists(source));
        Assert.Contains("mv.txt", Directory.GetFiles(targetDir).Select(Path.GetFileName));
    }

    [Fact]
    public void RenameDropsCachedListingAndFolderSize()
    {
        // 回归：改名以前只有主窗口的 RunShellOperation 会清缓存，扩展中心的
        // 批量重命名绕过去了，地址栏补全最长 5s 还给出旧文件名。
        var folder = Path.Combine(_root, "cache-drop");
        Directory.CreateDirectory(folder);
        var source = Path.Combine(folder, "before.txt");
        File.WriteAllText(source, "x");

        // 让两个缓存都装上该目录的条目。
        DirectoryListingCache.GetOrScan(folder, () => new DirectoryListingScan(
            new[] { new DirectoryListingEntry(source, "before.txt", IsFolder: false) },
            Complete: true));
        Assert.NotNull(DirectoryListingCache.TryGet(folder));

        RunSta(() => ShellFileOperations.Rename(source, "after.txt"));

        Assert.Null(DirectoryListingCache.TryGet(folder));
        Assert.Null(FolderSizeCache.TryGet(folder));
    }

    [Fact]
    public void IsCutDropEffectMatchesOnlyMove()
    {
        Assert.False(ShellFileOperations.IsCutDropEffect(0)); // DROPEFFECT_NONE
        Assert.False(ShellFileOperations.IsCutDropEffect(1)); // DROPEFFECT_COPY
        Assert.True(ShellFileOperations.IsCutDropEffect(2)); // DROPEFFECT_MOVE
        Assert.False(ShellFileOperations.IsCutDropEffect(4)); // DROPEFFECT_LINK
        Assert.False(ShellFileOperations.IsCutDropEffect(5)); // COPY|LINK，工具栏复制写入的值
    }

    [Fact]
    public void IsSamePathIgnoresCaseAndTrailingSeparator()
    {
        Assert.True(ShellFileOperations.IsSamePath(@"C:\Dir", @"c:\dir\"));
        Assert.True(ShellFileOperations.IsSamePath(null, null));
        Assert.False(ShellFileOperations.IsSamePath(@"C:\Dir", @"C:\Other"));
        Assert.False(ShellFileOperations.IsSamePath(@"C:\Dir", null));
    }

    /// <summary>IFileOperation needs an STA thread; xUnit workers are MTA.</summary>
    private static void RunSta(Action action)
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                action();
            }
            catch (Exception ex)
            {
                failure = ex;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        if (!thread.Join(TimeSpan.FromSeconds(15)))
        {
            throw new TimeoutException("Shell rename did not finish in 15 seconds.");
        }
        if (failure is not null) ExceptionDispatchInfo.Capture(failure).Throw();
    }
}
