using System.Collections.Concurrent;
using System.IO;
using Timer = System.Threading.Timer;

namespace FileTabs;

/// <summary>
/// 本地搜索的轻量内存索引：每个根目录一份紧凑条目表（Name、父索引、Size、
/// ModifiedTicks、EntryKind），后续关键词、类型筛选与重复搜索直接命中内存。
/// 已索引根目录挂 FileSystemWatcher 做增删改名同步；缓冲区溢出标 Stale 并重建。
/// 硬上限默认 500,000 条目或约 64 MB，LRU 淘汰，闲置 10 分钟释放。
/// </summary>
internal static class LocalSearchScanCache
{
    internal const int DefaultMaxEntries = 500_000;
    internal const long DefaultMaxBytes = 64L * 1024 * 1024;
    internal const int DefaultIdleMinutes = 10;

    private static readonly object Gate = new();
    private static readonly Dictionary<string, Slot> Slots = new(StringComparer.OrdinalIgnoreCase);
    private static readonly LinkedList<string> Lru = new();
    private static Timer? IdleTimer;
    private static int _totalEntries;
    private static long _totalBytes;

    internal static int MaxEntries => ResolveMaxEntries();

    internal static long MaxBytes => ResolveMaxBytes();

    internal static TimeSpan IdleTtl => TimeSpan.FromMinutes(ResolveIdleMinutes());

    /// <summary>紧凑目录条目：只保留搜索需要的五个字段。</summary>
    internal readonly record struct CompactEntry(
        string Name,
        int ParentIndex,
        long Size,
        long ModifiedTicks,
        LocalDirectorySearchService.EntryKind Kind)
    {
        public bool IsDirectory => (Kind & LocalDirectorySearchService.EntryKind.Directory) != 0;
    }

    /// <summary>一份已完成扫描的内存索引。目录跨度用于按广度优先复现磁盘扫描顺序。</summary>
    internal sealed class CompactIndex
    {
        public required CompactEntry[] Entries { get; init; }
        public required int[] DirectoryStart { get; init; }
        public required int[] DirectoryLength { get; init; }
        public required int[] DirectoryEntryIndex { get; init; }
        public required int[] EntryDirectory { get; init; }
        public required bool[] DirectoryFailed { get; init; }
        public required long EstimatedBytes { get; init; }

        public int DirectoryCount => DirectoryStart.Length;

        public int DirectoryCountOf(int directory) => DirectoryLength[directory];
    }

    internal sealed class Slot
    {
        public required string Key { get; init; }
        public required string Root { get; init; }
        public required bool IncludeHidden { get; init; }
        public LocalDirectorySearchService.ScanTree? Tree { get; set; }
        public CompactIndex? Index { get; set; }
        public readonly SemaphoreSlim Owner = new(1, 1);
        public FileSystemWatcher? Watcher;
        public LinkedListNode<string>? LruNode;
        public long LastUsedAt = Environment.TickCount64;
        public volatile bool Stale;
        public volatile bool Closed;
        public int LeaseCount;
        public readonly ConcurrentQueue<FsChange> Pending = new();
        public int PendingCount;
        private readonly Dictionary<string, bool> _ignored = new(StringComparer.OrdinalIgnoreCase);

        internal void OnFsEvent(FsChange change)
        {
            if (Closed || Stale) return;
            if (change.Kind == FsChangeKind.Overflow)
            {
                Stale = true;
                return;
            }
            if (!IncludeHidden && change.Relative is not null && IsUnderHiddenTopFolder(change.Relative)) return;
            if (Interlocked.Increment(ref PendingCount) > 4_096)
            {
                Stale = true;
                return;
            }
            Pending.Enqueue(change);
        }

        private bool IsUnderHiddenTopFolder(string relative)
        {
            var separator = relative.IndexOf(Path.DirectorySeparatorChar);
            if (separator <= 0) return false;
            var top = relative[..separator];
            lock (_ignored)
            {
                if (_ignored.TryGetValue(top, out var hidden)) return hidden;
                try
                {
                    hidden = (File.GetAttributes(Path.Join(Root, top))
                        & (FileAttributes.Hidden | FileAttributes.System)) != 0;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
                {
                    hidden = false;
                }
                _ignored[top] = hidden;
                return hidden;
            }
        }

        public void Close()
        {
            Closed = true;
            Stale = true;
            try { Watcher?.Dispose(); } catch (Exception) { /* 释放监视句柄失败不影响淘汰。 */ }
            Watcher = null;
            Tree = null;
            Index = null;
            while (Pending.TryDequeue(out _)) { }
            PendingCount = 0;
        }
    }

