using System.IO;
using System.IO.Enumeration;
using System.Runtime.InteropServices;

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
}

internal sealed class FastTransferItem
{
    internal required string Source { get; init; }
    internal required string Target { get; init; }
    internal required FastFileInfo Info { get; init; }
    internal required int Top { get; init; }
    internal FastTransferItem? Parent { get; init; }
    internal bool Done;
    internal bool Skipped;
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
    internal int ItemCount => Kind == FastTransferKind.Move ? Tops.Count : Folders.Count + FileCount;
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
/// 快速传输引擎。先完整扫描并确认整批都没有冲突和特殊文件，再用多线程
/// CopyFile2 复制或逐个 MoveFileExW 移动。任何不确定的情况都在写入前退出。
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
        Require(kind == FastTransferKind.Copy || sources.Count >= options.MinItems, "small batch");
        Require(FastTransferLogic.IsPlainPath(destination), "destination path");
        destination = FastTransferLogic.Normalize(destination);

        var volumes = new Dictionary<char, FastVolume>();
        FastVolume VolumeOf(string path)
        {
            var letter = char.ToUpperInvariant(path[0]);
            if (volumes.TryGetValue(letter, out var known)) return known;
            var probed = options.ProbeVolume(path);
            Require(probed is not null, "unsupported disk");
            return volumes[letter] = probed!;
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
        var paths = new List<(string Path, string Parent, string Name)>(sources.Count);
        var perParent = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var sourceSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var targetNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var raw in sources)
        {
            Require(FastTransferLogic.IsPlainPath(raw), "source path");
            var path = FastTransferLogic.Normalize(raw);
            var parent = Path.GetDirectoryName(path);
            Require(parent is not null, "drive root");
            var name = Path.GetFileName(path);
            Require(!FastTransferLogic.LooksLikeShortName(name), "short name");
            Require(sourceSet.Add(path) && targetNames.Add(name), "duplicate");
            Require(!string.Equals(parent, destination, StringComparison.OrdinalIgnoreCase), "same folder");
            Require(!FastTransferLogic.IsSameOrInside(destination, path), "into itself");
            var volume = VolumeOf(path);
            if (kind == FastTransferKind.Move) Require(volume.Guid == targetVolume.Guid, "cross volume move");
            perParent[parent!] = perParent.GetValueOrDefault(parent!) + 1;
            paths.Add((path, parent!, name));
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

        var plan = new FastTransferPlan { Kind = kind, Destination = destination, Tops = new(sources.Count) };
        var topFiles = new List<FastTransferItem>();
        long space = 0;
        foreach (var (path, parent, name) in paths)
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

            var target = Path.Combine(destination, name);
            Require(existing is null || !existing.Contains(name), "conflict");
            if (existing is null) Require(FastTransferNative.IsMissing(target), "conflict");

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

            var item = new FastTransferItem { Source = path, Target = target, Info = info, Top = plan.Tops.Count };
            plan.Tops.Add(item);
            if (kind == FastTransferKind.Move) continue;
            if (info.IsDirectory) plan.Folders.Add(item);
            else
            {
                topFiles.Add(item);
                plan.FileCount++;
                plan.TotalBytes += info.Size;
                space += FastTransferLogic.SpaceFor(info.Size);
            }
        }

        if (kind == FastTransferKind.Move) return plan;
        Require(plan.Folders.Count > 0 || plan.FileCount >= options.MinItems, "small batch");
        if (topFiles.Count > 0) plan.FileGroups.Add(topFiles);

        var free = options.FreeSpace(destination);
        Require(FastTransferLogic.HasRoom(space, free), "no space");

        // 广度优先扫描，列表边走边增长。
        for (var i = 0; i < plan.Folders.Count; i++)
        {
            if (!job.WaitWhilePaused()) throw new OperationCanceledException();
            var folder = plan.Folders[i];
            space += FastTransferLogic.ClusterSize;
            var entries = List(folder.Source);
            var files = new List<FastTransferItem>(entries.Count);
            var names = new HashSet<string>(entries.Count, StringComparer.OrdinalIgnoreCase);
            foreach (var entry in entries)
            {
                Require(!FastTransferLogic.HasRejectedAttributes(entry.Info.Attributes), "special attributes");
                Require(FastTransferLogic.IsPlainName(entry.Name), "unusual name");
                Require(names.Add(entry.Name), "case-sensitive folder");
                var item = new FastTransferItem
                {
                    Source = folder.Source + "\\" + entry.Name,
                    Target = folder.Target + "\\" + entry.Name,
                    Info = entry.Info,
                    Top = folder.Top,
                    Parent = folder,
                };
                if (entry.Info.IsDirectory) plan.Folders.Add(item);
                else
                {
                    files.Add(item);
                    plan.TotalBytes += entry.Info.Size;
                    space += FastTransferLogic.SpaceFor(entry.Info.Size);
                }
            }
            Require(FastTransferLogic.HasRoom(space, free), "no space");
            plan.FileCount += files.Count;
            if (files.Count > 0) plan.FileGroups.Add(files);
        }

