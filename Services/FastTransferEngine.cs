using System.Collections.Concurrent;
using System.IO;
using System.IO.Enumeration;
using System.Runtime.InteropServices;
using System.Threading.Channels;

namespace FileTabs;

/// <summary>一次传输的进度与控制。工作线程写计数，界面定时读取。</summary>
internal sealed class FastTransferJob
{
    private readonly object _gate = new();
    private readonly IntPtr _cancelFlag = Marshal.AllocHGlobal(sizeof(int));
    private bool _released;
    private volatile bool _paused;
    private volatile bool _cancelled;
    private volatile int _phase;
    private long _bytes;
    private long _work;
    private int _items;

    internal FastTransferJob(FastTransferKind kind, string destination)
    {
        Kind = kind;
        Destination = destination;
        Marshal.WriteInt32(_cancelFlag, 0);
    }

    internal FastTransferKind Kind { get; }
    internal string Destination { get; }
    internal IntPtr CancelFlag => _cancelFlag;
    internal FastTransferPhase Phase { get => (FastTransferPhase)_phase; set => _phase = (int)value; }
    internal bool IsPaused => _paused;
    internal bool IsCancelled => _cancelled;
    internal int TotalItems { get; set; }
    internal long TotalWork { get; set; }
    internal long DoneBytes => Interlocked.Read(ref _bytes);
    internal long DoneWork => Interlocked.Read(ref _work) + Interlocked.Read(ref _bytes);
    internal int DoneItems => Volatile.Read(ref _items);

    internal void AddBytes(long delta) => Interlocked.Add(ref _bytes, delta);

    internal void CompleteItem(long bytes)
    {
        Interlocked.Add(ref _bytes, bytes);
        Interlocked.Add(ref _work, FastTransferLogic.ItemWork);
        Interlocked.Increment(ref _items);
    }

    internal void SetPaused(bool paused)
    {
        lock (_gate)
        {
            _paused = paused && !_cancelled;
            Monitor.PulseAll(_gate);
        }
    }

    internal void Cancel()
    {
        lock (_gate)
        {
            _cancelled = true;
            _paused = false;
            if (!_released) Marshal.WriteInt32(_cancelFlag, 1);
            Monitor.PulseAll(_gate);
        }
    }

    /// <summary>暂停时阻塞；返回 false 表示已取消。</summary>
    internal bool WaitWhilePaused()
    {
        if (_paused)
        {
            lock (_gate)
            {
                while (_paused && !_cancelled) Monitor.Wait(_gate);
            }
        }
        return !_cancelled;
    }

    /// <summary>所有工作线程结束后调用。</summary>
    internal void Release()
    {
        lock (_gate)
        {
            if (_released) return;
            _released = true;
            Marshal.FreeHGlobal(_cancelFlag);
        }
    }
}

internal sealed class FastTransferOptions
{
    internal static readonly FastTransferOptions Default = new();

    internal int MinItems { get; init; } = FastTransferLogic.MinItems;
    internal Func<string, FastVolume?> ProbeVolume { get; init; } = FastTransferNative.ProbeVolume;
    internal Func<string, long> FreeSpace { get; init; } = FastTransferNative.FreeSpace;
    internal int? Threads { get; init; }
    internal bool CheckSystemFolders { get; init; } = true;
    /// <summary>测试用：在写入每个文件前调用，返回 false 模拟写入失败。</summary>
    internal Func<string, bool>? BeforeWrite { get; init; }
    /// <summary>测试用：覆盖单次复制的 HRESULT；返回 null 走真实复制。</summary>
    internal Func<string, string, int?>? CopyHook { get; init; }
    /// <summary>测试用：流水线阶段事件（scan / mkdir / copy）。</summary>
    internal Action<string>? PipelineEvent { get; init; }
}

internal sealed class FastTransferItem
{
    internal required string Source { get; init; }
    internal required string Target { get; init; }
    internal required FastFileInfo Info { get; init; }
    internal required int Top { get; init; }
    internal FastTransferItem? Parent { get; init; }
    internal FastVolume? Volume { get; init; }
    internal volatile bool Done;
    internal volatile bool Skipped;
    internal volatile bool Scanned;
    internal List<FastTransferItem>? PendingFiles;
}

internal sealed class FastTransferPlan
{
    internal required FastTransferKind Kind { get; init; }
    internal required string Destination { get; init; }
    internal required List<FastTransferItem> Tops { get; init; }
    /// <summary>父目录一定排在子目录前面。</summary>
    internal List<FastTransferItem> Folders { get; } = [];
    internal List<List<FastTransferItem>> FileGroups { get; } = [];
    internal int FileCount { get; set; }
    internal long TotalBytes { get; set; }
    internal int Threads { get; set; } = 1;
    internal bool SequentialOrder { get; set; }
    internal FastVolume? TargetVolume { get; set; }
    internal FastDiskKind SlowestDisk { get; set; }
    internal bool AdaptiveNvme { get; set; }
    internal long FreeBytes { get; set; }
    internal long InitialSpace { get; set; }
    /// <summary>跨盘移动也需要走文件树复制路径，再删源。</summary>
    internal bool UseCopyPath { get; set; }
    /// <summary>计划阶段就发现重名的项，统一交回系统引擎处理。</summary>
    internal List<FastTransferLeftover> Leftovers { get; } = [];
    internal int ItemCount => UseCopyPath ? Folders.Count + FileCount : Tops.Count;
}

internal sealed record FastTransferLeftover(string Source, string Destination);

internal sealed class FastTransferResult
{
    /// <summary>一个都没写成，整批交回系统。</summary>
    internal bool Aborted { get; set; }
    internal bool Cancelled { get; set; }
    internal int Completed { get; set; }
    internal List<FastTransferLeftover> Leftovers { get; } = [];
    /// <summary>确实由本次传输创建或移入的顶层项。</summary>
    internal List<FastTransferItem> Written { get; } = [];
    internal HashSet<int> PartialTops { get; } = [];
}

/// <summary>
/// 快速传输引擎。计划阶段确认顶层准入后，复制走扫描 / 建目录 / CopyFile2
/// 三段 Channel 流水线：父目录建好即派发文件。同卷移动仍逐个 MoveFileExW。
/// 扫描发现特殊文件或空间不足时回滚本批写入并整批交回系统。
/// </summary>
internal static class FastTransferEngine
{
    private const int EarlyAbortFailures = 8;
    private const int DiskFull = unchecked((int)0x80070070);
    private const int HandleDiskFull = unchecked((int)0x80070027);
    private const int BulkLookup = 16;