    internal enum FsChangeKind : byte { Created, Deleted, Renamed, Overflow }

    internal readonly record struct FsChange(FsChangeKind Kind, string? Relative, string? OldRelative);

    internal sealed class Lease : IDisposable
    {
        private readonly Slot _slot;
        private bool _released;

        internal Lease(Slot slot)
        {
            _slot = slot;
            Tree = slot.Tree;
            Index = slot.Index;
        }

        internal LocalDirectorySearchService.ScanTree? Tree { get; }

        internal CompactIndex? Index { get; private set; }

        internal void PublishIndex()
        {
            if (_slot.Closed || _slot.Stale || _slot.Tree is null) return;
            var built = CompactIndexBuilder.FromTree(_slot.Root, _slot.IncludeHidden, _slot.Tree);
            if (built is null) return;
            if (built.Entries.Length > MaxEntries || built.EstimatedBytes > MaxBytes) return;
            lock (Gate)
            {
                if (_slot.Closed || _slot.Stale) return;
                ReplaceIndexLocked(_slot, built);
                _slot.Tree = null;
                Index = built;
            }
        }

        internal void Discard() => Drop(_slot);

        public void Dispose()
        {
            if (_released) return;
            _released = true;
            lock (Gate)
            {
                _slot.LeaseCount = Math.Max(0, _slot.LeaseCount - 1);
                _slot.LastUsedAt = Environment.TickCount64;
                TouchLruLocked(_slot);
                EvictToCapLocked(keep: null);
            }
            _slot.Owner.Release();
        }
    }

    /// <summary>独占取得可复用的目录树或内存索引；不适合缓存时返回 null。</summary>
    internal static Lease? Acquire(string root, bool includeHidden, CancellationToken token)
        => Acquire(root, includeHidden, token, retries: 2);

    private static Lease? Acquire(string root, bool includeHidden, CancellationToken token, int retries)
    {
        Slot slot;
        lock (Gate)
        {
            EvictIdleLocked();
            EvictToCapLocked(keep: null);
            var key = Key(root, includeHidden);
            if (Slots.TryGetValue(key, out var current) && !current.Closed && !current.Stale)
            {
                slot = current;
            }
            else
            {
                if (current is not null) DropLocked(current);
                var created = Create(root, includeHidden);
                if (created is null) return null;
                slot = created;
                Slots[key] = slot;
                slot.LruNode = Lru.AddFirst(key);
                EnsureIdleTimerLocked();
            }
            slot.LeaseCount++;
            slot.LastUsedAt = Environment.TickCount64;
            TouchLruLocked(slot);
        }

        try
        {
            if (!slot.Owner.Wait(200, token))
            {
                lock (Gate) slot.LeaseCount = Math.Max(0, slot.LeaseCount - 1);
                return null;
            }
        }
        catch (OperationCanceledException)
        {
            lock (Gate) slot.LeaseCount = Math.Max(0, slot.LeaseCount - 1);
            return null;
        }

        if (slot.Closed || slot.Stale)
        {
            slot.Owner.Release();
            lock (Gate)
            {
                slot.LeaseCount = Math.Max(0, slot.LeaseCount - 1);
                DropLocked(slot);
            }
            return retries > 0 ? Acquire(root, includeHidden, token, retries - 1) : null;
        }

        if (slot.Index is not null)
        {
            ApplyPending(slot);
            if (slot.Stale)
            {
                slot.Owner.Release();
                lock (Gate)
                {
                    slot.LeaseCount = Math.Max(0, slot.LeaseCount - 1);
                    DropLocked(slot);
                }
                return retries > 0 ? Acquire(root, includeHidden, token, retries - 1) : null;
            }
        }

        return new Lease(slot);
    }

    internal static void Invalidate()
    {
        lock (Gate)
        {
            foreach (var slot in Slots.Values.ToArray()) DropLocked(slot);
            Slots.Clear();
            Lru.Clear();
            _totalEntries = 0;
            _totalBytes = 0;
        }
    }

