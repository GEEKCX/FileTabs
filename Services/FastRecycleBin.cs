using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Enumeration;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using Microsoft.Win32;

namespace FileTabs;

/// <summary>
/// 一次快速回收的尝试结果，决定调用方是否还需要回退到 IFileOperation：
/// - Recycled：已搬进回收站并写好 $I，调用方跳过该项；
/// - NotEligible：任何前置条件不满足或搬移/写 $I 失败，原文件/目录仍在原位。
/// </summary>
internal enum FastRecycleOutcome
{
    NotEligible,
    Recycled,
}

/// <summary>一次快速回收所需的全部已校验参数；抽成记录便于单测。</summary>
internal sealed record FastRecyclePlan(
    string SourcePath,
    string RecycleRoot,
    string Suffix,
    long ItemSize,
    long QuotaBytes,
    bool IsDirectory,
    DateTime DeletedAtUtc,
    string? VolumeGuid = null);

/// <summary>
/// 本地固定 NTFS 卷的快速回收站。Explorer 的 IFileOperation 会走一遍完整
/// 的 shell 进度/撤销栈，单个大目录删除时 UI 线程还要等 shell 建 COM 对象；
/// 这里直接在同一卷内 MoveFileExW 成 $R&lt;6 位随机名&gt;，再写 Version 2 的
/// 二进制 $I 元数据，最后 SHChangeNotify 通知 shell 刷新。
///
/// 首版只做保守快路径：任何检查不确定、回收站满/策略禁用、$I 版本不是 2、
/// 目标路径是联接/符号链接、或任何异常，都静默返回 false，调用方继续走
/// 现有 IFileOperation——不会永久删除旧回收站文件，也不会自己淘汰旧条目。
/// </summary>
public static class FastRecycleBin
{
    private const long Version2 = 2;
    // 检查现有 $I 文件时的上限：超过就不再逐个子项确认，直接回退。
    private const int MaxMetadataFilesToCheck = 10000;
    private const int MaxRenameAttempts = 16;
    private const uint MoveFileWriteThrough = 0x00000008;
    private const uint ShcneDelete = 0x00000004;
    private const uint ShcneUpdateDir = 0x00001000;
    private const uint ShcnfPathW = 0x0005;
    private const string RandomAlphabet = "0123456789ABCDEFGHIJKLMNOPQRSTUVWXYZ";
    private const int RandomSuffixLength = 6;

    // 回收站快照按卷 GUID 缓存：占用字节数、$I* 计数与 Version 2 校验结果。
    // 命中前只校验 $Recycle.Bin\<SID> 目录的 LastWriteTimeUtc；外部增删会改变
    // 目录时间从而触发重扫，本进程回收成功则增量记账并刷新快照时间。
    private static readonly object BinCacheGate = new();
    private static readonly Dictionary<string, BinCacheEntry> BinCache =
        new(StringComparer.OrdinalIgnoreCase);
    private static long _binCacheHits;
    private static long _binCacheMisses;

    /// <summary>回收站快照的缓存有效期，默认 60 秒。</summary>
    internal static TimeSpan BinCacheTtl { get; set; } = TimeSpan.FromSeconds(60);

    internal static long BinCacheHits
    {
        get { lock (BinCacheGate) return _binCacheHits; }
    }

    internal static long BinCacheMisses
    {
        get { lock (BinCacheGate) return _binCacheMisses; }
    }

    internal static void ResetCacheForTests()
    {
        lock (BinCacheGate)
        {
            BinCache.Clear();
            _binCacheHits = 0;
            _binCacheMisses = 0;
        }
    }

    private sealed class BinCacheEntry
    {
        public required string RecycleRoot { get; init; }
        public bool Eligible { get; init; }
        public long Usage { get; set; }
        public int MetadataCount { get; set; }
        public DateTime DirectoryLastWriteUtc { get; set; }
        public long Timestamp { get; set; }
    }