    private static readonly EnumerationOptions ListOptions = new()
    {
        RecurseSubdirectories = false,
        IgnoreInaccessible = false,
        AttributesToSkip = 0,
        ReturnSpecialDirectories = false,
        BufferSize = 64 * 1024,
    };

    private readonly record struct Entry(string Name, FastFileInfo Info);

    private static List<Entry> List(string folder)
    {
        var entries = new List<Entry>();
        var enumerable = new FileSystemEnumerable<Entry>(folder,
            static (ref FileSystemEntry e) => new Entry(e.FileName.ToString(), new FastFileInfo(
                (int)e.Attributes, e.IsDirectory ? 0 : e.Length,
                e.CreationTimeUtc.UtcTicks, e.LastWriteTimeUtc.UtcTicks)),
            ListOptions);
        foreach (var entry in enumerable) entries.Add(entry);
        return entries;
    }

    private static long ToFileTime(long utcTicks) => new DateTime(utcTicks, DateTimeKind.Utc).ToFileTimeUtc();

    private static FastFileInfo FromNative(FastFileInfo info) => info with
    {
        Size = info.IsDirectory ? 0 : info.Size,
        Created = info.Created > 0 ? DateTime.FromFileTimeUtc(info.Created).Ticks : 0,
        Modified = info.Modified > 0 ? DateTime.FromFileTimeUtc(info.Modified).Ticks : 0,
    };

    private sealed class Rejected(string reason) : Exception(reason);

    private static void Require(bool condition, string reason)
    {
        if (!condition) throw new Rejected(reason);
    }

    /// <summary>生成执行计划。返回 null 时整批交给系统，<paramref name="reason"/> 说明原因。</summary>
    internal static FastTransferPlan? TryPlan(
        FastTransferKind kind, IReadOnlyList<string> sources, string destination,
        FastTransferJob job, FastTransferOptions options, out string reason)
    {
        reason = "";
        try
        {
            return Plan(kind, sources, destination, job, options);
        }
        catch (Rejected rejected)
        {
            reason = rejected.Message;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            reason = $"{ex.GetType().Name}: {ex.Message}";
        }
        return null;
    }

    private static FastTransferPlan Plan(
        FastTransferKind kind, IReadOnlyList<string> sources, string destination,
        FastTransferJob job, FastTransferOptions options)
    {
        Require(sources.Count > 0, "empty");
        Require(FastTransferLogic.IsPlainPath(destination), "destination path");
        destination = FastTransferLogic.Normalize(destination);

        var customProbe = options.ProbeVolume.Method.DeclaringType != typeof(FastTransferNative);
        var volumes = new Dictionary<string, FastVolume>(StringComparer.OrdinalIgnoreCase);
        FastVolume VolumeOf(string path)
        {
            var key = customProbe ? path : char.ToUpperInvariant(path[0]).ToString();
            if (volumes.TryGetValue(key, out var known)) return known;
            var probed = options.ProbeVolume(path);
            Require(probed is not null, "unsupported disk");
            return volumes[key] = probed!;
        }

        var targetVolume = VolumeOf(destination);
        var checkedFolders = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        RequirePlainFolder(destination, checkedFolders);
        Require(FastTransferNative.TryResolve(destination, out var realDestination, out _), "destination unresolved");

        var cloudRoots = options.CheckSystemFolders ? FastTransferNative.CloudRoots() : [];
        var (guarded, knownFolders) = options.CheckSystemFolders
            ? FastTransferNative.SystemFolders()
            : (new List<string>(), new List<string>());
        void RequireOrdinary(string folder)
        {
            foreach (var root in cloudRoots) Require(!FastTransferLogic.IsSameOrInside(folder, root), "cloud folder");
            foreach (var root in guarded) Require(!FastTransferLogic.IsSameOrInside(folder, root), "system folder");
        }
        RequireOrdinary(realDestination);

        // 先按所在目录分组，同一目录的大量条目一次列出来。
        var paths = new List<(string Path, string Parent, string Name, FastVolume Volume)>(sources.Count);
        var perParent = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var sourceSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var anyCrossVolume = false;
        foreach (var raw in sources)
        {
            Require(FastTransferLogic.IsPlainPath(raw), "source path");
            var path = FastTransferLogic.Normalize(raw);
            var parent = Path.GetDirectoryName(path);
            Require(parent is not null, "drive root");
            var name = Path.GetFileName(path);
            Require(!FastTransferLogic.LooksLikeShortName(name), "short name");
            Require(sourceSet.Add(path), "duplicate");
            Require(!string.Equals(parent, destination, StringComparison.OrdinalIgnoreCase), "same folder");
            Require(!FastTransferLogic.IsSameOrInside(destination, path), "into itself");
            var volume = VolumeOf(path);
            if (kind == FastTransferKind.Move && volume.Guid != targetVolume.Guid)
            {
                anyCrossVolume = true;
            }
            perParent[parent!] = perParent.GetValueOrDefault(parent!) + 1;
            paths.Add((path, parent!, name, volume));
        }

        var listings = new Dictionary<string, Dictionary<string, FastFileInfo>>(StringComparer.OrdinalIgnoreCase);
        var realParents = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (parent, count) in perParent)
        {
            for (var up = parent; up is not null; up = Path.GetDirectoryName(up))
            {
                Require(!sourceSet.Contains(up), "nested sources");
            }
            RequirePlainFolder(parent, checkedFolders);
            Require(FastTransferNative.TryResolve(parent, out var realParent, out _), "source unresolved");
            Require(!string.Equals(realParent, realDestination, StringComparison.OrdinalIgnoreCase), "same folder");
            RequireOrdinary(realParent);
            realParents[parent] = realParent;
            if (count >= BulkLookup)
            {
                var listing = new Dictionary<string, FastFileInfo>(StringComparer.OrdinalIgnoreCase);
                foreach (var entry in List(parent)) Require(listing.TryAdd(entry.Name, entry.Info), "case-sensitive folder");
                listings[parent] = listing;
            }
        }

        var existing = sources.Count >= BulkLookup
            ? new HashSet<string>(List(destination).Select(entry => entry.Name), StringComparer.OrdinalIgnoreCase)
            : null;