        Require(plan.ItemCount >= options.MinItems, "small batch");
        var slowest = volumes.Values.Min(volume => volume.Kind);
        plan.Threads = Math.Max(1, options.Threads ?? FastTransferLogic.ThreadsFor(slowest, Environment.ProcessorCount));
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
        var result = plan.Kind == FastTransferKind.Move ? ExecuteMove(plan, job, options) : ExecuteCopy(plan, job, options);
        if (result.Written.Count == 0 && !result.Cancelled)
        {
            result.Aborted = true;
            result.Leftovers.Clear();
        }
        return result;
    }

    private static FastTransferResult ExecuteMove(FastTransferPlan plan, FastTransferJob job, FastTransferOptions options)
    {
        var result = new FastTransferResult();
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
                if (result.Completed == 0 && result.Leftovers.Count >= EarlyAbortFailures) break;
            }
            job.CompleteItem(0);
        }
        return result;
    }

    private static FastTransferResult ExecuteCopy(FastTransferPlan plan, FastTransferJob job, FastTransferOptions options)
    {
        var result = new FastTransferResult();
        var failures = 0;

        void Fail(FastTransferItem item)
        {
            item.Skipped = true;
            result.Leftovers.Add(new(item.Source, item.Parent?.Target ?? plan.Destination));
            if (item.Parent is not null) result.PartialTops.Add(item.Top);
        }

        foreach (var folder in plan.Folders)
        {
            if (!job.WaitWhilePaused())
            {
                result.Cancelled = true;
                break;
            }
            if (folder.Parent is { Done: false })
            {
                folder.Skipped = true;
            }
            else if ((options.BeforeWrite?.Invoke(folder.Source) ?? true)
                && FastTransferNative.CreateFolder(folder.Source, folder.Target))
            {
                folder.Done = true;
                result.Completed++;
            }
            else
            {
                Fail(folder);
                if (result.Completed == 0 && ++failures >= EarlyAbortFailures) return result;
            }
            job.CompleteItem(0);
        }

        var files = FastTransferLogic.Order(plan.FileGroups, static file => file.Info.Size);
        var failed = new bool[files.Count];
        if (!result.Cancelled && files.Count > 0)
        {
            var next = -1;
            var copied = 0;
            var fileFailures = 0;
            var stop = 0;
            void Work()
            {
                while (Volatile.Read(ref stop) == 0 && job.WaitWhilePaused())
                {
                    var index = Interlocked.Increment(ref next);
                    if (index >= files.Count) return;
                    var file = files[index];
                    if (file.Parent is { Done: false })
                    {
                        file.Skipped = true;
                        job.CompleteItem(file.Info.Size);
                        continue;
                    }
                    var hr = -1;
                    try
                    {
                        if (options.BeforeWrite?.Invoke(file.Source) ?? true)
                        {
                            hr = FastTransferNative.CopyFile(file.Source, file.Target, job,
                                file.Info.Size >= FastTransferLogic.ProgressFile);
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
                    }
                    else
                    {
                        if (job.IsCancelled) return;
                        failed[index] = true;
                        var count = Interlocked.Increment(ref fileFailures);
                        if (hr is DiskFull or HandleDiskFull
                            || (count >= EarlyAbortFailures && Volatile.Read(ref copied) == 0))
                        {
                            Volatile.Write(ref stop, 1);
                        }
                    }
                    job.CompleteItem(file.Info.Size);
                }
            }
            RunWorkers(Math.Min(plan.Threads, files.Count), Work);
            result.Cancelled = job.IsCancelled && files.Any(file => !file.Done && !file.Skipped);
        }

        for (var i = 0; i < files.Count; i++)
        {
            var file = files[i];
            if (file.Done) result.Completed++;
            else if (!result.Cancelled && !file.Skipped) Fail(file);
        }

        // 自底向上：清掉没写进任何内容的新目录，其余恢复修改时间。
        var kept = new HashSet<FastTransferItem>();
        foreach (var file in files)
        {
            if (file.Done && file.Parent is not null) kept.Add(file.Parent);
        }
        var nothingCopied = result.Completed == plan.Folders.Count(folder => folder.Done) && files.Count > 0;
        var dropEmpty = result.Cancelled || nothingCopied;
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
                print = result.PartialTops.Contains(item.Top) ? Measure(item.Target) : prints.GetValueOrDefault(item.Top);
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
            if (!FastTransferNative.Move(entry.Target, entry.Source)) failed.Add(entry);
        }
        return failed;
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