    /// <summary>
    /// 在后台线程尝试直接移入回收站：目录大小统计、回收站配额检查和现有
    /// $I 扫描都是递归 I/O，不能放在 UI 线程上跑。取消时抛出
    /// <see cref="OperationCanceledException"/>，此时不会动任何文件。
    /// </summary>
    public static Task<bool> TryRecycleAsync(
        string path, CancellationToken cancellationToken = default)
        => Task.Run(() => TryRecycle(path, cancellationToken), cancellationToken);

    /// <summary>
    /// 尝试直接移入回收站。只返回 true 表示“已完整搬入并写好元数据”；
    /// 其余情况都返回 false，调用方必须继续走 IFileOperation。除取消外
    /// 本方法不会抛异常（包括 OOM/COM/IO），以免删除路径被一个优化选项带崩。
    /// </summary>
    public static bool TryRecycle(string path, CancellationToken cancellationToken = default)
    {
        var batch = new Batch();
        try
        {
            return TryRecycle(path, batch, cancellationToken);
        }
        finally
        {
            batch.Complete();
        }
    }

    /// <summary>
    /// 在一个后台任务里依次回收整批条目，返回仍需交给 shell 的项。
    /// 卷信息、配额、已有 $I 校验和回收站占用每个卷只查一次。
    /// </summary>
    public static Task<List<string>> RecycleBatchAsync(
        IReadOnlyList<string> paths, CancellationToken cancellationToken = default)
        => Task.Run(() =>
        {
            var batch = new Batch();
            var remaining = new List<string>();
            try
            {
                foreach (var path in paths)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (TryRecycle(path, batch, cancellationToken)) continue;
                    // 写 $I 或搬移失败时源仍在原位，可以安全回退 shell。
                    if (File.Exists(path) || Directory.Exists(path)) remaining.Add(path);
                }
            }
            finally
            {
                batch.Complete();
            }
            return remaining;
        }, cancellationToken);

    /// <summary>
    /// 一次删除操作内共享的回收站状态。逐项重扫全部 $I 和回收站占用是
    /// O(N²)；这里首次校验后在内存里累加本批写入的量。只在单个线程上使用。
    /// </summary>
    internal sealed class Batch
    {
        internal sealed class BinState
        {
            public bool Eligible;
            public long Usage;
            public int MetadataCount;
        }

        internal sealed record Volume(string RecycleRoot, long QuotaBytes, string Guid);

        private readonly Dictionary<string, BinState> _bins = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, Volume?> _volumes = new(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> _touched = new(StringComparer.OrdinalIgnoreCase);

        internal Volume? GetVolume(string root)
        {
            if (!_volumes.TryGetValue(root, out var volume))
            {
                volume = ResolveVolume(root);
                _volumes[root] = volume;
            }
            return volume;
        }

        internal BinState GetBin(
            string recycleRoot, CancellationToken cancellationToken, string? volumeGuid = null)
        {
            if (_bins.TryGetValue(recycleRoot, out var state)) return state;
            state = AcquireBinState(recycleRoot, cancellationToken, volumeGuid);
            _bins[recycleRoot] = state;
            return state;
        }

        internal void Record(FastRecyclePlan plan, int metadataBytes)
        {
            if (_bins.TryGetValue(plan.RecycleRoot, out var state))
            {
                state.Usage += plan.ItemSize + metadataBytes;
                state.MetadataCount++;
            }
            RecordInCache(plan, metadataBytes);
            _touched.Add(plan.RecycleRoot);
        }

        /// <summary>整批结束后各通知一次：回收站目录刷新与读取缓存失效。</summary>
        internal void Complete()
        {
            if (_touched.Count == 0) return;
            foreach (var recycleRoot in _touched) NotifyRecycleBinChanged(recycleRoot);
            _touched.Clear();
            ShellFileOperations.InvalidateReadCaches();
        }
    }

    private static Batch.BinState AcquireBinState(
        string recycleRoot, CancellationToken cancellationToken, string? volumeGuid)
    {
        if (!Directory.Exists(recycleRoot)) return new Batch.BinState();
        var canonical = NormalizeRecycleRoot(recycleRoot);
        var key = BinCacheKey(canonical, volumeGuid);
        DateTime stamp;
        try
        {
            stamp = Directory.GetLastWriteTimeUtc(recycleRoot);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException
            or System.Security.SecurityException)
        {
            return new Batch.BinState();
        }

        var ttl = BinCacheTtl;
        lock (BinCacheGate)
        {
            if (ttl > TimeSpan.Zero
                && BinCache.TryGetValue(key, out var entry)
                && string.Equals(entry.RecycleRoot, canonical, StringComparison.OrdinalIgnoreCase)
                && entry.DirectoryLastWriteUtc == stamp
                && Stopwatch.GetElapsedTime(entry.Timestamp) < ttl)
            {
                _binCacheHits++;
                return new Batch.BinState
                {
                    Eligible = entry.Eligible,
                    Usage = entry.Usage,
                    MetadataCount = entry.MetadataCount,
                };
            }
            _binCacheMisses++;
            BinCache.Remove(key);
        }

        // 慢路径：完整检查 Version 2 $I* 与递归占用，仅目录未变时写缓存。
        var state = new Batch.BinState();
        if (!ExistingMetadataIsVersion2(recycleRoot, cancellationToken, out var count))
        {
            return state;
        }
        try
        {
            state.Usage = GetRecycleBinUsage(recycleRoot, cancellationToken);
            state.MetadataCount = count;
            state.Eligible = state.Usage >= 0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException
            or System.Security.SecurityException)
        {
            return new Batch.BinState();
        }
        if (!state.Eligible) return state;

        DateTime after;
        try
        {
            after = Directory.GetLastWriteTimeUtc(recycleRoot);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException
            or System.Security.SecurityException)
        {
            return new Batch.BinState();
        }
        // 扫描期间外部改动过目录：快照不可信，不缓存并保守回退系统引擎。
        if (after != stamp) return new Batch.BinState();

        lock (BinCacheGate)
        {
            BinCache[key] = new BinCacheEntry
            {
                RecycleRoot = canonical,
                Eligible = true,
                Usage = state.Usage,
                MetadataCount = state.MetadataCount,
                DirectoryLastWriteUtc = stamp,
                Timestamp = Stopwatch.GetTimestamp(),
            };
        }
        return state;
    }

    /// <summary>本进程成功回收后更新共享快照，下次批量删除可直接命中。</summary>
    private static void RecordInCache(FastRecyclePlan plan, int metadataBytes)
    {
        if (!Directory.Exists(plan.RecycleRoot)) return;
        var canonical = NormalizeRecycleRoot(plan.RecycleRoot);
        var key = BinCacheKey(canonical, plan.VolumeGuid);
        DateTime stamp;
        try
        {
            stamp = Directory.GetLastWriteTimeUtc(plan.RecycleRoot);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException
            or System.Security.SecurityException)
        {
            return;
        }
        lock (BinCacheGate)
        {
            if (!BinCache.TryGetValue(key, out var entry)
                || !string.Equals(entry.RecycleRoot, canonical, StringComparison.OrdinalIgnoreCase))
            {
                return;
            }
            entry.Usage += plan.ItemSize + metadataBytes;
            entry.MetadataCount++;
            entry.DirectoryLastWriteUtc = stamp;
            entry.Timestamp = Stopwatch.GetTimestamp();
        }
    }

    private static string BinCacheKey(string canonicalRecycleRoot, string? volumeGuid)
        => string.IsNullOrWhiteSpace(volumeGuid)
            ? "path:" + canonicalRecycleRoot
            : "vol:" + volumeGuid;

    private static string NormalizeRecycleRoot(string recycleRoot)
    {
        try
        {
            return Path.GetFullPath(recycleRoot)
                .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException
            or PathTooLongException or System.Security.SecurityException)
        {
            return recycleRoot.TrimEnd(
                Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        }
    }

    private static bool TryRecycle(string path, Batch batch, CancellationToken cancellationToken)
    {
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!TryBuildPlan(path, batch, cancellationToken, out var plan)) return false;
            var outcome = TryRecycleCore(
                plan,
                notify: () => NotifyDeleted(plan.SourcePath),
                cancellationToken: cancellationToken,
                batch: batch);
            return outcome == FastRecycleOutcome.Recycled;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception)
        {
            return false;
        }
    }

    /// <summary>
    /// 严格校验并生成计划：必须是本地固定 NTFS 卷、非重解析点、用户 SID
    /// 回收站目录已存在、BitBucket 未禁用且未超配额、现有 $I 全是 Version 2。
    /// </summary>
    private static bool TryBuildPlan(
        string path, Batch batch, CancellationToken cancellationToken, out FastRecyclePlan plan)
    {
        plan = null!;
        if (string.IsNullOrWhiteSpace(path)) return false;
        cancellationToken.ThrowIfCancellationRequested();

        string fullPath;
        try
        {
            fullPath = Path.GetFullPath(path);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException
            or PathTooLongException or System.Security.SecurityException)
        {
            return false;
        }

        var root = Path.GetPathRoot(fullPath);
        if (string.IsNullOrEmpty(root)) return false;
        // 盘符根目录本身不能删除，Explorer 也会禁用回收站删除。
        if (string.Equals(
                fullPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar),
                root.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar),
                StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        FileAttributes attributes;
        try
        {
            attributes = File.GetAttributes(fullPath);
            if ((attributes & FileAttributes.ReparsePoint) != 0) return false;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException
            or ArgumentException or System.Security.SecurityException)
        {
            return false;
        }
        var isDirectory = (attributes & FileAttributes.Directory) != 0;

        if (batch.GetVolume(root) is not { } volume) return false;
        var (recycleRoot, quotaBytes, volumeGuid) = volume;

        // 现有 $I 必须是 Version 2，否则本版不理解旧格式元数据，回退 shell。
        var bin = batch.GetBin(recycleRoot, cancellationToken, volumeGuid);
        if (!bin.Eligible) return false;

        long itemSize;
        try
        {
            itemSize = isDirectory
                ? GetItemSize(fullPath, cancellationToken)
                : new FileInfo(fullPath).Length;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException
            or System.Security.SecurityException)
        {
            return false;
        }
        var usage = bin.Usage;
        if (itemSize < 0 || itemSize > quotaBytes) return false;
        if (usage < 0 || usage > quotaBytes || itemSize > quotaBytes - usage) return false;

        cancellationToken.ThrowIfCancellationRequested();
        var suffix = NewSuffix(recycleRoot);
        if (suffix is null) return false;

        plan = new FastRecyclePlan(
            fullPath,
            recycleRoot,
            suffix,
            itemSize,
            quotaBytes,
            isDirectory,
            DateTime.UtcNow,
            volumeGuid);
        return true;
    }

    private static Batch.Volume? ResolveVolume(string root)
    {
        DriveInfo drive;
        try
        {
            drive = new DriveInfo(root);
            if (drive.DriveType != DriveType.Fixed) return null;
            if (!string.Equals(drive.DriveFormat, "NTFS", StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException
            or ArgumentException or System.Security.SecurityException)
        {
            return null;
        }

        string? sid;
        try
        {
            sid = WindowsIdentity.GetCurrent().User?.Value;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException
            or System.Security.SecurityException or PlatformNotSupportedException)
        {
            return null;
        }
        if (string.IsNullOrWhiteSpace(sid)) return null;

        var recycleRoot = Path.Combine(root, "$Recycle.Bin", sid);
        if (!Directory.Exists(recycleRoot)) return null;

        return TryGetQuota(drive, root, out var quotaBytes, out var volumeGuid)
            ? new Batch.Volume(recycleRoot, quotaBytes, volumeGuid)
            : null;
    }

    /// <summary>
    /// BitBucket 策略：NukeOnDelete=1 表示“直接永久删除”，不能走快速回收；
    /// MaxCapacity 以 MB 记录配额，缺失时使用 Windows 默认的卷容量 5%。
    /// 读取失败、值为 0（含义不确定）、或没有 NTFS 卷 GUID 都回退。
    /// </summary>
    private static bool TryGetQuota(
        DriveInfo drive, string root, out long quotaBytes, out string volumeGuid)
    {
        quotaBytes = 0;
        volumeGuid = "";
        try
        {
            var volume = GetVolumeGuid(root);
            if (volume is null) return false;
            volumeGuid = volume;
            using var key = Registry.CurrentUser.OpenSubKey(
                $@"Software\Microsoft\Windows\CurrentVersion\Explorer\BitBucket\Volume\{volume}");
            if (key?.GetValue("NukeOnDelete") is int nuke && nuke != 0) return false;

            long maxCapacityMb;
            if (key?.GetValue("MaxCapacity") is int configured)
            {
                // 0 的语义不明确（禁用/未配置/无上限），不猜，直接回退。
                if (configured <= 0) return false;
                maxCapacityMb = configured;
            }
            else
            {
                // Windows 未配置时默认使用卷容量的 5%。
                var total = drive.TotalSize;
                if (total <= 0) return false;
                quotaBytes = (long)(total * 0.05);
                return quotaBytes > 0;
            }

            quotaBytes = maxCapacityMb * 1024 * 1024;
            return quotaBytes > 0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException
            or ArgumentException or System.Security.SecurityException
            or System.Security.Cryptography.CryptographicException)
        {
            return false;
        }
    }

    private static string? GetVolumeGuid(string root)
    {
        try
        {
            var buffer = new StringBuilder(260);
            if (!GetVolumeNameForVolumeMountPoint(root, buffer, buffer.Capacity)) return null;
            var volume = buffer.ToString().TrimEnd(Path.DirectorySeparatorChar);
            if (volume.StartsWith(@"\\?\", StringComparison.Ordinal)) volume = volume[4..];
            return string.IsNullOrWhiteSpace(volume) ? null : volume;
        }
        catch (Exception ex) when (ex is ArgumentException or IOException
            or System.Security.SecurityException)
        {
            return null;
        }
    }

    /// <summary>现有 $I 文件头 8 字节必须都是 Version 2；读不到也视为不确定。</summary>
    internal static bool ExistingMetadataIsVersion2(
        string recycleRoot, CancellationToken cancellationToken = default)
        => ExistingMetadataIsVersion2(recycleRoot, cancellationToken, out _);

    private static bool ExistingMetadataIsVersion2(
        string recycleRoot, CancellationToken cancellationToken, out int checkedCount)
    {
        checkedCount = 0;
        try
        {
            foreach (var file in Directory.EnumerateFiles(
                recycleRoot, "$I*", SearchOption.TopDirectoryOnly))
            {
                if ((++checkedCount & 0xFF) == 0) cancellationToken.ThrowIfCancellationRequested();
                if (checkedCount > MaxMetadataFilesToCheck) return false;
                if (!IsVersion2Header(file)) return false;
            }
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException
            or System.Security.SecurityException)
        {
            return false;
        }
    }

    internal static bool IsVersion2Header(string metadataPath)
    {
        try
        {
            using var stream = new FileStream(
                metadataPath, FileMode.Open, FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete, 8, FileOptions.SequentialScan);
            Span<byte> version = stackalloc byte[8];
            if (stream.Read(version) != version.Length) return false;
            return BitConverter.ToInt64(version) == Version2;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException
            or System.Security.SecurityException)
        {
            return false;
        }
    }

    internal static bool IsVersion2Header(ReadOnlySpan<byte> header)
        => header.Length >= 8 && BitConverter.ToInt64(header) == Version2;

    /// <summary>
    /// Version 2 的 $I 元数据：8 字节版本、8 字节原始大小（目录记 0）、
    /// 8 字节删除时间 FILETIME、4 字节 UTF-16 路径字符数（含结尾 NUL）、
    /// 再跟 UTF-16LE 原始路径 + NUL。
    /// </summary>
    internal static byte[] BuildMetadataHeader(
        long size, DateTime deletedAtUtc, string originalPath)
    {
        if (string.IsNullOrEmpty(originalPath)) throw new ArgumentException(nameof(originalPath));
        var pathBytes = Encoding.Unicode.GetBytes(originalPath + "\0");
        var header = new byte[8 + 8 + 8 + 4 + pathBytes.Length];
        BitConverter.TryWriteBytes(header.AsSpan(0, 8), Version2);
        BitConverter.TryWriteBytes(header.AsSpan(8, 8), size);
        BitConverter.TryWriteBytes(header.AsSpan(16, 8), deletedAtUtc.ToFileTimeUtc());
        BitConverter.TryWriteBytes(header.AsSpan(24, 4), (uint)(originalPath.Length + 1));
        pathBytes.CopyTo(header.AsSpan(28));
        return header;
    }

    /// <summary>
    /// 核心搬移/写元数据逻辑，独立于卷/SID/策略检查，便于单测用临时目录
    /// 模拟目录移动、写失败回退和配额拒绝。测试传入的 recycleRoot 必须
    /// 永远是临时目录。取消只在任何文件被改动之前生效。
    /// </summary>
    internal static FastRecycleOutcome TryRecycleCore(
        FastRecyclePlan plan,
        Action<string, byte[]>? writeMetadata = null,
        Action? notify = null,
        Func<string, string, bool>? move = null,
        CancellationToken cancellationToken = default,
        Batch? batch = null)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var moveItem = move ?? Move;
        if (!Directory.Exists(plan.RecycleRoot)) return FastRecycleOutcome.NotEligible;
        if (!PathExists(plan.SourcePath))
        {
            return FastRecycleOutcome.NotEligible;
        }
        if (plan.QuotaBytes <= 0 || plan.ItemSize < 0) return FastRecycleOutcome.NotEligible;

        var bin = (batch ?? new Batch()).GetBin(
            plan.RecycleRoot, cancellationToken, plan.VolumeGuid);
        if (!bin.Eligible || bin.MetadataCount > MaxMetadataFilesToCheck)
        {
            return FastRecycleOutcome.NotEligible;
        }

        var usage = bin.Usage;
        if (usage < 0 || usage > plan.QuotaBytes || plan.ItemSize > plan.QuotaBytes - usage)
        {
            return FastRecycleOutcome.NotEligible;
        }
        // 校验阶段可能跑很久（配额统计），落盘前再确认一次没有取消。
        cancellationToken.ThrowIfCancellationRequested();

        var rPath = Path.Combine(plan.RecycleRoot, "$R" + plan.Suffix);
        var iPath = Path.Combine(plan.RecycleRoot, "$I" + plan.Suffix);
        if (PathExists(rPath) || PathExists(iPath)) return FastRecycleOutcome.NotEligible;

        byte[] metadata;
        try
        {
            // 目录的大小字段按 Explorer 约定记 0；配额仍用真实递归大小。
            metadata = BuildMetadataHeader(
                plan.IsDirectory ? 0 : plan.ItemSize,
                plan.DeletedAtUtc,
                plan.SourcePath);
        }
        catch (Exception)
        {
            return FastRecycleOutcome.NotEligible;
        }

        // 先写 $I 再搬 $R：写失败时源文件还在原位，删掉半成品 $I 直接回退。
        // 旧顺序（先搬后写）在写失败且搬回也失败时会留下无主 $R——回收站里
        // 看不到、也无法还原，等于静默丢文件。新顺序两步之间崩溃最多留下
        // 一个无主 $I（壳会忽略/清理），源数据不会丢。
        try
        {
            (writeMetadata ?? WriteAllBytes)(iPath, metadata);
            // 文件写入器可以返回而没写任何内容（例如注入的假实现），
            // 这种情况不能把回收站条目标记为完整。
            if (!File.Exists(iPath)) throw new IOException("$I metadata was not written");
        }
        catch (Exception)
        {
            TryDeleteFile(iPath);
            return FastRecycleOutcome.NotEligible;
        }

        if (!moveItem(plan.SourcePath, rPath))
        {
            TryDeleteFile(iPath);
            return FastRecycleOutcome.NotEligible;
        }

        batch?.Record(plan, metadata.Length);

        try
        {
            notify?.Invoke();
        }
        catch (Exception)
        {
            // 通知失败不影响已经写入的回收站条目，下一次 shell 刷新会补上。
        }
        return FastRecycleOutcome.Recycled;
    }

    /// <summary>只统计本地条目；联接/符号链接不计入也不递归。</summary>
    private static long GetRecycleBinUsage(
        string recycleRoot, CancellationToken cancellationToken = default)
    {
        var options = new EnumerationOptions
        {
            RecurseSubdirectories = true,
            IgnoreInaccessible = false,
            AttributesToSkip = FileAttributes.ReparsePoint,
        };
        var enumerable = new FileSystemEnumerable<long>(
            recycleRoot,
            static (ref FileSystemEntry entry) => entry.Length,
            options)
        {
            ShouldIncludePredicate = static (ref FileSystemEntry entry) => !entry.IsDirectory,
            ShouldRecursePredicate = static (ref FileSystemEntry entry)
                => (entry.Attributes & FileAttributes.ReparsePoint) == 0,
        };
        long total = 0;
        var seen = 0;
        foreach (var length in enumerable)
        {
            if ((++seen & 0x3FF) == 0) cancellationToken.ThrowIfCancellationRequested();
            total += length;
        }
        return total;
    }

    private static long GetItemSize(string path, CancellationToken cancellationToken = default)
        => GetRecycleBinUsage(path, cancellationToken);

    private static bool PathExists(string path)
        => Path.Exists(path);

    private static string? NewSuffix(string recycleRoot)
    {
        for (var attempt = 0; attempt < MaxRenameAttempts; attempt++)
        {
            var suffix = RandomSuffix();
            if (!PathExists(Path.Combine(recycleRoot, "$R" + suffix))
                && !PathExists(Path.Combine(recycleRoot, "$I" + suffix)))
            {
                return suffix;
            }
        }
        return null;
    }

    private static string RandomSuffix()
    {
        Span<char> suffix = stackalloc char[RandomSuffixLength];
        for (var index = 0; index < suffix.Length; index++)
        {
            suffix[index] = RandomAlphabet[
                System.Security.Cryptography.RandomNumberGenerator.GetInt32(RandomAlphabet.Length)];
        }
        return new string(suffix);
    }

    private static void WriteAllBytes(string path, byte[] bytes)
        => File.WriteAllBytes(path, bytes);

    private static void TryDeleteFile(string path)
    {
        try
        {
            if (File.Exists(path)) File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // 尽力删除半截 $I；下次启动仍可通过版本检查把它当未知格式回退。
        }
    }

    private static bool Move(string source, string destination)
    {
        try
        {
            return MoveFileEx(source, destination, MoveFileWriteThrough);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException
            or System.Security.SecurityException)
        {
            return false;
        }
    }

    /// <summary>写入成功后通知 shell：原路径消失、回收站目录内容变化。</summary>
    internal static void NotifyShell(string originalPath, string recycleRoot)
    {
        NotifyDeleted(originalPath);
        NotifyRecycleBinChanged(recycleRoot);
    }

    private static void NotifyDeleted(string originalPath)
        => Notify(ShcneDelete, originalPath);

    private static void NotifyRecycleBinChanged(string recycleRoot)
        => Notify(ShcneUpdateDir, recycleRoot);

    private static void Notify(uint eventId, string path)
    {
        try
        {
            SHChangeNotify(eventId, ShcnfPathW, path, IntPtr.Zero);
        }
        catch (Exception ex) when (ex is ArgumentException or System.Security.SecurityException)
        {
            // 通知只是让已打开的窗口尽快刷新，失败不影响回收站数据。
        }
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool MoveFileEx(string existingFileName, string? newFileName, uint flags);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool GetVolumeNameForVolumeMountPoint(
        string volumeMountPoint, StringBuilder volumeName, int bufferLength);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern void SHChangeNotify(
        uint eventId, uint flags, string item1, IntPtr item2);
}