        var plan = new FastTransferPlan
        {
            Kind = kind,
            Destination = destination,
            Tops = new(sources.Count),
            UseCopyPath = kind == FastTransferKind.Copy || anyCrossVolume,
        };
        var topFiles = new List<FastTransferItem>();
        long space = 0;
        var hasDirectory = false;
        long topBytes = 0;
        var targetNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (path, parent, name, volume) in paths)
        {
            FastFileInfo info;
            if (listings.TryGetValue(parent, out var listing))
            {
                Require(listing.TryGetValue(name, out info), "source missing");
            }
            else
            {
                Require(FastTransferNative.TryStat(path, out var raw), "source missing");
                info = FromNative(raw);
            }
            Require(!FastTransferLogic.HasRejectedAttributes(info.Attributes), "special attributes");
            if (info.IsDirectory) hasDirectory = true;
            else topBytes += info.Size;

            var target = Path.Combine(destination, name);
            var conflict = !targetNames.Add(name)
                || (existing is not null ? existing.Contains(name) : !FastTransferNative.IsMissing(target));
            if (conflict)
            {
                plan.Leftovers.Add(new(path, destination));
                continue;
            }

            foreach (var partner in FastTransferLogic.ConnectedNames(name, info.IsDirectory))
            {
                Require(FastTransferNative.IsMissing(Path.Combine(parent, partner)), "connected files");
            }

            if (info.IsDirectory)
            {
                var real = Path.Combine(realParents[parent], name);
                Require(!FastTransferLogic.IsSameOrInside(realDestination, real), "into itself");
                foreach (var root in cloudRoots) Require(!FastTransferLogic.IsSameOrInside(root, real), "cloud folder");
                foreach (var root in guarded) Require(!FastTransferLogic.IsSameOrInside(root, real), "system folder");
                if (kind == FastTransferKind.Move)
                {
                    foreach (var root in knownFolders) Require(!FastTransferLogic.IsSameOrInside(root, real), "known folder");
                }
            }

            var item = new FastTransferItem
            {
                Source = path, Target = target, Info = info, Top = plan.Tops.Count, Volume = volume,
            };
            plan.Tops.Add(item);
            if (!plan.UseCopyPath) continue;
            if (info.IsDirectory) plan.Folders.Add(item);
            else
            {
                topFiles.Add(item);
                plan.FileCount++;
                plan.TotalBytes += info.Size;
                space += FastTransferLogic.SpaceFor(info.Size);
            }
        }

        Require(hasDirectory || sources.Count >= options.MinItems
            || topBytes >= FastTransferLogic.MinBytes, "small batch");
        var slowest = volumes.Values.Min(volume => volume.Kind);
        plan.Threads = Math.Max(1,
            options.Threads ?? FastTransferLogic.ThreadsFor(slowest, Environment.ProcessorCount));
        plan.SequentialOrder = FastTransferLogic.SequentialOrder(slowest);
        plan.TargetVolume = targetVolume;
        plan.SlowestDisk = slowest;
        plan.AdaptiveNvme = options.Threads is null && slowest == FastDiskKind.Nvme;
        plan.InitialSpace = space;
        if (topFiles.Count > 0) plan.FileGroups.Add(topFiles);
        if (!plan.UseCopyPath) return plan;

        var free = options.FreeSpace(destination);
        Require(FastTransferLogic.HasRoom(space, free), "no space");
        plan.FreeBytes = free;
        return plan;
    }

    /// <summary>目录本身和所有上级都不能是链接或云端目录。</summary>
    private static void RequirePlainFolder(string folder, HashSet<string> seen)
    {
        for (var current = folder; current is { Length: > 3 }; current = Path.GetDirectoryName(current))
        {
            if (!seen.Add(current)) return;
            Require(FastTransferNative.TryStat(current, out var info) && info.IsDirectory, "folder missing");
            Require(!FastTransferLogic.HasRejectedAttributes(info.Attributes), "linked folder");
        }
    }

    internal static FastTransferResult Execute(FastTransferPlan plan, FastTransferJob job, FastTransferOptions options)
    {
        job.TotalItems = plan.ItemCount;
        job.TotalWork = plan.TotalBytes + plan.ItemCount * FastTransferLogic.ItemWork;
        job.Phase = FastTransferPhase.Running;
        var result = plan.UseCopyPath ? ExecuteCopy(plan, job, options) : ExecuteMove(plan, job, options);
        if (result.Written.Count == 0 && !result.Cancelled)
        {
            result.Aborted = true;
        }
        return result;
    }

    private static FastTransferResult ExecuteMove(FastTransferPlan plan, FastTransferJob job, FastTransferOptions options)
    {
        var result = new FastTransferResult();
        result.Leftovers.AddRange(plan.Leftovers);
        var failures = 0;
        foreach (var item in plan.Tops)
        {
            if (!job.WaitWhilePaused())
            {
                result.Cancelled = true;
                break;
            }
            if ((options.BeforeWrite?.Invoke(item.Source) ?? true) && FastTransferNative.Move(item.Source, item.Target))
            {
                item.Done = true;
                result.Completed++;
                result.Written.Add(item);
            }
            else
            {
                result.Leftovers.Add(new(item.Source, plan.Destination));
                if (result.Completed == 0 && ++failures >= EarlyAbortFailures) break;
            }
            job.CompleteItem(0);
        }
        return result;
    }

    private static FastTransferResult ExecuteCopy(FastTransferPlan plan, FastTransferJob job, FastTransferOptions options)
    {
        var crossMove = plan.Kind == FastTransferKind.Move;
        var result = new FastTransferResult();
        result.Leftovers.AddRange(plan.Leftovers);
        var failures = 0;
        var failedTops = new HashSet<int>();

        void Fail(FastTransferItem item)
        {
            item.Skipped = true;
            if (crossMove)
            {
                failedTops.Add(item.Top);
                result.PartialTops.Add(item.Top);
                return;
            }
            result.Leftovers.Add(new(item.Source, item.Parent?.Target ?? plan.Destination));
            if (item.Parent is not null) result.PartialTops.Add(item.Top);
        }

        var files = new List<FastTransferItem>();
        foreach (var group in plan.FileGroups)
        {
            files.AddRange(group);
        }

        var pipeline = RunCopyPipeline(plan, job, options, result, files, crossMove, failedTops, Fail, ref failures);
        if (pipeline.ScanRejected)
        {
            RollbackAllTargets(plan, files);
            foreach (var top in plan.Tops) top.Done = false;
            result.Completed = 0;
            result.Written.Clear();
            result.Leftovers.Clear();
            result.Aborted = true;
            return result;
        }

        result.Cancelled = pipeline.Cancelled;

        for (var i = 0; i < files.Count; i++)
        {
            var file = files[i];
            if (!crossMove)
            {
                if (file.Done) result.Completed++;
                else if (!result.Cancelled && !file.Skipped) Fail(file);
            }
            else if (!result.Cancelled && !file.Skipped && !file.Done)
            {
                Fail(file);
            }
            else if (file.Skipped && failedTops.Count > 0)
            {
                failedTops.Add(file.Top);
            }
        }

        if (crossMove)
        {
            if (job.IsCancelled) result.Cancelled = true;
            FinishCrossMove(plan, result, files, failedTops);
            return result;
        }

        // 自底向上：清掉没写进任何内容的新目录，其余恢复修改时间。
        var kept = new HashSet<FastTransferItem>();
        foreach (var file in files)
        {
            if (file.Done && file.Parent is not null) kept.Add(file.Parent);
        }
        var nothingCopied = result.Completed == plan.Folders.Count(folder => folder.Done) && files.Count > 0;
        var dropEmpty = result.Cancelled || nothingCopied || pipeline.DiskFull;
        if (pipeline.DiskFull)
        {
            foreach (var file in files)
            {
                if (!file.Done) DeleteBestEffort(file.Target);
            }
        }
        if (nothingCopied && !result.Cancelled)
        {
            // 只建了空目录：撤掉后整批交给系统，用户只需处理一次。
            for (var i = plan.Folders.Count - 1; i >= 0; i--)
            {
                var folder = plan.Folders[i];
                if (folder.Done && FastTransferNative.RemoveEmptyFolder(folder.Target)) folder.Done = false;
            }
            if (plan.Folders.All(folder => !folder.Done))
            {
                result.Completed = 0;
                return result;
            }
        }
        for (var i = plan.Folders.Count - 1; i >= 0; i--)
        {
            var folder = plan.Folders[i];
            if (!folder.Done) continue;
            if (dropEmpty && !kept.Contains(folder) && FastTransferNative.RemoveEmptyFolder(folder.Target))
            {
                folder.Done = false;
                result.Completed--;
                continue;
            }
            if (folder.Parent is not null) kept.Add(folder.Parent);
            if (folder.Info.Modified > 0) FastTransferNative.SetFolderModified(folder.Target, ToFileTime(folder.Info.Modified));
        }

        if (result.Cancelled) result.Leftovers.Clear();
        result.Written.AddRange(plan.Tops.Where(top => top.Done));
        return result;
    }

    private sealed class PipelineOutcome
    {
        internal bool Cancelled;
        internal bool ScanRejected;
        internal bool DiskFull;
    }

    /// <summary>
    /// 扫描、建目录、复制三段并行：扫描发现子目录立刻交给建目录，
    /// 父目录落地且该层扫描完成后立刻把文件送进复制通道。
    /// </summary>
    private static PipelineOutcome RunCopyPipeline(
        FastTransferPlan plan, FastTransferJob job, FastTransferOptions options,
        FastTransferResult result, List<FastTransferItem> files, bool crossMove,
        HashSet<int> failedTops, Action<FastTransferItem> fail, ref int failures)
    {
        var outcome = new PipelineOutcome();
        var mkdirChannel = Channel.CreateUnbounded<FastTransferItem>(new UnboundedChannelOptions
        {
            SingleReader = true,
            SingleWriter = true,
        });
        var copyChannel = Channel.CreateUnbounded<FastTransferItem>(new UnboundedChannelOptions
        {
            SingleReader = false,
            SingleWriter = false,
        });

        var stop = 0;
        var copied = 0;
        var fileFailures = 0;
        var folderFailures = failures;
        var scanRejected = 0;
        var diskFull = 0;
        var foldersDoneCount = 0;
        long space = plan.InitialSpace;
        var free = plan.FreeBytes > 0 ? plan.FreeBytes : options.FreeSpace(plan.Destination);
        var filesByFolder = new ConcurrentDictionary<FastTransferItem, List<FastTransferItem>>();
        var emitGate = new object();
        var readyQueues = new ConcurrentQueue<ConcurrentQueue<FastTransferItem>>();
        var pendingCopy = 0;
        var copyClosed = 0;

        void SignalStop()
        {
            Volatile.Write(ref stop, 1);
            mkdirChannel.Writer.TryComplete();
            copyChannel.Writer.TryComplete();
        }

        void RefreshTotals()
        {
            job.TotalItems = plan.ItemCount;
            job.TotalWork = plan.TotalBytes + plan.ItemCount * FastTransferLogic.ItemWork;
        }

        static bool Take<T>(ChannelReader<T> reader, out T item)
        {
            while (true)
            {
                if (reader.TryRead(out item!)) return true;
                if (reader.Completion.IsCompleted)
                {
                    item = default!;
                    return false;
                }
                reader.WaitToReadAsync().AsTask().GetAwaiter().GetResult();
            }
        }

        void PublishGroup(List<FastTransferItem> group)
        {
            var queue = new ConcurrentQueue<FastTransferItem>(group);
            readyQueues.Enqueue(queue);
            Interlocked.Add(ref pendingCopy, group.Count);
            foreach (var file in group) copyChannel.Writer.TryWrite(file);
        }

        bool TryTakeInterleaved(out FastTransferItem file)
        {
            var reader = copyChannel.Reader;
            while (Volatile.Read(ref stop) == 0)
            {
                if (readyQueues.TryDequeue(out var queue) && queue.TryDequeue(out file!))
                {
                    if (!queue.IsEmpty) readyQueues.Enqueue(queue);
                    Interlocked.Decrement(ref pendingCopy);
                    return true;
                }
                if (Volatile.Read(ref copyClosed) != 0 && Volatile.Read(ref pendingCopy) == 0
                    && readyQueues.IsEmpty)
                {
                    file = null!;
                    return false;
                }
                if (!Take(reader, out _))
                {
                    Volatile.Write(ref copyClosed, 1);
                }
            }
            file = null!;
            return false;
        }

        void EmitFiles(FastTransferItem folder, bool copy)
        {
            List<FastTransferItem>? group;
            lock (emitGate)
            {
                if (!filesByFolder.TryRemove(folder, out group)) return;
            }
            if (group.Count == 0) return;
            if (copy && Volatile.Read(ref stop) == 0 && !job.IsCancelled)
            {
                PublishGroup(group);
                return;
            }
            foreach (var file in group)
            {
                file.Skipped = true;
                if (crossMove) failedTops.Add(file.Top);
                job.CompleteItem(file.Info.Size);
            }
        }

        bool ScanFolder(FastTransferItem folder, Queue<FastTransferItem> pending)
        {
            options.PipelineEvent?.Invoke("scan");
            List<Entry> entries;
            try
            {
                entries = List(folder.Source);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Volatile.Write(ref scanRejected, 1);
                return false;
            }

            var group = new List<FastTransferItem>(entries.Count);
            var names = new HashSet<string>(entries.Count, StringComparer.OrdinalIgnoreCase);
            foreach (var entry in entries)
            {
                if (FastTransferLogic.HasRejectedAttributes(entry.Info.Attributes)
                    || !FastTransferLogic.IsPlainName(entry.Name)
                    || !names.Add(entry.Name))
                {
                    Volatile.Write(ref scanRejected, 1);
                    return false;
                }
                var item = new FastTransferItem
                {
                    Source = folder.Source + "\\" + entry.Name,
                    Target = folder.Target + "\\" + entry.Name,
                    Info = entry.Info,
                    Top = folder.Top,
                    Parent = folder,
                    Volume = folder.Volume,
                };
                if (entry.Info.IsDirectory)
                {
                    lock (emitGate) plan.Folders.Add(item);
                    pending.Enqueue(item);
                    mkdirChannel.Writer.TryWrite(item);
                    space += FastTransferLogic.ClusterSize;
                }
                else
                {
                    group.Add(item);
                    lock (emitGate)
                    {
                        files.Add(item);
                        plan.TotalBytes += entry.Info.Size;
                        plan.FileCount++;
                    }
                    space += FastTransferLogic.SpaceFor(entry.Info.Size);
                }
            }

            if (!FastTransferLogic.HasRoom(space, free))
            {
                Volatile.Write(ref scanRejected, 1);
                return false;
            }

            bool ready;
            lock (emitGate)
            {
                if (group.Count > 0) plan.FileGroups.Add(group);
                filesByFolder[folder] = group;
                folder.Scanned = true;
                ready = folder.Done;
            }
            RefreshTotals();
            if (ready) EmitFiles(folder, copy: true);
            return true;
        }

        void ScanLoop()
        {
            try
            {
                var pending = new Queue<FastTransferItem>(plan.Folders);
                foreach (var folder in plan.Folders)
                {
                    mkdirChannel.Writer.TryWrite(folder);
                }
                while (pending.Count > 0 && Volatile.Read(ref stop) == 0 && job.WaitWhilePaused())
                {
                    if (!ScanFolder(pending.Dequeue(), pending))
                    {
                        SignalStop();
                        return;
                    }
                }
            }
            finally
            {
                mkdirChannel.Writer.TryComplete();
            }
        }

        void MkdirLoop()
        {
            try
            {
                var tops = files.Where(file => file.Parent is null).ToList();
                if (tops.Count > 0)
                {
                    PublishGroup(tops);
                }

                var reader = mkdirChannel.Reader;
                while (Volatile.Read(ref stop) == 0 && job.WaitWhilePaused())
                {
                    if (!Take(reader, out var folder)) break;

                    options.PipelineEvent?.Invoke("mkdir");
                    if (folder.Parent is { Done: false })
                    {
                        folder.Skipped = true;
                        if (crossMove) failedTops.Add(folder.Top);
                    }
                    else if ((options.BeforeWrite?.Invoke(folder.Source) ?? true)
                        && FastTransferNative.CreateFolder(folder.Source, folder.Target))
                    {
                        lock (emitGate) folder.Done = true;
                        Interlocked.Increment(ref foldersDoneCount);
                    }
                    else
                    {
                        fail(folder);
                        if (!crossMove && Volatile.Read(ref foldersDoneCount) == 0
                            && Interlocked.Increment(ref folderFailures) >= EarlyAbortFailures)
                        {
                            SignalStop();
                        }
                    }
                    job.CompleteItem(0);
                    bool scanned;
                    lock (emitGate) scanned = folder.Scanned;
                    if (scanned) EmitFiles(folder, folder.Done);
                }
            }
            finally
            {
                FastTransferItem[] folders;
                lock (emitGate) folders = plan.Folders.ToArray();
                foreach (var folder in folders)
                {
                    if (folder.Done) continue;
                    if (!folder.Skipped) folder.Skipped = true;
                    EmitFiles(folder, copy: false);
                }
                Volatile.Write(ref copyClosed, 1);
                copyChannel.Writer.TryComplete();
            }
        }

        var activeLimit = Math.Max(1, plan.Threads);
        var activeCopy = 0;
        var sampleBytes = 0L;
        var sampleCopied = 0;
        var sampleTick = Environment.TickCount64;
        var previousRate = 0.0;
        var cores = Environment.ProcessorCount;

        void MaybeAdapt()
        {
            if (!plan.AdaptiveNvme) return;
            var done = Volatile.Read(ref copied);
            if (done - Volatile.Read(ref sampleCopied) < 32) return;
            var now = Environment.TickCount64;
            var elapsed = Math.Max(1, now - sampleTick);
            var bytes = Interlocked.Read(ref sampleBytes);
            var rate = bytes * 1000.0 / elapsed;
            var next = FastTransferLogic.AdjustNvmeThreads(
                Volatile.Read(ref activeLimit), cores, previousRate, rate);
            Volatile.Write(ref activeLimit, next);
            previousRate = rate;
            Volatile.Write(ref sampleCopied, done);
            Interlocked.Exchange(ref sampleBytes, 0);
            sampleTick = now;
        }

        void CopyLoop()
        {
            var adapt = plan.AdaptiveNvme;
            while (Volatile.Read(ref stop) == 0)
            {
                if (!job.WaitWhilePaused()) return;
                if (!TryTakeInterleaved(out var file)) return;
                if (adapt)
                {
                    while (Volatile.Read(ref activeCopy) >= Volatile.Read(ref activeLimit)
                        && Volatile.Read(ref stop) == 0)
                    {
                        Thread.Sleep(0);
                    }
                    Interlocked.Increment(ref activeCopy);
                }

                options.PipelineEvent?.Invoke("copy");
                if (file.Parent is { Done: false })
                {
                    file.Skipped = true;
                    job.CompleteItem(file.Info.Size);
                    if (adapt) Interlocked.Decrement(ref activeCopy);
                    continue;
                }

                var hr = -1;
                try
                {
                    if (options.BeforeWrite?.Invoke(file.Source) ?? true)
                    {
                        hr = options.CopyHook?.Invoke(file.Source, file.Target)
                            ?? FastTransferNative.CopyFile(file.Source, file.Target, job,
                                file.Info.Size >= FastTransferLogic.ProgressFile, file.Info.Size,
                                file.Volume, plan.TargetVolume);
                    }
                }
                catch (Exception)
                {
                    // 交给系统重试并给出提示。
                }

                if (hr >= 0)
                {
                    file.Done = true;
                    Interlocked.Increment(ref copied);
                    Interlocked.Add(ref sampleBytes, file.Info.Size);
                    MaybeAdapt();
                }
                else
                {
                    if (job.IsCancelled)
                    {
                        if (adapt) Interlocked.Decrement(ref activeCopy);
                        return;
                    }
                    var count = Interlocked.Increment(ref fileFailures);
                    if (hr is DiskFull or HandleDiskFull)
                    {
                        Volatile.Write(ref diskFull, 1);
                        SignalStop();
                    }
                    else if (count >= EarlyAbortFailures && Volatile.Read(ref copied) == 0)
                    {
                        SignalStop();
                    }
                }
                job.CompleteItem(file.Info.Size);
                if (adapt) Interlocked.Decrement(ref activeCopy);
            }
        }

        var scanThread = new Thread(ScanLoop) { IsBackground = true, Name = "FileTabs.FastTransfer.Scan" };
        var mkdirThread = new Thread(MkdirLoop) { IsBackground = true, Name = "FileTabs.FastTransfer.Mkdir" };
        scanThread.Start();
        mkdirThread.Start();

        var workers = plan.AdaptiveNvme
            ? Math.Max(plan.Threads, FastTransferLogic.ThreadsFor(FastDiskKind.Nvme, cores))
            : Math.Max(1, plan.Threads);
        var threads = new Thread[workers];
        for (var i = 0; i < threads.Length; i++)
        {
            threads[i] = new Thread(CopyLoop) { IsBackground = true, Name = "FileTabs.FastTransfer" };
            threads[i].Start();
        }

        scanThread.Join();
        mkdirThread.Join();
        foreach (var thread in threads) thread.Join();

        failures = folderFailures;
        if (!crossMove) result.Completed += foldersDoneCount;
        outcome.ScanRejected = Volatile.Read(ref scanRejected) != 0;
        outcome.DiskFull = Volatile.Read(ref diskFull) != 0;
        outcome.Cancelled = job.IsCancelled;
        return outcome;
    }

    /// <summary>
    /// 跨盘移动：复制阶段完成后逐项核对目标大小与落盘状态，全部通过才删源；
    /// 取消或任一项失败时回滚本批新建的目标副本，源文件绝不删除。
    /// </summary>
    private static void FinishCrossMove(
        FastTransferPlan plan, FastTransferResult result,
        List<FastTransferItem> files, HashSet<int> failedTops)
    {
        if (result.Cancelled)
        {
            RollbackAllTargets(plan, files);
            foreach (var top in plan.Tops) top.Done = false;
            result.Completed = 0;
            result.Written.Clear();
            result.Leftovers.Clear();
            return;
        }

        foreach (var file in files)
        {
            if (failedTops.Contains(file.Top)) continue;
            if (!file.Done || !VerifyTarget(file))
            {
                failedTops.Add(file.Top);
                result.PartialTops.Add(file.Top);
            }
        }

        foreach (var topIndex in failedTops.OrderBy(index => index))
        {
            RollbackTopTargets(plan, files, topIndex);
            var top = plan.Tops[topIndex];
            top.Done = false;
            if (!result.Leftovers.Any(leftover => string.Equals(
                    leftover.Source, top.Source, StringComparison.OrdinalIgnoreCase)))
            {
                result.Leftovers.Add(new FastTransferLeftover(top.Source, plan.Destination));
            }
        }

        foreach (var top in plan.Tops)
        {
            if (failedTops.Contains(top.Top)) continue;
            var deleted = true;
            foreach (var file in files)
            {
                if (file.Top != top.Top) continue;
                if (!TryDeleteSourceFile(file.Source))
                {
                    deleted = false;
                    break;
                }
            }
            if (deleted)
            {
                for (var i = plan.Folders.Count - 1; i >= 0; i--)
                {
                    var folder = plan.Folders[i];
                    if (folder.Top != top.Top) continue;
                    if (!TryDeleteSourceFolder(folder.Source))
                    {
                        deleted = false;
                        break;
                    }
                }
            }
            if (deleted)
            {
                top.Done = true;
                continue;
            }
            // 删源失败时保留已核验的目标副本，绝不把半成品当成功写进撤销记录。
            failedTops.Add(top.Top);
            top.Done = false;
            result.PartialTops.Add(top.Top);
        }

        for (var i = plan.Folders.Count - 1; i >= 0; i--)
        {
            var folder = plan.Folders[i];
            if (!folder.Done || failedTops.Contains(folder.Top)) continue;
            if (folder.Info.Modified > 0)
            {
                FastTransferNative.SetFolderModified(folder.Target, ToFileTime(folder.Info.Modified));
            }
        }

        result.Completed = 0;
        foreach (var folder in plan.Folders)
        {
            if (folder.Done && !failedTops.Contains(folder.Top)) result.Completed++;
        }
        foreach (var file in files)
        {
            if (file.Done && !failedTops.Contains(file.Top)) result.Completed++;
        }
        result.Written.AddRange(plan.Tops.Where(top => top.Done && !failedTops.Contains(top.Top)));
    }

    private static bool VerifyTarget(FastTransferItem file)
    {
        if (!FastTransferNative.TryStat(file.Target, out var raw)) return false;
        var info = FromNative(raw);
        return !info.IsDirectory && info.Size == file.Info.Size;
    }

    private static void RollbackAllTargets(FastTransferPlan plan, List<FastTransferItem> files)
    {
        foreach (var file in files)
        {
            if (file.Done) DeleteBestEffort(file.Target);
            file.Done = false;
        }
        for (var i = plan.Folders.Count - 1; i >= 0; i--)
        {
            var folder = plan.Folders[i];
            if (!folder.Done) continue;
            FastTransferNative.RemoveEmptyFolder(folder.Target);
            folder.Done = false;
        }
    }

    private static void RollbackTopTargets(
        FastTransferPlan plan, List<FastTransferItem> files, int topIndex)
    {
        foreach (var file in files)
        {
            if (file.Top != topIndex) continue;
            if (file.Done) DeleteBestEffort(file.Target);
            file.Done = false;
        }
        for (var i = plan.Folders.Count - 1; i >= 0; i--)
        {
            var folder = plan.Folders[i];
            if (folder.Top != topIndex) continue;
            if (folder.Done) FastTransferNative.RemoveEmptyFolder(folder.Target);
            folder.Done = false;
        }
    }

    private static void DeleteBestEffort(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            try
            {
                File.SetAttributes(path, FileAttributes.Normal);
                File.Delete(path);
            }
            catch (Exception inner) when (inner is IOException or UnauthorizedAccessException)
            {
            }
        }
    }

    private static bool TryDeleteSourceFile(string path)
    {
        try
        {
            if (!File.Exists(path)) return true;
            File.Delete(path);
            return !File.Exists(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            try
            {
                File.SetAttributes(path, FileAttributes.Normal);
                File.Delete(path);
                return !File.Exists(path);
            }
            catch (Exception inner) when (inner is IOException or UnauthorizedAccessException)
            {
                return false;
            }
        }
    }

    private static bool TryDeleteSourceFolder(string path)
    {
        if (FastTransferNative.RemoveEmptyFolder(path)) return true;
        try
        {
            if (!Directory.Exists(path)) return true;
            File.SetAttributes(path, FileAttributes.Normal);
            Directory.Delete(path, recursive: false);
            return !Directory.Exists(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static void RunWorkers(int count, Action work)
    {
        if (count <= 1)
        {
            work();
            return;
        }
        var threads = new Thread[count - 1];
        for (var i = 0; i < threads.Length; i++)
        {
            threads[i] = new Thread(() => work()) { IsBackground = true, Name = "FileTabs.FastTransfer" };
            threads[i].Start();
        }
        work();
        foreach (var thread in threads) thread.Join();
    }

    // ---------- 撤销依据 ----------

    /// <summary>与顺序无关的内容指纹：条目数、总大小、相对路径和修改时间。</summary>
    internal struct Fingerprint
    {
        public int Count;
        public long Bytes;
        public ulong Hash;

        public void Add(string relative, FastFileInfo info)
        {
            Count++;
            var hash = 14695981039346656037UL;
            foreach (var c in relative) hash = (hash ^ char.ToUpperInvariant(c)) * 1099511628211UL;
            if (!info.IsDirectory)
            {
                Bytes += info.Size;
                hash = (hash ^ (ulong)info.Size) * 1099511628211UL;
                hash = (hash ^ (ulong)info.Modified) * 1099511628211UL;
            }
            Hash = unchecked(Hash + hash);
        }
    }

    /// <summary>读取磁盘上的现状。遇到链接或读不全时返回 null。</summary>
    internal static Fingerprint? Measure(string path)
    {
        try
        {
            if (!FastTransferNative.TryStat(path, out var raw)) return null;
            var info = FromNative(raw);
            if (FastTransferLogic.HasRejectedAttributes(info.Attributes)) return null;
            var print = new Fingerprint();
            if (!info.IsDirectory)
            {
                print.Add("", info);
                return print;
            }
            var pending = new Stack<string>();
            pending.Push("");
            while (pending.Count > 0)
            {
                var prefix = pending.Pop();
                foreach (var entry in List(prefix.Length == 0 ? path : path + "\\" + prefix))
                {
                    if (FastTransferLogic.HasRejectedAttributes(entry.Info.Attributes)) return null;
                    var relative = prefix.Length == 0 ? entry.Name : prefix + "\\" + entry.Name;
                    print.Add(relative, entry.Info);
                    if (entry.Info.IsDirectory) pending.Push(relative);
                }
            }
            return print;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return null;
        }
    }

    internal static Dictionary<string, FastFileId> IdentitiesOf(IReadOnlyCollection<string> paths)
    {
        var result = new Dictionary<string, FastFileId>(paths.Count, StringComparer.OrdinalIgnoreCase);
        foreach (var group in paths.GroupBy(path => Path.GetDirectoryName(path)!, StringComparer.OrdinalIgnoreCase))
        {
            var members = group.ToList();
            if (members.Count < BulkLookup)
            {
                foreach (var path in members)
                {
                    if (FastTransferNative.IdOf(path) is { } id) result[path] = id;
                }
                continue;
            }
            var names = new HashSet<string>(members.Select(path => Path.GetFileName(path)), StringComparer.OrdinalIgnoreCase);
            foreach (var (name, id) in FastTransferNative.IdsIn(group.Key, names))
            {
                result[Path.Combine(group.Key, name)] = id;
            }
        }
        return result;
    }

    /// <summary>记录本次写入的顶层项。复制的指纹直接由写入清单算出。</summary>
    internal static FastTransferUndo? RecordUndo(FastTransferPlan plan, FastTransferResult result)
    {
        if (result.Written.Count == 0) return null;
        var ids = IdentitiesOf(result.Written.Select(item => item.Target).ToList());

        var prints = new Dictionary<int, Fingerprint>();
        if (plan.Kind == FastTransferKind.Copy)
        {
            void Add(FastTransferItem item)
            {
                if (!item.Done) return;
                var top = plan.Tops[item.Top];
                if (item.Info.IsDirectory && ReferenceEquals(item, top)) return;
                var print = prints.GetValueOrDefault(item.Top);
                print.Add(ReferenceEquals(item, top) ? "" : item.Target[(top.Target.Length + 1)..], item.Info);
                prints[item.Top] = print;
            }
            foreach (var folder in plan.Folders) Add(folder);
            foreach (var group in plan.FileGroups)
            {
                foreach (var file in group) Add(file);
            }
        }

        var entries = new List<FastTransferUndoEntry>(result.Written.Count);
        foreach (var item in result.Written)
        {
            if (!ids.TryGetValue(item.Target, out var id)) continue;
            Fingerprint? print = null;
            if (plan.Kind == FastTransferKind.Copy)
            {
                print = prints.GetValueOrDefault(item.Top);
            }
            entries.Add(new FastTransferUndoEntry(item.Source, item.Target, id, print));
        }
        return entries.Count == 0 ? null : new FastTransferUndo(plan.Kind, plan.Destination, entries);
    }

    /// <summary>核对撤销对象：被替换或已消失的跳过，内容变过的单独计数。</summary>
    internal static FastTransferUndoCheck CheckUndo(FastTransferUndo undo)
    {
        var check = new FastTransferUndoCheck();
        var ids = IdentitiesOf(undo.Entries.Select(entry => entry.Target).ToList());
        foreach (var entry in undo.Entries)
        {
            if (!ids.TryGetValue(entry.Target, out var id) || id != entry.Id)
            {
                check.Missing++;
                continue;
            }
            if (undo.Kind == FastTransferKind.Copy)
            {
                var now = Measure(entry.Target);
                if (now is null || entry.Print is null || !now.Value.Equals(entry.Print.Value)) check.Changed++;
            }
            check.Ready.Add(entry);
        }
        return check;
    }

    /// <summary>把移动过的项移回原处，不覆盖。返回没能移回的项。</summary>
    internal static List<FastTransferUndoEntry> MoveBack(IEnumerable<FastTransferUndoEntry> entries)
    {
        var failed = new List<FastTransferUndoEntry>();
        foreach (var entry in entries)
        {
            if (!TryMoveBack(entry)) failed.Add(entry);
        }
        return failed;
    }

    private static bool TryMoveBack(FastTransferUndoEntry entry)
    {
        if (!FastTransferNative.IsMissing(entry.Source)) return false;
        if (FastTransferNative.IsMissing(entry.Target)) return false;
        if (FastTransferNative.Move(entry.Target, entry.Source)) return true;
        // 跨卷时改用复制、核验、删目标的顺序，失败时目标保留，绝不覆盖源位置的新文件。
        if (!FastTransferNative.IsMissing(entry.Source)) return false;
        if (!FastTransferNative.TryStat(entry.Target, out var raw)) return false;
        if (FastTransferLogic.HasRejectedAttributes(raw.Attributes)) return false;
        if (!raw.IsDirectory)
        {
            return CopyBackFile(entry.Target, entry.Source, raw.Size);
        }
        return CopyBackTree(entry.Target, entry.Source);
    }

    private static bool CopyBackFile(string source, string target, long expectedSize)
    {
        if (!FastTransferNative.IsMissing(target)) return false;
        var job = new FastTransferJob(FastTransferKind.Move, Path.GetDirectoryName(target) ?? "");
        try
        {
            if (FastTransferNative.CopyFile(source, target, job, false) < 0)
            {
                DeleteBestEffort(target);
                return false;
            }
            if (!TargetSizeMatches(target, expectedSize))
            {
                DeleteBestEffort(target);
                return false;
            }
            return TryDeleteSourceFile(source);
        }
        finally
        {
            job.Release();
        }
    }

    private static bool CopyBackTree(string source, string target)
    {
        if (!FastTransferNative.IsMissing(target)) return false;
        var dirs = new List<string>();
        var files = new List<string>();
        var ok = true;
        void Walk(string relative)
        {
            if (!ok) return;
            var folder = relative.Length == 0 ? source : source + "\\" + relative;
            dirs.Add(relative);
            try
            {
                foreach (var path in Directory.EnumerateFileSystemEntries(folder))
                {
                    var name = Path.GetFileName(path);
                    var child = relative.Length == 0 ? name : relative + "\\" + name;
                    if (!FastTransferNative.TryStat(path, out var info)
                        || FastTransferLogic.HasRejectedAttributes(info.Attributes))
                    {
                        ok = false;
                        return;
                    }
                    if (info.IsDirectory) Walk(child);
                    else files.Add(child);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                ok = false;
            }
        }
        Walk("");
        if (!ok) return false;

        var sizes = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        foreach (var relative in files)
        {
            if (!FastTransferNative.TryStat(source + "\\" + relative, out var info)) return false;
            sizes[relative] = info.Size;
        }

        var createdDirs = new List<string>();
        var createdFiles = new List<string>();
        void Rollback()
        {
            foreach (var file in createdFiles) DeleteBestEffort(file);
            for (var i = createdDirs.Count - 1; i >= 0; i--) FastTransferNative.RemoveEmptyFolder(createdDirs[i]);
        }

        try
        {
            foreach (var relative in dirs)
            {
                var from = relative.Length == 0 ? source : source + "\\" + relative;
                var to = relative.Length == 0 ? target : target + "\\" + relative;
                if (!FastTransferNative.IsMissing(to) || !FastTransferNative.CreateFolder(from, to))
                {
                    Rollback();
                    return false;
                }
                createdDirs.Add(to);
            }
            var job = new FastTransferJob(FastTransferKind.Move, Path.GetDirectoryName(target) ?? "");
            try
            {
                foreach (var relative in files)
                {
                    var from = source + "\\" + relative;
                    var to = target + "\\" + relative;
                    if (!FastTransferNative.IsMissing(to)
                        || FastTransferNative.CopyFile(from, to, job, false) < 0)
                    {
                        Rollback();
                        return false;
                    }
                    createdFiles.Add(to);
                    if (!TargetSizeMatches(to, sizes[relative]))
                    {
                        Rollback();
                        return false;
                    }
                }
            }
            finally
            {
                job.Release();
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Rollback();
            return false;
        }

        foreach (var relative in files)
        {
            if (!TryDeleteSourceFile(source + "\\" + relative)) return false;
        }
        for (var i = dirs.Count - 1; i >= 0; i--)
        {
            var folder = dirs[i].Length == 0 ? source : source + "\\" + dirs[i];
            if (!FastTransferNative.RemoveEmptyFolder(folder) && Directory.Exists(folder)) return false;
        }
        return !Directory.Exists(source);
    }

    private static bool TargetSizeMatches(string path, long expectedSize)
    {
        if (!FastTransferNative.TryStat(path, out var raw)) return false;
        return !raw.IsDirectory && raw.Size == expectedSize;
    }
}

internal sealed record FastTransferUndoEntry(string Source, string Target, FastFileId Id, FastTransferEngine.Fingerprint? Print);

internal sealed record FastTransferUndo(FastTransferKind Kind, string Destination, IReadOnlyList<FastTransferUndoEntry> Entries);

internal sealed class FastTransferUndoCheck
{
    internal List<FastTransferUndoEntry> Ready { get; } = [];
    internal int Missing { get; set; }
    internal int Changed { get; set; }
}
