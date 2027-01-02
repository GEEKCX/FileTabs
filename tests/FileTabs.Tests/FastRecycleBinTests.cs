using System.IO;
using System.Text;
using FileTabs;

namespace FileTabs.Tests;

/// <summary>
/// 只操作临时目录里的模拟回收站根；绝不读写宿主机真实的
/// %SystemDrive%\$Recycle.Bin。
/// </summary>
public sealed class FastRecycleBinTests : IDisposable
{
    private readonly string _root = Path.Combine(
        Path.GetTempPath(), "FileTabsFastRecycleTests", Guid.NewGuid().ToString("N"));

    public FastRecycleBinTests()
    {
        FastRecycleBin.ResetCacheForTests();
        Directory.CreateDirectory(_root);
    }

    private static byte[] WriteVersion2Metadata(string bin, string suffix, long size = 0)
    {
        var header = FastRecycleBin.BuildMetadataHeader(
            size, DateTime.UtcNow, @"D:\Bench\sample.bin");
        File.WriteAllBytes(Path.Combine(bin, "$I" + suffix), header);
        return header;
    }

    private static void BumpDirectoryStamp(string bin)
    {
        var next = Directory.GetLastWriteTimeUtc(bin).AddSeconds(5);
        Directory.SetLastWriteTimeUtc(bin, next);
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // 临时目录清理失败不影响断言结果。
        }
    }

    [Fact]
    public void MetadataHeaderIsVersion2WithUtf16Path()
    {
        var deletedAt = new DateTime(2026, 12, 3, 10, 30, 0, DateTimeKind.Utc);
        var original = @"D:\Projects\FileTabs\sample.txt";
        var header = FastRecycleBin.BuildMetadataHeader(1234, deletedAt, original);

        Assert.True(FastRecycleBin.IsVersion2Header(header));
        Assert.Equal(2, BitConverter.ToInt64(header, 0));
        Assert.Equal(1234, BitConverter.ToInt64(header, 8));
        Assert.Equal(deletedAt.ToFileTimeUtc(), BitConverter.ToInt64(header, 16));

        var charCount = (int)BitConverter.ToUInt32(header, 24);
        Assert.Equal(original.Length + 1, charCount);
        Assert.Equal(header.Length, 28 + (charCount * 2));
        var decoded = Encoding.Unicode.GetString(header, 28, header.Length - 28);
        Assert.Equal(original + "\0", decoded);
    }

    [Fact]
    public void Version1HeaderIsRejected()
    {
        var version1 = BitConverter.GetBytes(1L);
        Assert.False(FastRecycleBin.IsVersion2Header(version1));
        Assert.False(FastRecycleBin.IsVersion2Header(Array.Empty<byte>()));
        Assert.False(FastRecycleBin.IsVersion2Header(new byte[4]));
    }

    [Fact]
    public void SimulatedDirectoryMoveWritesRandomRAndVersion2I()
    {
        var bin = Path.Combine(_root, "bin");
        Directory.CreateDirectory(bin);
        var source = Path.Combine(_root, "source");
        Directory.CreateDirectory(source);
        File.WriteAllText(Path.Combine(source, "inside.txt"), "abc");

        var plan = new FastRecyclePlan(
            source, bin, "ABC123", 3, 1024 * 1024, true, DateTime.UtcNow);

        var outcome = FastRecycleBin.TryRecycleCore(plan);

        Assert.Equal(FastRecycleOutcome.Recycled, outcome);
        Assert.False(Directory.Exists(source));
        var recycled = Path.Combine(bin, "$RABC123");
        Assert.True(Directory.Exists(recycled));
        Assert.True(File.Exists(Path.Combine(recycled, "inside.txt")));

        var metadata = Path.Combine(bin, "$IABC123");
        Assert.True(File.Exists(metadata));
        var header = File.ReadAllBytes(metadata);
        Assert.True(FastRecycleBin.IsVersion2Header(header));
        // 目录的大小字段按 Explorer 约定是 0。
        Assert.Equal(0, BitConverter.ToInt64(header, 8));
        var pathLength = (int)BitConverter.ToUInt32(header, 24);
        Assert.Equal(source, Encoding.Unicode.GetString(
            header, 28, (pathLength - 1) * 2));
    }

    [Fact]
    public void MetadataWriteFailureLeavesTheSourceInPlace()
    {
        var bin = Path.Combine(_root, "bin");
        Directory.CreateDirectory(bin);
        var source = Path.Combine(_root, "source");
        Directory.CreateDirectory(source);
        File.WriteAllText(Path.Combine(source, "keep.txt"), "keep");

        var plan = new FastRecyclePlan(
            source, bin, "FAIL01", 4, 1024 * 1024, true, DateTime.UtcNow);

        var outcome = FastRecycleBin.TryRecycleCore(
            plan,
            (_, _) => throw new IOException("simulated $I write failure"));

        // 回归：现在先写 $I 再搬 $R，写失败时源目录根本没动，不会出现
        // "搬走了但回滚失败 → 回收站里看不到的文件静默丢失"。
        Assert.Equal(FastRecycleOutcome.NotEligible, outcome);
        Assert.True(Directory.Exists(source));
        Assert.Equal("keep", File.ReadAllText(Path.Combine(source, "keep.txt")));
        Assert.False(Directory.Exists(Path.Combine(bin, "$RFAIL01")));
        Assert.False(File.Exists(Path.Combine(bin, "$IFAIL01")));
        Assert.Empty(Directory.EnumerateFileSystemEntries(bin));
    }

    [Fact]
    public void MoveFailureCleansUpMetadataAndLeavesSourceInPlace()
    {
        var bin = Path.Combine(_root, "bin");
        Directory.CreateDirectory(bin);
        var source = Path.Combine(_root, "source");
        Directory.CreateDirectory(source);
        File.WriteAllText(Path.Combine(source, "keep.txt"), "keep");

        var plan = new FastRecyclePlan(
            source, bin, "MOVF01", 4, 1024 * 1024, true, DateTime.UtcNow);

        var outcome = FastRecycleBin.TryRecycleCore(
            plan, move: (_, _) => false);

        Assert.Equal(FastRecycleOutcome.NotEligible, outcome);
        Assert.True(Directory.Exists(source));
        Assert.Equal("keep", File.ReadAllText(Path.Combine(source, "keep.txt")));
        Assert.False(File.Exists(Path.Combine(bin, "$IMOVF01")));
        Assert.Empty(Directory.EnumerateFileSystemEntries(bin));
    }

    [Fact]
    public void QuotaRejectionLeavesTheSourceUntouched()
    {
        var bin = Path.Combine(_root, "bin");
        Directory.CreateDirectory(bin);
        var source = Path.Combine(_root, "source");
        Directory.CreateDirectory(source);
        File.WriteAllText(Path.Combine(source, "keep.txt"), "keep");

        // 配额 10 字节，条目本身 11 字节：必须在搬移前就拒绝。
        var plan = new FastRecyclePlan(
            source, bin, "QUOTA1", 11, 10, true, DateTime.UtcNow);

        var outcome = FastRecycleBin.TryRecycleCore(plan);

        Assert.Equal(FastRecycleOutcome.NotEligible, outcome);
        Assert.True(Directory.Exists(source));
        Assert.True(File.Exists(Path.Combine(source, "keep.txt")));
        Assert.Empty(Directory.EnumerateFileSystemEntries(bin));
    }

    [Fact]
    public void ExistingVersion1MetadataForcesFallback()
    {
        var bin = Path.Combine(_root, "bin");
        Directory.CreateDirectory(bin);
        File.WriteAllBytes(Path.Combine(bin, "$IOLD001"), BitConverter.GetBytes(1L));
        var source = Path.Combine(_root, "source");
        Directory.CreateDirectory(source);

        var plan = new FastRecyclePlan(
            source, bin, "NEW001", 0, 1024 * 1024, true, DateTime.UtcNow);

        var outcome = FastRecycleBin.TryRecycleCore(plan);

        Assert.Equal(FastRecycleOutcome.NotEligible, outcome);
        Assert.True(Directory.Exists(source));
        Assert.False(Directory.Exists(Path.Combine(bin, "$RNEW001")));
    }

    [Fact]
    public void FileMoveStoresItsRealSizeInMetadata()
    {
        var bin = Path.Combine(_root, "bin");
        Directory.CreateDirectory(bin);
        var source = Path.Combine(_root, "photo.jpg");
        File.WriteAllBytes(source, new byte[7]);

        var plan = new FastRecyclePlan(
            source, bin, "FILE01", 7, 1024 * 1024, false, DateTime.UtcNow);

        var outcome = FastRecycleBin.TryRecycleCore(plan);

        Assert.Equal(FastRecycleOutcome.Recycled, outcome);
        Assert.False(File.Exists(source));
        Assert.True(File.Exists(Path.Combine(bin, "$RFILE01")));
        var header = File.ReadAllBytes(Path.Combine(bin, "$IFILE01"));
        Assert.Equal(7, BitConverter.ToInt64(header, 8));
    }

    [Fact]
    public void SuccessfulRecycleNotifiesShell()
    {
        var bin = Path.Combine(_root, "bin");
        Directory.CreateDirectory(bin);
        var source = Path.Combine(_root, "notify.txt");
        File.WriteAllText(source, "x");

        var plan = new FastRecyclePlan(
            source, bin, "NOTE01", 1, 1024 * 1024, false, DateTime.UtcNow);

        var notifications = 0;
        var outcome = FastRecycleBin.TryRecycleCore(
            plan, notify: () => notifications++);

        Assert.Equal(FastRecycleOutcome.Recycled, outcome);
        Assert.Equal(1, notifications);
    }

    [Fact]
    public void BatchAccumulatesUsageAgainstTheQuota()
    {
        var bin = Path.Combine(_root, "bin");
        Directory.CreateDirectory(bin);
        var batch = new FastRecycleBin.Batch();

        FastRecycleOutcome Recycle(string name)
        {
            var source = Path.Combine(_root, name);
            File.WriteAllBytes(source, new byte[400]);
            var plan = new FastRecyclePlan(source, bin, name, 400, 1000, false, DateTime.UtcNow);
            return FastRecycleBin.TryRecycleCore(plan, batch: batch);
        }

        Assert.Equal(FastRecycleOutcome.Recycled, Recycle("A"));
        Assert.Equal(FastRecycleOutcome.NotEligible, Recycle("B"));
        Assert.True(File.Exists(Path.Combine(_root, "B")));
    }

    [Fact]
    public void BatchRejectsEveryItemWhenExistingMetadataIsUnknown()
    {
        var bin = Path.Combine(_root, "bin");
        Directory.CreateDirectory(bin);
        File.WriteAllBytes(Path.Combine(bin, "$IOLD001"), BitConverter.GetBytes(1L));
        var batch = new FastRecycleBin.Batch();

        foreach (var name in new[] { "ONE", "TWO" })
        {
            var source = Path.Combine(_root, name);
            File.WriteAllText(source, "x");
            var plan = new FastRecyclePlan(source, bin, name, 1, 1024 * 1024, false, DateTime.UtcNow);
            Assert.Equal(FastRecycleOutcome.NotEligible, FastRecycleBin.TryRecycleCore(plan, batch: batch));
            Assert.True(File.Exists(source));
        }
    }

    [Fact]
    public void BinCache_HitSkipsRescanAndUsesVolumeGuidKey()
    {
        var bin = Path.Combine(_root, "bin");
        Directory.CreateDirectory(bin);
        var header = WriteVersion2Metadata(bin, "CACHE1");
        File.WriteAllBytes(Path.Combine(bin, "$RCACHE1"), new byte[123]);
        const string volumeGuid = "Vol{GUID-CACHE-TEST-1}";

        var first = new FastRecycleBin.Batch().GetBin(bin, default, volumeGuid);
        Assert.True(first.Eligible);
        Assert.Equal(123 + header.Length, first.Usage);
        Assert.Equal(1, first.MetadataCount);
        Assert.Equal(0, FastRecycleBin.BinCacheHits);
        Assert.Equal(1, FastRecycleBin.BinCacheMisses);

        // 新 Batch 再次校验：目录时间未变，直接命中卷 GUID 缓存。
        var second = new FastRecycleBin.Batch().GetBin(bin, default, volumeGuid);
        Assert.True(second.Eligible);
        Assert.Equal(123 + header.Length, second.Usage);
        Assert.Equal(1, second.MetadataCount);
        Assert.Equal(1, FastRecycleBin.BinCacheHits);
        Assert.Equal(1, FastRecycleBin.BinCacheMisses);
    }

    [Fact]
    public void BinCache_ExternalChangeInvalidatesAndRescans()
    {
        var bin = Path.Combine(_root, "bin");
        Directory.CreateDirectory(bin);
        var firstHeader = WriteVersion2Metadata(bin, "ORIG01");
        File.WriteAllBytes(Path.Combine(bin, "$RORIG01"), new byte[100]);
        const string volumeGuid = "Vol{GUID-CACHE-TEST-2}";

        var before = new FastRecycleBin.Batch().GetBin(bin, default, volumeGuid);
        Assert.Equal(100 + firstHeader.Length, before.Usage);

        // 模拟外部进程往回收站新增条目：目录 LastWriteTimeUtc 改变。
        var externalHeader = WriteVersion2Metadata(bin, "EXT001");
        File.WriteAllBytes(Path.Combine(bin, "$REXT001"), new byte[250]);
        BumpDirectoryStamp(bin);

        var after = new FastRecycleBin.Batch().GetBin(bin, default, volumeGuid);
        Assert.True(after.Eligible);
        Assert.Equal(2, after.MetadataCount);
        Assert.Equal(
            100 + firstHeader.Length + 250 + externalHeader.Length, after.Usage);
        Assert.Equal(2, FastRecycleBin.BinCacheMisses);
        Assert.Equal(0, FastRecycleBin.BinCacheHits);
    }

    [Fact]
    public void BinCache_RecordAddsIncrementallyAndNextBatchHits()
    {
        var bin = Path.Combine(_root, "bin");
        Directory.CreateDirectory(bin);
        var existingHeader = WriteVersion2Metadata(bin, "BASE01");
        File.WriteAllBytes(Path.Combine(bin, "$RBASE01"), new byte[50]);
        const string volumeGuid = "Vol{GUID-CACHE-TEST-3}";
        var initialUsage = 50 + existingHeader.Length;

        var batch = new FastRecycleBin.Batch();
        var source = Path.Combine(_root, "added.txt");
        File.WriteAllBytes(source, new byte[40]);
        var deletedAt = DateTime.UtcNow;
        var plan = new FastRecyclePlan(
            source, bin, "ADD001", 40, 10 * 1024 * 1024, false, deletedAt, volumeGuid);

        Assert.Equal(FastRecycleOutcome.Recycled,
            FastRecycleBin.TryRecycleCore(plan, batch: batch));
        var newMetadata = FastRecycleBin.BuildMetadataHeader(40, deletedAt, source);

        var next = new FastRecycleBin.Batch().GetBin(bin, default, volumeGuid);
        Assert.True(next.Eligible);
        Assert.Equal(2, next.MetadataCount);
        Assert.Equal(initialUsage + 40 + newMetadata.Length, next.Usage);
        Assert.Equal(1, FastRecycleBin.BinCacheHits);
        Assert.Equal(1, FastRecycleBin.BinCacheMisses);
    }

    [Fact]
    public void BinCache_QuotaShortfallStillFallsBackConservatively()
    {
        var bin = Path.Combine(_root, "bin");
        Directory.CreateDirectory(bin);
        var header = WriteVersion2Metadata(bin, "QUOT01");
        File.WriteAllBytes(Path.Combine(bin, "$RQUOT01"), new byte[100]);
        const string volumeGuid = "Vol{GUID-CACHE-TEST-4}";
        var usage = 100 + header.Length;
        // 先建立缓存快照。
        var cached = new FastRecycleBin.Batch().GetBin(bin, default, volumeGuid);
        Assert.Equal(usage, cached.Usage);

        var source = Path.Combine(_root, "too-big.txt");
        File.WriteAllBytes(source, new byte[60]);
        // 剩余配额只有 10 字节，条目 60 字节必须在搬移前拒绝。
        var plan = new FastRecyclePlan(
            source, bin, "OVER01", 60, usage + 10, false, DateTime.UtcNow, volumeGuid);
        var batch = new FastRecycleBin.Batch();
        Assert.Equal(FastRecycleOutcome.NotEligible,
            FastRecycleBin.TryRecycleCore(plan, batch: batch));

        Assert.True(File.Exists(source));
        Assert.False(File.Exists(Path.Combine(bin, "$IOVER01")));
        Assert.False(File.Exists(Path.Combine(bin, "$ROVER01")));
        Assert.Equal(1, FastRecycleBin.BinCacheHits);
    }

    [Fact]
    public void BinCache_DefaultsToSixtySecondTtl()
    {
        Assert.Equal(TimeSpan.FromSeconds(60), FastRecycleBin.BinCacheTtl);
    }

    [Fact]
    public async Task RecycleBatchAsyncWithCanceledTokenLeavesSourcesUntouched()
    {
        var source = Path.Combine(_root, "cancel-batch.txt");
        File.WriteAllText(source, "keep");
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => FastRecycleBin.RecycleBatchAsync([source], cts.Token));

        Assert.True(File.Exists(source));
    }

    [Fact]
    public async Task TryRecycleAsyncWithCanceledTokenLeavesSourceUntouched()
    {
        var source = Path.Combine(_root, "cancel.txt");
        File.WriteAllText(source, "keep");
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => FastRecycleBin.TryRecycleAsync(source, cts.Token));

        Assert.True(File.Exists(source));
        Assert.Equal("keep", File.ReadAllText(source));
    }

    [Fact]
    public async Task TryRecycleCoreWithCanceledTokenThrowsBeforeWritingMetadata()
    {
        var bin = Path.Combine(_root, "bin");
        Directory.CreateDirectory(bin);
        var source = Path.Combine(_root, "cancel-core.txt");
        File.WriteAllText(source, "keep");

        var plan = new FastRecyclePlan(
            source, bin, "CANC01", 4, 1024 * 1024, false, DateTime.UtcNow);
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => Task.Run(() => FastRecycleBin.TryRecycleCore(
                plan, cancellationToken: cts.Token)));

        Assert.True(File.Exists(source));
        Assert.Empty(Directory.EnumerateFileSystemEntries(bin));
    }
}