    /// <summary>测试用：模拟 FileSystemWatcher 缓冲区溢出。</summary>
    internal static void SimulateWatcherOverflow()
    {
        lock (Gate)
        {
            foreach (var slot in Slots.Values) slot.Stale = true;
        }
    }

    internal static int CachedRootCount
    {
        get { lock (Gate) return Slots.Count; }
    }

    internal static int CachedEntryCount
    {
        get { lock (Gate) return _totalEntries; }
    }

    internal static bool ExceedsByteBudget(int entries)
        => EstimateBytes(entries, averageNameChars: 24) > MaxBytes;

    internal static long EstimateBytes(int entries, int averageNameChars)
        => 256L + entries * (48L + 26L + averageNameChars * 2L);

    private static void ApplyPending(Slot slot)
    {
        if (slot.Index is null || slot.Stale) return;
        var changes = new List<FsChange>();
        while (slot.Pending.TryDequeue(out var change))
        {
            Interlocked.Decrement(ref slot.PendingCount);
            changes.Add(change);
        }
        if (changes.Count == 0) return;

        try
        {
            var editor = CompactIndexBuilder.MutableIndex.FromCompact(slot.Root, slot.IncludeHidden, slot.Index);
            foreach (var change in changes)
            {
                if (slot.Stale) return;
                switch (change.Kind)
                {
                    case FsChangeKind.Created:
                        if (change.Relative is null) { slot.Stale = true; return; }
                        if (!editor.TryAddPath(change.Relative)) { slot.Stale = true; return; }
                        break;
                    case FsChangeKind.Deleted:
                        if (change.Relative is null) { slot.Stale = true; return; }
                        editor.RemovePath(change.Relative);
                        break;
                    case FsChangeKind.Renamed:
                        if (change.Relative is null || change.OldRelative is null) { slot.Stale = true; return; }
                        editor.RemovePath(change.OldRelative);
                        if (!editor.TryAddPath(change.Relative)) { slot.Stale = true; return; }
                        break;
                    case FsChangeKind.Overflow:
                        slot.Stale = true;
                        return;
                }
            }
            var rebuilt = editor.Build();
            if (rebuilt is null) { slot.Stale = true; return; }
            if (rebuilt.Entries.Length > MaxEntries || rebuilt.EstimatedBytes > MaxBytes)
            {
                slot.Stale = true;
                return;
            }
            lock (Gate)
            {
                if (slot.Closed || slot.Stale) return;
                ReplaceIndexLocked(slot, rebuilt);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException
            or ArgumentException or NotSupportedException)
        {
            slot.Stale = true;
        }
    }

    private static void ReplaceIndexLocked(Slot slot, CompactIndex built)
    {
        if (slot.Index is { } previous)
        {
            _totalEntries -= previous.Entries.Length;
            _totalBytes -= previous.EstimatedBytes;
        }
        slot.Index = built;
        _totalEntries += built.Entries.Length;
        _totalBytes += built.EstimatedBytes;
        EvictToCapLocked(slot);
    }

    private static void EvictToCapLocked(Slot? keep)
    {
        var maxEntries = MaxEntries;
        var maxBytes = MaxBytes;
        var node = Lru.Last;
        while (node is not null && (_totalEntries > maxEntries || _totalBytes > maxBytes))
        {
            var previous = node.Previous;
            if (Slots.TryGetValue(node.Value, out var victim)
                && !ReferenceEquals(victim, keep)
                && victim.LeaseCount == 0)
            {
                DropLocked(victim);
            }
            node = previous;
        }
    }

    private static void EvictIdleLocked()
    {
        var idleMs = IdleTtl.TotalMilliseconds;
        if (idleMs <= 0) return;
        var now = Environment.TickCount64;
        foreach (var slot in Slots.Values.ToArray())
        {
            if (slot.LeaseCount == 0 && now - slot.LastUsedAt >= idleMs) DropLocked(slot);
        }
    }

    private static void EnsureIdleTimerLocked()
    {
        IdleTimer ??= new Timer(_ =>
        {
            lock (Gate) EvictIdleLocked();
        }, null, TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(1));
    }

    private static void TouchLruLocked(Slot slot)
    {
        if (slot.LruNode is null || slot.LruNode.List is null) return;
        Lru.Remove(slot.LruNode);
        Lru.AddFirst(slot.LruNode);
    }

    private static void Drop(Slot slot)
    {
        lock (Gate) DropLocked(slot);
    }

    private static void DropLocked(Slot slot)
    {
        if (!Slots.ContainsKey(slot.Key) && slot.Closed) return;
        if (slot.Index is { } index)
        {
            _totalEntries -= index.Entries.Length;
            _totalBytes -= index.EstimatedBytes;
            if (_totalEntries < 0) _totalEntries = 0;
            if (_totalBytes < 0) _totalBytes = 0;
        }
        if (slot.LruNode is { List: not null }) Lru.Remove(slot.LruNode);
        slot.LruNode = null;
        Slots.Remove(slot.Key);
        slot.Close();
    }

    private static Slot? Create(string root, bool includeHidden)
    {
        // 只缓存本地固定磁盘：监视句柄会妨碍弹出移动盘，网络盘的通知也不可靠。
        if (root.StartsWith(@"\\", StringComparison.Ordinal)) return null;
        FileSystemWatcher? watcher = null;
        try
        {
            var drive = Path.GetPathRoot(root);
            if (string.IsNullOrEmpty(drive) || new DriveInfo(drive).DriveType != DriveType.Fixed) return null;

            var slot = new Slot
            {
                Key = Key(root, includeHidden),
                Root = root,
                IncludeHidden = includeHidden,
                Tree = new LocalDirectorySearchService.ScanTree(root, includeHidden),
            };
            // 监视句柄开在卷根上：开在子目录上会让它的上级目录无法改名或删除。
            var scope = root[drive.Length..].Trim(Path.DirectorySeparatorChar);
            string? Relativize(string? name)
            {
                if (name is null) return null;
                if (scope.Length == 0) return name;
                if (name.Length > scope.Length)
                {
                    if (name[scope.Length] == Path.DirectorySeparatorChar
                        && name.StartsWith(scope, StringComparison.OrdinalIgnoreCase))
                    {
                        return name[(scope.Length + 1)..];
                    }
                    return null;
                }
                if (scope.StartsWith(name, StringComparison.OrdinalIgnoreCase)
                    && (name.Length == scope.Length || scope[name.Length] == Path.DirectorySeparatorChar))
                {
                    slot.Stale = true;
                }
                return null;
            }

            void Report(FsChangeKind kind, string? name, string? oldName = null)
            {
                if (slot.Stale || slot.Closed) return;
                var relative = Relativize(name);
                var oldRelative = oldName is null ? null : Relativize(oldName);
                if (kind == FsChangeKind.Renamed)
                {
                    if (relative is null && oldRelative is null) return;
                    if (relative is null || oldRelative is null)
                    {
                        slot.Stale = true;
                        return;
                    }
                    slot.OnFsEvent(new FsChange(kind, relative, oldRelative));
                    return;
                }
                if (relative is null) return;
                slot.OnFsEvent(new FsChange(kind, relative, null));
            }

            watcher = new FileSystemWatcher(drive)
            {
                IncludeSubdirectories = true,
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName,
                InternalBufferSize = 64 * 1024,
            };
            watcher.Created += (_, e) => Report(FsChangeKind.Created, e.Name);
            watcher.Deleted += (_, e) => Report(FsChangeKind.Deleted, e.Name);
            watcher.Renamed += (_, e) => Report(FsChangeKind.Renamed, e.Name, e.OldName);
            watcher.Error += (_, _) => slot.OnFsEvent(new FsChange(FsChangeKind.Overflow, null, null));
            watcher.EnableRaisingEvents = true;
            slot.Watcher = watcher;
            return slot;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException
            or ArgumentException or NotSupportedException or System.ComponentModel.Win32Exception)
        {
            watcher?.Dispose();
            return null;
        }
    }

    private static string Key(string root, bool includeHidden)
        => includeHidden ? root + "\nH" : root;

    private static int ResolveMaxEntries()
    {
        try
        {
            var value = AppSettings.Current.LocalSearchIndexMaxEntries;
            return value > 0 ? value : DefaultMaxEntries;
        }
        catch (Exception)
        {
            return DefaultMaxEntries;
        }
    }

    private static long ResolveMaxBytes()
    {
        try
        {
            var value = AppSettings.Current.LocalSearchIndexMaxBytes;
            return value > 0 ? value : DefaultMaxBytes;
        }
        catch (Exception)
        {
            return DefaultMaxBytes;
        }
    }

    private static int ResolveIdleMinutes()
    {
        try
        {
            var value = AppSettings.Current.LocalSearchIndexIdleMinutes;
            return value > 0 ? value : DefaultIdleMinutes;
        }
        catch (Exception)
        {
            return DefaultIdleMinutes;
        }
    }

    private static class CompactIndexBuilder
    {
        public static CompactIndex? FromTree(
            string root, bool includeHidden, LocalDirectorySearchService.ScanTree tree)
        {
            var directories = tree.Directories;
            if (directories.Count == 0) return null;
            for (var i = 0; i < directories.Count; i++)
            {
                if (directories[i].Entries is null) return null;
            }

            var mutable = new MutableIndex(root, includeHidden);
            var pathToDir = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase)
            {
                [Normalize(root)] = 0,
            };

            for (var dir = 0; dir < directories.Count; dir++)
            {
                var directory = directories[dir];
                if (!pathToDir.TryGetValue(Normalize(directory.FullPath), out var dirIndex)) return null;
                mutable.SetFailed(dirIndex, directory.Failed);
                foreach (var entry in directory.Entries!)
                {
                    mutable.AddKnown(dirIndex, entry.Name, entry.Size, entry.ModifiedTicks, entry.Kind);
                    if (IsPlainDirectory(entry.Kind))
                    {
                        var childRel = mutable.RelativeOf(dirIndex, entry.Name);
                        var childIndex = mutable.EnsureDirectory(childRel);
                        pathToDir[Normalize(Path.Join(directory.FullPath, entry.Name))] = childIndex;
                    }
                }
            }
            return mutable.Build();
        }

        internal sealed class MutableIndex
        {
            private readonly string _root;
            private readonly bool _includeHidden;
            private readonly EnumerationOptions _options;
            private readonly List<MutableDir> _dirs = new();
            private readonly Dictionary<string, int> _dirByRelative = new(StringComparer.OrdinalIgnoreCase);

            public MutableIndex(string root, bool includeHidden)
            {
                _root = root;
                _includeHidden = includeHidden;
                _options = LocalDirectorySearchService.CreateEnumerationOptions(includeHidden);
                _dirs.Add(new MutableDir(string.Empty));
                _dirByRelative[string.Empty] = 0;
            }

            public static MutableIndex FromCompact(
                string root, bool includeHidden, CompactIndex index)
            {
                var mutable = new MutableIndex(root, includeHidden);
                var relatives = new string[index.DirectoryCount];
                relatives[0] = string.Empty;
                for (var dir = 0; dir < index.DirectoryCount; dir++)
                {
                    if (dir > 0)
                    {
                        var parentEntry = index.DirectoryEntryIndex[dir];
                        var parentDir = index.EntryDirectory[parentEntry];
                        relatives[dir] = Combine(relatives[parentDir], index.Entries[parentEntry].Name);
                        mutable.EnsureDirectory(relatives[dir]);
                    }
                    mutable.SetFailed(dir, index.DirectoryFailed[dir]);
                    var start = index.DirectoryStart[dir];
                    var length = index.DirectoryLength[dir];
                    for (var i = 0; i < length; i++)
                    {
                        var entry = index.Entries[start + i];
                        mutable.AddKnown(dir, entry.Name, entry.Size, entry.ModifiedTicks, entry.Kind);
                    }
                }
                return mutable;
            }

            public void SetFailed(int directory, bool failed) => _dirs[directory].Failed = failed;

            public void AddKnown(
                int directory, string name, long size, long modifiedTicks,
                LocalDirectorySearchService.EntryKind kind)
            {
                _dirs[directory].Entries.Add(new MutableEntry(name, size, modifiedTicks, kind));
            }

            public int EnsureDirectory(string relative)
            {
                relative = TrimRelative(relative);
                if (_dirByRelative.TryGetValue(relative, out var existing)) return existing;
                var index = _dirs.Count;
                _dirs.Add(new MutableDir(relative));
                _dirByRelative[relative] = index;
                return index;
            }

            public string RelativeOf(int directory, string name)
            {
                var prefix = _dirs[directory].Relative;
                return prefix.Length == 0 ? name : prefix + "\\" + name;
            }

            public bool TryAddPath(string relative)
            {
                relative = TrimRelative(relative);
                if (relative.Length == 0) return true;
                var full = Path.Join(_root, relative);
                FileAttributes attributes;
                try
                {
                    attributes = File.GetAttributes(full);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException
                    or ArgumentException or NotSupportedException)
                {
                    RemovePath(relative);
                    return true;
                }

                if (!_includeHidden && (attributes & (FileAttributes.Hidden | FileAttributes.System)) != 0)
                {
                    RemovePath(relative);
                    return true;
                }

                var parentRel = ParentRelative(relative);
                if (!_dirByRelative.ContainsKey(parentRel))
                {
                    if (parentRel.Length > 0 && !TryAddPath(parentRel)) return false;
                    if (!_dirByRelative.ContainsKey(parentRel)) return false;
                }

                var parentDir = _dirByRelative[parentRel];
                var name = Path.GetFileName(relative);
                RemoveChild(parentDir, name);

                var isDirectory = (attributes & FileAttributes.Directory) != 0;
                var isLink = (attributes & FileAttributes.ReparsePoint) != 0;
                var kind = !isDirectory
                    ? LocalDirectorySearchService.EntryKind.File
                    : isLink
                        ? LocalDirectorySearchService.EntryKind.Directory | LocalDirectorySearchService.EntryKind.Link
                        : LocalDirectorySearchService.EntryKind.Directory;

                long size = 0;
                long ticks = DateTime.UnixEpoch.Ticks;
                try
                {
                    if (!isDirectory)
                    {
                        var info = new FileInfo(full);
                        size = info.Exists ? info.Length : 0;
                        ticks = info.LastWriteTimeUtc.Ticks;
                    }
                    else
                    {
                        ticks = Directory.GetLastWriteTimeUtc(full).Ticks;
                    }
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    ticks = DateTime.UtcNow.Ticks;
                }

                AddKnown(parentDir, name, size, ticks, kind);
                if (isDirectory && !isLink)
                {
                    var childDir = EnsureDirectory(relative);
                    _dirs[childDir].Entries.Clear();
                    if (!ScanDirectoryInto(childDir, full, relative)) return false;
                }
                return true;
            }

            public void RemovePath(string relative)
            {
                relative = TrimRelative(relative);
                if (relative.Length == 0) return;
                var parentRel = ParentRelative(relative);
                if (!_dirByRelative.TryGetValue(parentRel, out var parentDir)) return;
                RemoveChild(parentDir, Path.GetFileName(relative));
            }

            public CompactIndex? Build()
            {
                // 按广度优先重排目录，保证与磁盘扫描相同的目录顺序。
                var order = new List<int> { 0 };
                var seen = new HashSet<int> { 0 };
                for (var cursor = 0; cursor < order.Count; cursor++)
                {
                    var dir = order[cursor];
                    foreach (var entry in _dirs[dir].Entries)
                    {
                        if (!IsPlainDirectory(entry.Kind)) continue;
                        var childRel = RelativeOf(dir, entry.Name);
                        if (!_dirByRelative.TryGetValue(childRel, out var child)) continue;
                        if (seen.Add(child)) order.Add(child);
                    }
                }

                var remapDir = new int[_dirs.Count];
                Array.Fill(remapDir, -1);
                for (var i = 0; i < order.Count; i++) remapDir[order[i]] = i;

                var entries = new List<CompactEntry>();
                var starts = new int[order.Count];
                var lengths = new int[order.Count];
                var dirEntries = new int[order.Count];
                var failed = new bool[order.Count];
                var entryDirectory = new List<int>();
                var entryIndexByDir = new int[order.Count];
                entryIndexByDir[0] = -1;

                for (var newDir = 0; newDir < order.Count; newDir++)
                {
                    var oldDir = order[newDir];
                    starts[newDir] = entries.Count;
                    failed[newDir] = _dirs[oldDir].Failed;
                    dirEntries[newDir] = entryIndexByDir[newDir];
                    var parentIndex = newDir == 0 ? -1 : entryIndexByDir[newDir];
                    foreach (var entry in _dirs[oldDir].Entries)
                    {
                        entries.Add(new CompactEntry(
                            entry.Name, parentIndex, entry.Size, entry.ModifiedTicks, entry.Kind));
                        entryDirectory.Add(newDir);
                        if (IsPlainDirectory(entry.Kind))
                        {
                            var childRel = RelativeOf(oldDir, entry.Name);
                            if (_dirByRelative.TryGetValue(childRel, out var childOld)
                                && remapDir[childOld] >= 0)
                            {
                                entryIndexByDir[remapDir[childOld]] = entries.Count - 1;
                            }
                        }
                    }
                    lengths[newDir] = entries.Count - starts[newDir];
                }

                var array = entries.ToArray();
                var nameChars = 0;
                foreach (var entry in array) nameChars += entry.Name.Length;
                var average = array.Length == 0 ? 0 : Math.Max(1, nameChars / array.Length);
                return new CompactIndex
                {
                    Entries = array,
                    DirectoryStart = starts,
                    DirectoryLength = lengths,
                    DirectoryEntryIndex = dirEntries,
                    EntryDirectory = entryDirectory.ToArray(),
                    DirectoryFailed = failed,
                    EstimatedBytes = EstimateBytes(array.Length, average) + starts.Length * 32L,
                };
            }

            private bool ScanDirectoryInto(int directory, string fullPath, string relative)
            {
                var entries = LocalDirectorySearchService.ReadDirectory(
                    fullPath, _options, CancellationToken.None, out var failed);
                if (entries is null) return false;
                SetFailed(directory, failed);
                foreach (var entry in entries)
                {
                    AddKnown(directory, entry.Name, entry.Size, entry.ModifiedTicks, entry.Kind);
                    if (IsPlainDirectory(entry.Kind))
                    {
                        var childRel = Combine(relative, entry.Name);
                        var childDir = EnsureDirectory(childRel);
                        if (!ScanDirectoryInto(childDir, Path.Join(fullPath, entry.Name), childRel)) return false;
                    }
                }
                return true;
            }

            private void RemoveChild(int directory, string name)
            {
                var entries = _dirs[directory].Entries;
                for (var i = 0; i < entries.Count; i++)
                {
                    if (!string.Equals(entries[i].Name, name, StringComparison.OrdinalIgnoreCase)) continue;
                    var removed = entries[i];
                    entries.RemoveAt(i);
                    if (IsPlainDirectory(removed.Kind))
                    {
                        DropDirectory(RelativeOf(directory, removed.Name));
                    }
                    return;
                }
            }

            private void DropDirectory(string relative)
            {
                relative = TrimRelative(relative);
                if (!_dirByRelative.TryGetValue(relative, out var dir)) return;
                foreach (var entry in _dirs[dir].Entries.ToArray())
                {
                    if (IsPlainDirectory(entry.Kind)) DropDirectory(RelativeOf(dir, entry.Name));
                }
                _dirByRelative.Remove(relative);
                _dirs[dir].Entries.Clear();
                _dirs[dir].Dropped = true;
            }

            private static bool IsPlainDirectory(LocalDirectorySearchService.EntryKind kind)
                => (kind & LocalDirectorySearchService.EntryKind.Directory) != 0
                   && (kind & LocalDirectorySearchService.EntryKind.Link) == 0;

            private static string ParentRelative(string relative)
            {
                var separator = relative.LastIndexOf('\\');
                return separator < 0 ? string.Empty : relative[..separator];
            }

            private static string TrimRelative(string relative)
                => relative.Replace('/', '\\').Trim('\\');

            private static string Combine(string prefix, string name)
                => prefix.Length == 0 ? name : prefix + "\\" + name;
        }

        private sealed class MutableDir(string relative)
        {
            public string Relative { get; } = relative;
            public bool Failed;
            public bool Dropped;
            public List<MutableEntry> Entries { get; } = new();
        }

        private readonly record struct MutableEntry(
            string Name,
            long Size,
            long ModifiedTicks,
            LocalDirectorySearchService.EntryKind Kind);

        private static bool IsPlainDirectory(LocalDirectorySearchService.EntryKind kind)
            => (kind & LocalDirectorySearchService.EntryKind.Directory) != 0
               && (kind & LocalDirectorySearchService.EntryKind.Link) == 0;

        private static string Normalize(string path)
            => Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar);
    }
}
