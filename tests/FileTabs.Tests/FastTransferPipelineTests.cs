using System.IO;

namespace FileTabs.Tests;

public sealed class FastTransferPipelineTests : IDisposable
{
    private readonly string _root = Path.Combine(@"D:\Temp", $"filetabs-ft-pipe-{Guid.NewGuid():N}");
    private readonly string _src;
    private readonly string _dst;

    public FastTransferPipelineTests()
    {
        Directory.CreateDirectory(@"D:\Temp");
        _src = Directory.CreateDirectory(Path.Combine(_root, "src")).FullName;
        _dst = Directory.CreateDirectory(Path.Combine(_root, "dst")).FullName;
    }

    public void Dispose()
    {
        try
        {
            if (!Directory.Exists(_root)) return;
            foreach (var file in Directory.EnumerateFiles(_root, "*", SearchOption.AllDirectories))
                File.SetAttributes(file, FileAttributes.Normal);
            Directory.Delete(_root, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    private static FastTransferOptions Options(
        int? threads = 4,
        Func<string, bool>? beforeWrite = null,
        Func<string, string, int?>? copyHook = null,
        Action<string>? pipelineEvent = null,
        Func<string, FastVolume?>? probeVolume = null) => new()
    {
        MinItems = 1,
        Threads = threads,
        ProbeVolume = probeVolume ?? (path => new FastVolume(path[..3], path[..1].ToUpperInvariant(), FastDiskKind.Nvme)),
        FreeSpace = _ => 1L << 40,
        CheckSystemFolders = false,
        BeforeWrite = beforeWrite,
        CopyHook = copyHook,
        PipelineEvent = pipelineEvent,
    };

    private string Make(string relative, int size = 10)
    {
        var path = Path.Combine(_src, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, Enumerable.Repeat((byte)3, size).ToArray());
        return path;
    }

    [Fact]
    public void PipelineCopiesNestedTreeWhileScanMkdirAndCopyOverlap()
    {
        for (var d = 0; d < 8; d++)
        {
            for (var f = 0; f < 6; f++) Make($@"tree\d{d}\f{f}.txt", 32);
        }

        var scans = 0;
        var copiesBeforeScanDone = 0;
        var mkdirs = 0;
        var options = Options(threads: 4, pipelineEvent: stage =>
        {
            switch (stage)
            {
                case "scan":
                    Interlocked.Increment(ref scans);
                    Thread.Sleep(8);
                    break;
                case "mkdir":
                    Interlocked.Increment(ref mkdirs);
                    break;
                case "copy":
                    if (Volatile.Read(ref scans) < 9) Interlocked.Increment(ref copiesBeforeScanDone);
                    break;
            }
        });

        var job = new FastTransferJob(FastTransferKind.Copy, _dst);
        var plan = FastTransferEngine.TryPlan(
            FastTransferKind.Copy, [Path.Combine(_src, "tree")], _dst, job, options, out var reason);
        Assert.True(plan is not null, reason);
        var result = FastTransferEngine.Execute(plan!, job, options);
        job.Release();

        Assert.False(result.Aborted);
        Assert.Empty(result.Leftovers);
        Assert.Equal(plan!.ItemCount, result.Completed);
        Assert.Equal(48, Directory.GetFiles(Path.Combine(_dst, "tree"), "*", SearchOption.AllDirectories).Length);
        Assert.True(mkdirs >= 9);
        Assert.True(copiesBeforeScanDone > 0, "复制应在全部目录扫描完成前开始");
    }

    [Fact]
    public void DiskFullStopsEarlyAndCleansEmptyFolders()
    {
        for (var i = 0; i < 12; i++) Make($@"full\keep\{i}.txt", 16);
        Directory.CreateDirectory(Path.Combine(_src, @"full\empty"));
        for (var i = 0; i < 8; i++) Make($@"full\later\{i}.txt", 16);

        var copies = 0;
        const int diskFull = unchecked((int)0x80070070);
        var options = Options(threads: 1, copyHook: (source, target) =>
        {
            if (Interlocked.Increment(ref copies) > 4) return diskFull;
            File.Copy(source, target, overwrite: false);
            File.SetAttributes(target, File.GetAttributes(source));
            File.SetLastWriteTimeUtc(target, File.GetLastWriteTimeUtc(source));
            return 0;
        });

        var job = new FastTransferJob(FastTransferKind.Copy, _dst);
        var plan = FastTransferEngine.TryPlan(
            FastTransferKind.Copy, [Path.Combine(_src, "full")], _dst, job, options, out var reason);
        Assert.True(plan is not null, reason);
        var result = FastTransferEngine.Execute(plan!, job, options);
        job.Release();

        Assert.False(result.Cancelled);
        var copied = Directory.Exists(Path.Combine(_dst, "full"))
            ? Directory.GetFiles(Path.Combine(_dst, "full"), "*", SearchOption.AllDirectories).Length
            : 0;
        Assert.InRange(copied, 1, 4);
        Assert.False(Directory.Exists(Path.Combine(_dst, @"full\empty")));
        Assert.True(copied < 20);
    }

    [Fact]
    public void UnbufferedCopySucceedsForLargeFileAndFallsBackWhenForced()
    {
        Assert.False(FastTransferLogic.UseUnbufferedCopy(FastTransferLogic.UnbufferedFile - 1));
        Assert.True(FastTransferLogic.UseUnbufferedCopy(FastTransferLogic.UnbufferedFile));
        Assert.Equal(6, FastTransferLogic.AdjustNvmeThreads(5, 16, 100, 120));
        Assert.Equal(4, FastTransferLogic.AdjustNvmeThreads(5, 16, 100, 80));

        var large = Path.Combine(_src, "large.bin");
        using (var stream = File.Create(large)) stream.SetLength(FastTransferLogic.UnbufferedFile);
        FastTransferNative.UnbufferedAttempts = 0;
        FastTransferNative.UnbufferedFallbacks = 0;
        FastTransferNative.ForceUnbufferedFailure = false;

        var options = Options(threads: 1);
        var job = new FastTransferJob(FastTransferKind.Copy, _dst);
        var plan = FastTransferEngine.TryPlan(FastTransferKind.Copy, [large], _dst, job, options, out var reason);
        Assert.True(plan is not null, reason);
        var result = FastTransferEngine.Execute(plan!, job, options);
        job.Release();
        Assert.Empty(result.Leftovers);
        Assert.Equal(FastTransferLogic.UnbufferedFile, new FileInfo(Path.Combine(_dst, "large.bin")).Length);
        Assert.True(FastTransferNative.UnbufferedAttempts >= 1);

        File.Delete(Path.Combine(_dst, "large.bin"));
        FastTransferNative.ForceUnbufferedFailure = true;
        FastTransferNative.UnbufferedFallbacks = 0;
        job = new FastTransferJob(FastTransferKind.Copy, _dst);
        plan = FastTransferEngine.TryPlan(FastTransferKind.Copy, [large], _dst, job, options, out reason);
        Assert.True(plan is not null, reason);
        result = FastTransferEngine.Execute(plan!, job, options);
        job.Release();
        Assert.Empty(result.Leftovers);
        Assert.Equal(FastTransferLogic.UnbufferedFile, new FileInfo(Path.Combine(_dst, "large.bin")).Length);
        Assert.True(FastTransferNative.UnbufferedFallbacks >= 1);
        Assert.False(FastTransferNative.ForceUnbufferedFailure);
    }

    [Fact]
    public void BlockCloneRequiresRefsFlagAndSameVolumeThenFallsBack()
    {
        Assert.False(FastTransferLogic.CanBlockClone("NTFS", FastTransferLogic.FileSupportsBlockRefcounting, true));
        Assert.False(FastTransferLogic.CanBlockClone("NTFS", 0, true));
        Assert.False(FastTransferLogic.CanBlockClone("ReFS", 0, true));
        Assert.False(FastTransferLogic.CanBlockClone("ReFS", FastTransferLogic.FileSupportsBlockRefcounting, false));
        Assert.True(FastTransferLogic.CanBlockClone("ReFS", FastTransferLogic.FileSupportsBlockRefcounting, true));

        var ntfs = new FastVolume(@"D:\", "ntfs-guid", FastDiskKind.Nvme, false, "NTFS", 0);
        var refs = new FastVolume(@"R:\", "refs-guid", FastDiskKind.Nvme, true, "ReFS",
            FastTransferLogic.FileSupportsBlockRefcounting);
        Assert.False(FastTransferNative.ShouldClone(ntfs, ntfs, 4096));
        Assert.False(FastTransferNative.ShouldClone(refs, ntfs, 4096));
        Assert.True(FastTransferNative.ShouldClone(refs, refs, 4096));

        var file = Make("clone.txt", 64);
        FastTransferNative.CloneAttempts = 0;
        var options = Options(threads: 1);
        var job = new FastTransferJob(FastTransferKind.Copy, _dst);
        var plan = FastTransferEngine.TryPlan(FastTransferKind.Copy, [file], _dst, job, options, out var reason);
        Assert.True(plan is not null, reason);
        var result = FastTransferEngine.Execute(plan!, job, options);
        job.Release();
        Assert.Empty(result.Leftovers);
        Assert.Equal(64, new FileInfo(Path.Combine(_dst, "clone.txt")).Length);
        Assert.Equal(0, FastTransferNative.CloneAttempts);

        File.Delete(Path.Combine(_dst, "clone.txt"));
        var cloneOptions = Options(threads: 1, probeVolume: path => new FastVolume(
            path[..3], "refs-guid", FastDiskKind.Nvme, true, "ReFS",
            FastTransferLogic.FileSupportsBlockRefcounting));
        FastTransferNative.ForceCloneFailure = true;
        FastTransferNative.CloneAttempts = 0;
        FastTransferNative.CloneFallbacks = 0;
        job = new FastTransferJob(FastTransferKind.Copy, _dst);
        plan = FastTransferEngine.TryPlan(FastTransferKind.Copy, [file], _dst, job, cloneOptions, out reason);
        Assert.True(plan is not null, reason);
        result = FastTransferEngine.Execute(plan!, job, cloneOptions);
        job.Release();
        Assert.Empty(result.Leftovers);
        Assert.Equal(64, new FileInfo(Path.Combine(_dst, "clone.txt")).Length);
        Assert.True(FastTransferNative.CloneAttempts >= 1);
        Assert.True(FastTransferNative.CloneFallbacks >= 1);
    }

    [Fact]
    public void LargeUnbufferedCopyDoesNotFallBackOnThisVolume()
    {
        var large = Path.Combine(_src, "half.bin");
        using (var stream = File.Create(large)) stream.SetLength(64L << 20);
        FastTransferNative.UnbufferedAttempts = 0;
        FastTransferNative.UnbufferedFallbacks = 0;
        FastTransferNative.ForceUnbufferedFailure = false;

        var options = Options(threads: 2);
        var job = new FastTransferJob(FastTransferKind.Copy, _dst);
        var plan = FastTransferEngine.TryPlan(FastTransferKind.Copy, [large], _dst, job, options, out var reason);
        Assert.True(plan is not null, reason);
        var result = FastTransferEngine.Execute(plan!, job, options);
        job.Release();
        Assert.Empty(result.Leftovers);
        Assert.Equal(64L << 20, new FileInfo(Path.Combine(_dst, "half.bin")).Length);
        Assert.True(FastTransferNative.UnbufferedAttempts >= 1);
        Assert.Equal(0, FastTransferNative.UnbufferedFallbacks);
    }
}
