using System.Diagnostics;
using System.IO;

namespace FileTabs.Tests;

public sealed class FastTransferTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"filetabs-ft-{Guid.NewGuid():N}");
    private readonly string _src;
    private readonly string _dst;

    public FastTransferTests()
    {
        _src = Directory.CreateDirectory(Path.Combine(_root, "src")).FullName;
        _dst = Directory.CreateDirectory(Path.Combine(_root, "dst")).FullName;
    }

    public void Dispose()
    {
        try
        {
            foreach (var file in Directory.EnumerateFiles(_root, "*", SearchOption.AllDirectories))
                File.SetAttributes(file, FileAttributes.Normal);
            Directory.Delete(_root, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    private static FastTransferOptions Options(int min = 1, Func<string, bool>? beforeWrite = null, int threads = 4,
        long free = 1L << 40) => new()
    {
        MinItems = min,
        Threads = threads,
        ProbeVolume = path => new FastVolume(path[..3], path[..1].ToUpperInvariant(), FastDiskKind.Nvme),
        FreeSpace = _ => free,
        CheckSystemFolders = false,
        BeforeWrite = beforeWrite,
    };

    private string Make(string relative, int size = 10)
    {
        var path = Path.Combine(_src, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, Enumerable.Repeat((byte)7, size).ToArray());
        return path;
    }

    private string[] MakeMany(int count) => Enumerable.Range(0, count).Select(i => Make($"f{i}.txt", i)).ToArray();

    private static string Reject(FastTransferKind kind, IReadOnlyList<string> sources, string dst, FastTransferOptions? options = null)
    {
        var job = new FastTransferJob(kind, dst);
        Assert.Null(FastTransferEngine.TryPlan(kind, sources, dst, job, options ?? Options(), out var reason));
        job.Release();
        return reason;
    }

    private (FastTransferPlan Plan, FastTransferResult Result) Run(
        FastTransferKind kind, IReadOnlyList<string> sources, FastTransferOptions? options = null, FastTransferJob? job = null)
    {
        options ??= Options();
        job ??= new FastTransferJob(kind, _dst);
        var plan = FastTransferEngine.TryPlan(kind, sources, _dst, job, options, out var reason);
        Assert.True(plan is not null, reason);
        var result = FastTransferEngine.Execute(plan, job, options);
        job.Release();
        return (plan, result);
    }

    // ---------- 规则 ----------

    [Theory]
    [InlineData(@"C:\work\a.txt", true)]
    [InlineData(@"D:\", true)]
    [InlineData(@"\\server\share\a", false)]
    [InlineData(@"::{20D04FE0-3AEA-1069-A2D8-08002B30309D}", false)]
    [InlineData(@"C:\$Recycle.Bin\S-1", false)]
    [InlineData(@"C:\work\trailing.", false)]
    [InlineData(@"C:\work\..\a", false)]
    [InlineData(@"C:\work\nul.txt", false)]
    [InlineData(@"C:/work/a", false)]
    public void OnlyPlainLocalPathsAreAccepted(string path, bool expected)
        => Assert.Equal(expected, FastTransferLogic.IsPlainPath(path));

    [Fact]
    public void DiskClassificationAndThreads()
    {
        Assert.Equal(FastDiskKind.Nvme, FastTransferLogic.ClassifyDisk(0x11, false, false));
        Assert.Equal(FastDiskKind.Ssd, FastTransferLogic.ClassifyDisk(0xB, false, false));
        Assert.Equal(FastDiskKind.Unsupported, FastTransferLogic.ClassifyDisk(0xB, false, true));
        Assert.Equal(FastDiskKind.Unsupported, FastTransferLogic.ClassifyDisk(0x7, false, false));
        Assert.Equal(FastDiskKind.Unsupported, FastTransferLogic.ClassifyDisk(0xF, false, false));
        Assert.Equal(16, FastTransferLogic.ThreadsFor(FastDiskKind.Nvme, 32));
        Assert.Equal(8, FastTransferLogic.ThreadsFor(FastDiskKind.Ssd, 32));
        Assert.Equal(4, FastTransferLogic.ThreadsFor(FastDiskKind.Ssd, 2));
    }

    [Fact]
    public void BigFilesGoFirstAndSmallFilesAlternate()
    {
        var big = FastTransferLogic.BigFile;
        var groups = new List<List<(string Name, long Size)>>
        {
            new() { ("a1", 1), ("a2", 1), ("big", big) },
            new() { ("b1", 1), ("huge", big * 2) },
        };
        Assert.Equal(["huge", "big", "a1", "b1", "a2"],
            FastTransferLogic.Order(groups, item => item.Size).Select(item => item.Name));
    }

    [Fact]
    public void PastePrecheckLeavesOrdinaryPastesNative()
    {
        bool May(FastTransferKind kind, string[] sources, string? dst)
            => FastTransferLogic.MayHandlePaste(kind, sources, dst, p => p[0] != 'Z', p => !p.EndsWith(".txt"));
        var many = Enumerable.Range(0, 60).Select(i => $@"C:\a\{i}.txt").ToArray();

        Assert.True(May(FastTransferKind.Copy, many, @"D:\b"));
        Assert.True(May(FastTransferKind.Move, many, @"C:\b"));
        Assert.False(May(FastTransferKind.Move, many, @"D:\b"));
        Assert.False(May(FastTransferKind.Copy, many, @"C:\a"));
        Assert.False(May(FastTransferKind.Copy, many, @"Z:\b"));
        Assert.False(May(FastTransferKind.Copy, many, null));
        Assert.False(May(FastTransferKind.Copy, [@"C:\a\1.txt"], @"C:\b"));
        Assert.True(May(FastTransferKind.Copy, [@"C:\a\dir"], @"C:\b"));
        Assert.False(May(FastTransferKind.Copy, [@"C:\a\dir"], @"C:\a\dir\sub"));
        Assert.False(May(FastTransferKind.Move, [@"C:\a\dir"], @"C:\b"));
    }

    [Fact]
    public void ProgressTextDescribesState()
    {
        Assert.Equal("正在复制 50% · 5/10 项 · 10 MB/s", FastTransferLogic.ProgressText(
            FastTransferKind.Copy, FastTransferPhase.Running, false, 5, 10, 50, 100, 10 << 20));
        Assert.Equal("已暂停移动 50% · 5/10 项", FastTransferLogic.ProgressText(
            FastTransferKind.Move, FastTransferPhase.Running, true, 5, 10, 50, 100, 0));
    }

    [Fact]
    public void ExtensionIsRegisteredAndOffByDefault()
    {
        var feature = ExtensionsRegistry.Find(FastTransferLogic.ExtensionId);
        Assert.NotNull(feature);
        Assert.Equal("快速传输", feature.Title);
        Assert.False(ExtensionSettingsLogic.IsEnabled(new ExtensionSettings(), feature.Id));
    }

    // ---------- 准入 ----------

    [Fact]
    public void UnsafeBatchesFallBack()
    {
        var file = Make(@"dir\sub\a.txt");
        var dir = Path.Combine(_src, "dir");
        Assert.Equal("same folder", Reject(FastTransferKind.Copy, [dir], _src));
        Assert.Equal("into itself", Reject(FastTransferKind.Copy, [dir], Path.Combine(dir, "sub")));
        Assert.Equal("nested sources", Reject(FastTransferKind.Copy, [dir, file], _dst));
        Assert.Equal("duplicate", Reject(FastTransferKind.Copy, [file, file], _dst));
        Assert.Equal("small batch", Reject(FastTransferKind.Copy, [dir], _dst, Options(min: 50)));
        Assert.Equal("small batch", Reject(FastTransferKind.Move, [dir], _dst, Options(min: 50)));
        Assert.Equal("no space", Reject(FastTransferKind.Copy, [dir], _dst, Options(free: 1024)));
        Assert.Equal("unsupported disk", Reject(FastTransferKind.Copy, [dir], _dst,
            new FastTransferOptions { MinItems = 1, ProbeVolume = _ => null }));

        File.WriteAllText(Path.Combine(_dst, "A.TXT"), "keep");
        Assert.Equal("conflict", Reject(FastTransferKind.Copy, [file], _dst));
        Assert.Equal("conflict", Reject(FastTransferKind.Move, [file], _dst));
        Assert.Equal("conflict", Reject(FastTransferKind.Copy, [.. MakeMany(20), file], _dst));
    }

    [Fact]
    public void LinksAndConnectedFilesFallBack()
    {
        var page = Make("page.htm");
        Directory.CreateDirectory(Path.Combine(_src, "page_files"));
        Assert.Equal("connected files", Reject(FastTransferKind.Copy, [page], _dst));

        Make(@"dir\a.txt");
        var link = Path.Combine(_src, @"dir\link");
        using (var process = Process.Start(new ProcessStartInfo("cmd.exe", $"/c mklink /J \"{link}\" \"{_dst}\"")
               { CreateNoWindow = true, UseShellExecute = false })!)
        {
            process.WaitForExit();
        }
        try
        {
            Assert.True(Directory.Exists(link));
            var other = Directory.CreateDirectory(Path.Combine(_root, "other")).FullName;
            Assert.Equal("special attributes", Reject(FastTransferKind.Copy, [Path.Combine(_src, "dir")], other));
            Assert.Equal("linked folder", Reject(FastTransferKind.Copy, [Make("b.txt")], link));
        }
        finally
        {
            Directory.Delete(link);
        }
    }

    // ---------- 执行 ----------

    [Fact]
    public void CopiesTreeWithTimesAttributesAndLongPaths()
    {
        var stamp = new DateTime(2021, 5, 6, 7, 8, 9, DateTimeKind.Utc);
        var hidden = Make(@"dir\hidden.txt");
        File.SetLastWriteTimeUtc(hidden, stamp);
        File.SetAttributes(hidden, FileAttributes.Hidden | FileAttributes.ReadOnly);
        var deep = Path.Combine("dir", new string('d', 120), new string('e', 120), "deep.txt");
        Make(deep, 100);
        Make(@"dir\big.bin", (int)FastTransferLogic.BigFile + 5);
        Directory.CreateDirectory(Path.Combine(_src, @"dir\empty"));
        Directory.SetLastWriteTimeUtc(Path.Combine(_src, "dir"), stamp);

        var job = new FastTransferJob(FastTransferKind.Copy, _dst);
        var (plan, result) = Run(FastTransferKind.Copy, [Path.Combine(_src, "dir")], job: job);

        Assert.Empty(result.Leftovers);
        Assert.Equal(plan.ItemCount, result.Completed);
        Assert.Equal(plan.TotalBytes, job.DoneBytes);
        Assert.Equal(job.TotalWork, job.DoneWork);
        var copy = Path.Combine(_dst, @"dir\hidden.txt");
        Assert.Equal(stamp, File.GetLastWriteTimeUtc(copy));
        Assert.True(File.GetAttributes(copy).HasFlag(FileAttributes.Hidden | FileAttributes.ReadOnly));
        Assert.Equal(100, new FileInfo(Path.Combine(_dst, deep)).Length);
        Assert.True(Directory.Exists(Path.Combine(_dst, @"dir\empty")));
        Assert.Equal(stamp, Directory.GetLastWriteTimeUtc(Path.Combine(_dst, "dir")));

        var undo = FastTransferEngine.RecordUndo(plan, result)!;
        var check = FastTransferEngine.CheckUndo(undo);
        Assert.Single(check.Ready);
        Assert.Equal(0, check.Changed);
    }

    [Fact]
    public void NeverOverwritesAFileThatAppearsMidway()
    {
        var files = MakeMany(3);
        var raced = Path.Combine(_dst, "f1.txt");
        var (_, result) = Run(FastTransferKind.Copy, files, Options(beforeWrite: source =>
        {
            if (source == files[1]) File.WriteAllText(raced, "theirs");
            return true;
        }));
        Assert.Equal("theirs", File.ReadAllText(raced));
        Assert.Equal(new FastTransferLeftover(files[1], _dst), Assert.Single(result.Leftovers));
        Assert.DoesNotContain(result.Written, item => item.Target == raced);
    }

    [Fact]
    public void LockedFileInsideTreeIsLeftForTheShell()
    {
        Make(@"dir\sub\ok.txt");
        var locked = Make(@"dir\sub\locked.txt");
        using var hold = new FileStream(locked, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        var (_, result) = Run(FastTransferKind.Copy, [Path.Combine(_src, "dir")]);
        Assert.Equal(new FastTransferLeftover(locked, Path.Combine(_dst, @"dir\sub")), Assert.Single(result.Leftovers));
    }

    [Fact]
    public void TotalFailureAbortsAndLeavesNothingBehind()
    {
        for (var i = 0; i < 20; i++) Make($@"dir\sub\{i}.txt");
        var (_, result) = Run(FastTransferKind.Copy, [Path.Combine(_src, "dir")],
            Options(beforeWrite: source => !source.EndsWith(".txt")));
        Assert.True(result.Aborted);
        Assert.Empty(Directory.EnumerateFileSystemEntries(_dst));
    }

    [Fact]
    public void CancelKeepsFinishedFilesAndDropsEmptyFolders()
    {
        for (var i = 0; i < 5; i++) Make($@"dir\a\{i}.txt");
        Directory.CreateDirectory(Path.Combine(_src, @"dir\empty"));
        var job = new FastTransferJob(FastTransferKind.Copy, _dst);
        var written = 0;
        var (_, result) = Run(FastTransferKind.Copy, [Path.Combine(_src, "dir")], Options(threads: 1, beforeWrite: source =>
        {
            if (source.EndsWith(".txt") && ++written == 3) job.Cancel();
            return true;
        }), job);

        Assert.True(result.Cancelled);
        Assert.Empty(result.Leftovers);
        Assert.Equal(2, Directory.GetFiles(Path.Combine(_dst, @"dir\a")).Length);
        Assert.False(Directory.Exists(Path.Combine(_dst, @"dir\empty")));
    }

    [Fact]
    public async Task PauseHoldsWorkUntilResumed()
    {
        var files = MakeMany(3);
        var job = new FastTransferJob(FastTransferKind.Copy, _dst);
        var plan = FastTransferEngine.TryPlan(FastTransferKind.Copy, files, _dst, job, Options(), out _)!;
        job.SetPaused(true);
        var run = Task.Run(() => FastTransferEngine.Execute(plan, job, Options()));
        await Task.Delay(100);
        Assert.False(run.IsCompleted);
        Assert.Empty(Directory.EnumerateFileSystemEntries(_dst));
        job.SetPaused(false);
        Assert.Equal(3, (await run).Completed);
        job.Release();
    }

    [Fact]
    public void BulkIdentitiesMatchPerFileIdentities()
    {
        var files = MakeMany(20);
        var ids = FastTransferEngine.IdentitiesOf(files);
        Assert.Equal(20, ids.Count);
        Assert.All(files, file => Assert.Equal(FastTransferNative.IdOf(file), ids[file]));
    }

    [Fact]
    public void RealVolumeProbeDoesNotThrow()
    {
        var volume = FastTransferNative.ProbeVolume(_root);
        if (volume is not null) Assert.NotEqual(FastDiskKind.Unsupported, volume.Kind);
    }

    // ---------- 调度与撤销 ----------

    private readonly List<(FastTransferKind Kind, string[] Sources, string Destination)> _shellCalls = [];
    private readonly FileOperationTracker _tracker = new();

    private FastTransferService Service(FastTransferOptions? options = null) => new(
        options ?? Options(), _tracker,
        (kind, batches, _) =>
        {
            foreach (var (sources, destination) in batches) _shellCalls.Add((kind, sources.ToArray(), destination));
            return Task.CompletedTask;
        },
        (paths, _) =>
        {
            foreach (var path in paths)
            {
                if (Directory.Exists(path)) Directory.Delete(path, true);
                else File.Delete(path);
            }
            return Task.CompletedTask;
        },
        () => { });

    [Fact]
    public async Task IneligibleBatchGoesToTheShellWhole()
    {
        var files = MakeMany(3);
        var service = Service(Options(min: 50));
        await service.RunAsync(FastTransferKind.Copy, files, _dst, IntPtr.Zero);
        Assert.Equal(files, Assert.Single(_shellCalls).Sources);
        Assert.Null(service.LastUndo);
        Assert.False(_tracker.IsBusy);
        Assert.Equal(0, service.JobCount);
    }

    [Fact]
    public async Task IndividualFailuresAreRetriedByTheShell()
    {
        var files = MakeMany(5);
        var service = Service(Options(beforeWrite: source => source != files[2]));
        await service.RunAsync(FastTransferKind.Copy, files, _dst, IntPtr.Zero);
        var call = Assert.Single(_shellCalls);
        Assert.Equal([files[2]], call.Sources);
        Assert.Equal(_dst, call.Destination);
        Assert.Equal(4, service.LastUndo!.Entries.Count);
    }

    [Fact]
    public void NativeMutationKeys()
    {
        const System.Windows.Input.ModifierKeys none = System.Windows.Input.ModifierKeys.None;
        const System.Windows.Input.ModifierKeys ctrl = System.Windows.Input.ModifierKeys.Control;
        Assert.True(ShellShortcutRouting.IsNativeMutationKey(none, System.Windows.Input.Key.Delete));
        Assert.True(ShellShortcutRouting.IsNativeMutationKey(none, System.Windows.Input.Key.F2));
        Assert.True(ShellShortcutRouting.IsNativeMutationKey(ctrl, System.Windows.Input.Key.V));
        Assert.False(ShellShortcutRouting.IsNativeMutationKey(ctrl, System.Windows.Input.Key.C));
        Assert.False(ShellShortcutRouting.IsNativeMutationKey(none, System.Windows.Input.Key.N));
    }

    [Fact]
    public async Task UndoAndRedoMove()
    {
        var files = MakeMany(20);
        var service = Service();
        await service.RunAsync(FastTransferKind.Move, files, _dst, IntPtr.Zero);
        Assert.All(files, file => Assert.False(File.Exists(file)));
        Assert.Equal(FastUndoClaim.Certain, service.Claim);

        var undo = service.LastUndo!;
        var outcome = await service.UndoAsync(undo, await service.CheckUndoAsync(undo), IntPtr.Zero);
        Assert.Equal(20, outcome.Undone);
        Assert.All(files, file => Assert.True(File.Exists(file)));
        Assert.NotNull(service.LastRedo);

        await service.RedoAsync(IntPtr.Zero);
        Assert.Equal(20, Directory.GetFiles(_dst).Length);
        Assert.Null(service.LastRedo);
        Assert.Empty(_shellCalls);
        Assert.False(_tracker.IsBusy);
    }

    [Fact]
    public async Task UndoCopyDetectsChangesAndSkipsReplacements()
    {
        var files = MakeMany(3);
        var service = Service();
        await service.RunAsync(FastTransferKind.Copy, files, _dst, IntPtr.Zero);
        var undo = service.LastUndo!;
        Assert.Equal(0, (await service.CheckUndoAsync(undo)).Changed);

        File.AppendAllText(Path.Combine(_dst, "f1.txt"), "edited");
        File.Move(Path.Combine(_dst, "f2.txt"), Path.Combine(_root, "away.txt"));
        File.WriteAllText(Path.Combine(_dst, "f2.txt"), "replacement");

        var check = await service.CheckUndoAsync(undo);
        Assert.Equal(1, check.Changed);
        Assert.Equal(1, check.Missing);
        var outcome = await service.UndoAsync(undo, check, IntPtr.Zero);
        Assert.Equal(2, outcome.Undone);
        Assert.Equal("replacement", File.ReadAllText(Path.Combine(_dst, "f2.txt")));
    }

    [Fact]
    public async Task LaterOperationsReleaseTheUndoKey()
    {
        var service = Service();
        await service.RunAsync(FastTransferKind.Copy, MakeMany(2), _dst, IntPtr.Zero);
        service.NotePossibleMutation();
        Assert.Equal(FastUndoClaim.Uncertain, service.Claim);
        service.NoteOtherMutation();
        Assert.Equal(FastUndoClaim.None, service.Claim);
        Assert.NotNull(service.LastUndo);
    }

    [Fact]
    public async Task CancelledTransferThrowsAndStaysUndoable()
    {
        FastTransferService? service = null;
        var count = 0;
        service = Service(Options(threads: 1, beforeWrite: _ =>
        {
            if (++count == 2) service!.ActiveJob!.Cancel();
            return true;
        }));
        FastTransferOutcome? outcome = null;
        service.Finished += (_, done) => outcome = done;
        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => service.RunAsync(FastTransferKind.Move, MakeMany(4), _dst, IntPtr.Zero));
        Assert.True(outcome!.Cancelled);
        Assert.Equal(2, outcome.Completed);
        Assert.Equal(2, service.LastUndo!.Entries.Count);
        Assert.False(_tracker.IsBusy);
    }
}
