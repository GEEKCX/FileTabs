using System.IO;
using System.IO.Enumeration;

namespace FileTabs;

public sealed record CleanupOptions(
    bool Recursive,
    bool IncludeHidden,
    int LargestCount,
    int StaleDays,
    int StaleLimit)
{
    /// <summary>只含子文件夹且子树全空的目录，合并成最上层一项。</summary>
    public bool CollapseEmptyFolders { get; init; }

    /// <summary>额外统计的大小门槛和天数，切换筛选时不必重扫。</summary>
    public IReadOnlyList<long> SizeThresholds { get; init; } = [];
    public IReadOnlyList<int> AgeThresholds { get; init; } = [];
}

public sealed record CleanupEntry(
    string Path,
    string RelativePath,
    long Size,
    DateTime ModifiedAt)
{
    /// <summary>合并进来的下层空文件夹数量。</summary>
    public int NestedCount { get; init; }
}

public readonly record struct CleanupTotal(int Count, long Size)
{
    public CleanupTotal Plus(long size) => new(Count + 1, Size + size);
    public CleanupTotal Minus(long size) => new(Math.Max(0, Count - 1), Math.Max(0, Size - size));
}

public sealed record CleanupResult(
    string Root,
    DateTime ScannedAt,
    IReadOnlyList<CleanupEntry> EmptyFolders,
    IReadOnlyList<CleanupEntry> LargestFiles,
    IReadOnlyList<CleanupEntry> StaleFiles,
    int FileCount,
    int FolderCount,
    long TotalSize,
    int SkippedCount,
    int StaleFileCount,
    long StaleTotalSize)
{
    /// <summary>各门槛下的完整数量和体积，不受列表上限影响。</summary>
    public IReadOnlyDictionary<long, CleanupTotal> SizeTotals { get; init; } = new Dictionary<long, CleanupTotal>();
    public IReadOnlyDictionary<int, CleanupTotal> AgeTotals { get; init; } = new Dictionary<int, CleanupTotal>();
}

/// <summary>
/// 目录清理的一次性扫描：空文件夹、最大的 N 个文件、超过指定天数的旧文件。
/// 与目录清单不同，这里为了准确判断“空”，始终读取隐藏/系统条目；
/// 隐藏开关只影响“是否把它们列成可删除项”。
/// 扫描用并行 FileSystemEnumerator 直接从 FileSystemEntry 读取字段，
/// 不构造 FileInfo/DirectoryInfo；树节点由枚举本目录的单一工作线程更新，
/// 目录全部枚举完成后再统一做自底向上的空目录折叠。
/// </summary>
public static class DirectoryCleanupService
{
    private static readonly EnumerationOptions WalkOptions = new()
    {
        RecurseSubdirectories = false,
        IgnoreInaccessible = false,
        AttributesToSkip = 0,
        ReturnSpecialDirectories = false,
        BufferSize = 64 * 1024,
    };

    public static CleanupResult Scan(
        string root,
        CleanupOptions options,
        CancellationToken cancellationToken = default,
        IProgress<int>? progress = null)
    {
        // 整个同步扫描都在后台 IO 线程模式下运行；using 配对恢复
        // 线程池线程原来的优先级。
        using var background = BackgroundIoScope.Enter();
        var rootDirectory = new DirectoryInfo(root);
        if (!rootDirectory.Exists)
        {
            throw new DirectoryNotFoundException($"目录不存在：{root}");
        }
        var rootPrefixLength = rootDirectory.FullName.Length;
        if (!rootDirectory.FullName.EndsWith(Path.DirectorySeparatorChar))
        {
            rootPrefixLength++;
        }

        var largestCount = Math.Clamp(options.LargestCount, 1, 500);
        var staleDays = Math.Clamp(options.StaleDays, 1, 36500);
        var staleLimit = Math.Clamp(options.StaleLimit, 1, 10000);
        var scannedAt = DateTime.Now;
        var cutoff = scannedAt.AddDays(-staleDays);
        var sizeThresholds = options.SizeThresholds.Distinct().ToArray();
        var ageThresholds = options.AgeThresholds.Distinct().ToArray();
        var ageCutoffs = ageThresholds.Select(days => scannedAt.AddDays(-days)).ToArray();
        var treeActive = options.CollapseEmptyFolders && options.Recursive;

        var state = new ScanState(
            root, rootPrefixLength, options, cancellationToken, progress, scannedAt, cutoff,
            sizeThresholds, ageThresholds, ageCutoffs,
            largestCount, staleLimit, treeActive);
        var rootWork = new WorkItem(
            rootDirectory.FullName, null, FileAttributes.Directory,
            DateTime.MinValue, IsRoot: true);
        ParallelDirectoryRunner.Run(
            rootWork,
            (work, enqueue) => state.ProcessDirectory(work, enqueue),
            cancellationToken);

        progress?.Report(state.Scanned);
        return state.BuildResult();
    }

    private readonly record struct FileCandidate(string FullPath, long Size, DateTime ModifiedAt);

    private sealed record WorkItem(
        string Path,
        FolderNode? Node,
        FileAttributes Attributes,
        DateTime LastWriteTime,
        bool IsRoot);

    private enum EmptyCheck
    {
        Empty,
        NotEmpty,
        Inaccessible,
    }

    private sealed class ScanState(
        string root,
        int rootPrefixLength,
        CleanupOptions options,
        CancellationToken token,
        IProgress<int>? progress,
        DateTime scannedAt,
        DateTime cutoff,
        long[] sizeThresholds,
        int[] ageThresholds,
        DateTime[] ageCutoffs,
        int largestCount,
        int staleLimit,
        bool treeActive)
    {
        private readonly object _mergeGate = new();
        private long _largestConsiderThreshold = long.MinValue;
        private long _staleConsiderThreshold = long.MaxValue;

        private readonly List<CleanupEntry> _emptyFolders = new();
        private readonly PriorityQueue<FileCandidate, FileCandidate> _largest = new(
            LargestWorstComparer.Instance);
        private readonly PriorityQueue<FileCandidate, FileCandidate> _stale = new(
            StaleWorstComparer.Instance);
        private readonly List<FolderNode> _nodes = new();
        private CleanupTotal[] _sizeTotals = new CleanupTotal[sizeThresholds.Length];
        private CleanupTotal[] _ageTotals = new CleanupTotal[ageThresholds.Length];

        private int _fileCount;
        private int _folderCount;
        private int _skippedCount;
        private int _staleFileCount;
        private int _scanned;
        private long _totalSize;
        private long _staleTotalSize;

        public int Scanned => Volatile.Read(ref _scanned);

        private string RelativePath(string fullPath) => fullPath[rootPrefixLength..];

        public void ProcessDirectory(WorkItem work, Action<WorkItem> enqueue)
        {
            token.ThrowIfCancellationRequested();
            try
            {
                using var reader = new CleanupReader(
                    work, rootPrefixLength, options, token, enqueue, this,
                    cutoff, sizeThresholds, ageCutoffs, treeActive);
                while (reader.MoveNext()) { }
                reader.FlushScanned();

                if (work.Node is not null) work.Node.Readable = true;
                if (reader.EntryCount == 0 && !work.IsRoot && !treeActive
                    && (options.IncludeHidden || !IsHiddenOrSystem(work.Attributes)))
                {
                    reader.EmptyEntries.Add(new CleanupEntry(
                        work.Path,
                        RelativePath(work.Path),
                        0,
                        work.LastWriteTime));
                }

                lock (_mergeGate)
                {
                    _fileCount += reader.Files;
                    _folderCount += reader.Folders;
                    _skippedCount += reader.Skipped;
                    _totalSize += reader.Bytes;
                    _staleFileCount += reader.StaleFileCount;
                    _staleTotalSize += reader.StaleBytes;
                    for (var index = 0; index < _sizeTotals.Length; index++)
                    {
                        var add = reader.SizeTotals[index];
                        var current = _sizeTotals[index];
                        _sizeTotals[index] = new CleanupTotal(
                            current.Count + add.Count, current.Size + add.Size);
                    }
                    for (var index = 0; index < _ageTotals.Length; index++)
                    {
                        var add = reader.AgeTotals[index];
                        var current = _ageTotals[index];
                        _ageTotals[index] = new CleanupTotal(
                            current.Count + add.Count, current.Size + add.Size);
                    }

                    _emptyFolders.AddRange(reader.EmptyEntries);
                    for (var index = 0; index < reader.Largest.Count; index++)
                    {
                        AddLargestLocked(reader.Largest[index]);
                    }
                    for (var index = 0; index < reader.Stale.Count; index++)
                    {
                        AddStaleLocked(reader.Stale[index]);
                    }
                    if (treeActive) _nodes.AddRange(reader.CreatedNodes);
                }
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException
                or System.Security.SecurityException)
            {
                // 读不到就不建议删这里的上级目录：里面可能还有东西。
                lock (_mergeGate) _skippedCount++;
            }
        }

        internal void AddScanned(int delta)
        {
            if (delta <= 0) return;
            var total = Interlocked.Add(ref _scanned, delta);
            var previous = total - delta;
            for (var mark = (previous / 500 + 1) * 500; mark <= total; mark += 500)
            {
                progress?.Report(mark);
                token.ThrowIfCancellationRequested();
            }
        }

        public bool ShouldConsiderLargest(long size)
            => size >= Volatile.Read(ref _largestConsiderThreshold);

        public bool ShouldConsiderStale(DateTime modified)
            => modified.Ticks <= Volatile.Read(ref _staleConsiderThreshold);

        private void AddLargestLocked(FileCandidate candidate)
        {
            if (_largest.Count < largestCount)
            {
                _largest.Enqueue(candidate, candidate);
            }
            else
            {
                var worst = _largest.Peek();
                if (LargestWorstComparer.Instance.Compare(candidate, worst) > 0)
                {
                    _largest.Dequeue();
                    _largest.Enqueue(candidate, candidate);
                }
            }
            if (_largest.Count >= largestCount)
            {
                Volatile.Write(ref _largestConsiderThreshold, _largest.Peek().Size);
            }
        }

        private void AddStaleLocked(FileCandidate candidate)
        {
            if (_stale.Count < staleLimit)
            {
                _stale.Enqueue(candidate, candidate);
            }
            else
            {
                var worst = _stale.Peek();
                if (StaleWorstComparer.Instance.Compare(candidate, worst) > 0)
                {
                    _stale.Dequeue();
                    _stale.Enqueue(candidate, candidate);
                }
            }
            if (_stale.Count >= staleLimit)
            {
                Volatile.Write(ref _staleConsiderThreshold, _stale.Peek().ModifiedAt.Ticks);
            }
        }

        public CleanupResult BuildResult()
        {
            var largest = new FileCandidate[_largest.Count];
            var largestIndex = 0;
            foreach (var item in _largest.UnorderedItems)
            {
                largest[largestIndex++] = item.Element;
            }
            Array.Sort(largest, static (left, right) =>
            {
                var compare = right.Size.CompareTo(left.Size);
                return compare != 0
                    ? compare
                    : StringComparer.OrdinalIgnoreCase.Compare(left.FullPath, right.FullPath);
            });
            var largestFiles = new List<CleanupEntry>(largest.Length);
            for (var index = 0; index < largest.Length; index++)
            {
                largestFiles.Add(ToEntry(largest[index]));
            }

            var stale = new FileCandidate[_stale.Count];
            var staleIndex = 0;
            foreach (var item in _stale.UnorderedItems)
            {
                stale[staleIndex++] = item.Element;
            }
            Array.Sort(stale, static (left, right) =>
            {
                var compare = left.ModifiedAt.CompareTo(right.ModifiedAt);
                return compare != 0
                    ? compare
                    : StringComparer.OrdinalIgnoreCase.Compare(left.FullPath, right.FullPath);
            });
            var staleFiles = new List<CleanupEntry>(stale.Length);
            for (var index = 0; index < stale.Length; index++)
            {
                staleFiles.Add(ToEntry(stale[index]));
            }

            var emptyFolders = treeActive
                ? CollapseEmpty(_nodes, rootPrefixLength)
                : _emptyFolders;
            emptyFolders.Sort((left, right) =>
                StringComparer.OrdinalIgnoreCase.Compare(
                    left.RelativePath, right.RelativePath));

            return new CleanupResult(
                root, scannedAt, emptyFolders, largestFiles, staleFiles,
                _fileCount, _folderCount, _totalSize, _skippedCount,
                _staleFileCount, _staleTotalSize)
            {
                SizeTotals = sizeThresholds
                    .Select((key, index) => (key, index))
                    .ToDictionary(pair => pair.key, pair => _sizeTotals[pair.index]),
                AgeTotals = ageThresholds
                    .Select((key, index) => (key, index))
                    .ToDictionary(pair => pair.key, pair => _ageTotals[pair.index]),
            };
        }

        private CleanupEntry ToEntry(FileCandidate candidate)
            => new(candidate.FullPath, RelativePath(candidate.FullPath),
                candidate.Size, candidate.ModifiedAt);
    }

    /// <summary>优先队列比较器：越差（越小/越新）的候选优先级越低，先被淘汰。</summary>
    private sealed class LargestWorstComparer : IComparer<FileCandidate>
    {
        public static readonly LargestWorstComparer Instance = new();

        public int Compare(FileCandidate left, FileCandidate right)
        {
            var compare = left.Size.CompareTo(right.Size);
            return compare != 0
                ? compare
                : StringComparer.OrdinalIgnoreCase.Compare(right.FullPath, left.FullPath);
        }
    }

    private sealed class StaleWorstComparer : IComparer<FileCandidate>
    {
        public static readonly StaleWorstComparer Instance = new();

        public int Compare(FileCandidate left, FileCandidate right)
        {
            var compare = left.ModifiedAt.CompareTo(right.ModifiedAt);
            return compare != 0
                ? -compare
                : StringComparer.OrdinalIgnoreCase.Compare(right.FullPath, left.FullPath);
        }
    }

    /// <summary>直接枚举一个目录的条目，不构造 FileSystemInfo。</summary>
    private sealed class CleanupReader(
        WorkItem work,
        int rootPrefixLength,
        CleanupOptions options,
        CancellationToken token,
        Action<WorkItem> enqueue,
        ScanState state,
        DateTime cutoff,
        long[] sizeThresholds,
        DateTime[] ageCutoffs,
        bool treeActive)
        : FileSystemEnumerator<bool>(work.Path, WalkOptions)
    {
        private int _seen;
        private int _pendingScanned;

        public int EntryCount { get; private set; }
        public int Files { get; private set; }
        public int Folders { get; private set; }
        public int Skipped { get; private set; }
        public int StaleFileCount { get; private set; }
        public long Bytes { get; private set; }
        public long StaleBytes { get; private set; }
        public CleanupTotal[] SizeTotals { get; } = new CleanupTotal[sizeThresholds.Length];
        public CleanupTotal[] AgeTotals { get; } = new CleanupTotal[ageCutoffs.Length];
        public List<CleanupEntry> EmptyEntries { get; } = new();
        public List<FileCandidate> Largest { get; } = new();
        public List<FileCandidate> Stale { get; } = new();
        public List<FolderNode> CreatedNodes { get; } = new();

        public void FlushScanned()
        {
            if (_pendingScanned == 0) return;
            var delta = _pendingScanned;
            _pendingScanned = 0;
            state.AddScanned(delta);
        }

        protected override bool ShouldIncludeEntry(ref FileSystemEntry entry)
        {
            if ((++_seen & 0x1F) == 0) token.ThrowIfCancellationRequested();
            EntryCount++;
            if (++_pendingScanned >= 128)
            {
                var delta = _pendingScanned;
                _pendingScanned = 0;
                state.AddScanned(delta);
            }

            var attributes = entry.Attributes;
            var isReparsePoint = (attributes & FileAttributes.ReparsePoint) != 0;
            var isHidden = IsHiddenOrSystem(attributes);

            if (entry.IsDirectory)
            {
                Folders++;
                if (isReparsePoint)
                {
                    if (work.Node is not null) work.Node.HasContent = true;
                    return false;
                }

                var fullPath = entry.ToFullPath();
                var lastWrite = entry.LastWriteTimeUtc.LocalDateTime;
                if (options.Recursive)
                {
                    if (treeActive)
                    {
                        var child = new FolderNode(
                            fullPath, work.Node,
                            options.IncludeHidden || !isHidden, lastWrite);
                        work.Node?.Children.Add(child);
                        CreatedNodes.Add(child);
                        enqueue(new WorkItem(
                            fullPath, child, attributes, lastWrite, IsRoot: false));
                    }
                    else
                    {
                        enqueue(new WorkItem(
                            fullPath, null, attributes, lastWrite, IsRoot: false));
                    }
                }
                else
                {
                    // 不递归时子目录不会被弹出，但顶层空目录仍要能报出来。
                    var empty = CheckDirectoryEmpty(fullPath);
                    if (empty == EmptyCheck.Inaccessible)
                    {
                        Skipped++;
                    }
                    else if (empty == EmptyCheck.Empty
                        && (options.IncludeHidden || !isHidden))
                    {
                        EmptyEntries.Add(new CleanupEntry(
                            fullPath,
                            RelativePath(fullPath),
                            0,
                            lastWrite));
                    }
                }
                return false;
            }

            if (work.Node is not null) work.Node.HasContent = true;
            Files++;
            long size = entry.Length;
            if (size < 0) size = 0;
            Bytes += size;
            var modified = entry.LastWriteTimeUtc.LocalDateTime;

            // 隐藏项和联接不可选，也不会出现在超期/大文件列表里，
            // 所以不计入可清理的超期数量和大小，避免“统计 4 个、列表只有 3 个”。
            if (isReparsePoint || (isHidden && !options.IncludeHidden))
            {
                return false;
            }

            for (var index = 0; index < sizeThresholds.Length; index++)
            {
                if (size >= sizeThresholds[index])
                {
                    SizeTotals[index] = SizeTotals[index].Plus(size);
                }
            }
            for (var index = 0; index < ageCutoffs.Length; index++)
            {
                if (modified != DateTime.MinValue && modified < ageCutoffs[index])
                {
                    AgeTotals[index] = AgeTotals[index].Plus(size);
                }
            }

            var isStale = modified != DateTime.MinValue && modified < cutoff;
            if (isStale)
            {
                StaleFileCount++;
                StaleBytes += size;
            }
            var addStale = isStale && state.ShouldConsiderStale(modified);
            var addLargest = state.ShouldConsiderLargest(size);
            if (!addStale && !addLargest) return false;

            var filePath = entry.ToFullPath();
            if (addStale) Stale.Add(new FileCandidate(filePath, size, modified));
            if (addLargest) Largest.Add(new FileCandidate(filePath, size, modified));
            return false;
        }

        private string RelativePath(string fullPath) => fullPath[rootPrefixLength..];

        protected override bool TransformEntry(ref FileSystemEntry entry) => true;
    }

    private static EmptyCheck CheckDirectoryEmpty(string path)
    {
        try
        {
            using var probe = new EmptyProbeEnumerator(path);
            return probe.MoveNext() ? EmptyCheck.NotEmpty : EmptyCheck.Empty;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException
            or System.Security.SecurityException)
        {
            return EmptyCheck.Inaccessible;
        }
    }

    private sealed class EmptyProbeEnumerator(string directory)
        : FileSystemEnumerator<bool>(directory, WalkOptions)
    {
        protected override bool ShouldIncludeEntry(ref FileSystemEntry entry) => true;
        protected override bool TransformEntry(ref FileSystemEntry entry) => true;
    }

    private sealed class FolderNode(
        string fullPath, FolderNode? parent, bool listable, DateTime lastWrite)
    {
        public string FullPath { get; } = fullPath;
        public DateTime LastWrite { get; } = lastWrite;
        public FolderNode? Parent { get; } = parent;
        public bool Listable { get; } = listable;
        public int Depth { get; } = (parent?.Depth ?? 0) + 1;
        public List<FolderNode> Children { get; } = new();
        public bool Readable { get; set; }
        public bool HasContent { get; set; }
        public bool Empty { get; set; }
        public int Nested { get; set; }
    }

    /// <summary>自底向上判断子树是否全空。读不到、含联接或含不可列出的隐藏目录都不算空。</summary>
    private static List<CleanupEntry> CollapseEmpty(
        IEnumerable<FolderNode> nodes, int rootPrefixLength)
    {
        var ordered = nodes.OrderByDescending(node => node.Depth).ToList();
        foreach (var node in ordered)
        {
            node.Empty = node.Readable && node.Listable && !node.HasContent
                && node.Children.All(c => c.Empty);
            if (node.Empty) node.Nested = node.Children.Sum(c => c.Nested + 1);
        }
        return ordered
            .Where(node => node.Empty && node.Parent is not { Empty: true })
            .Select(node => new CleanupEntry(
                node.FullPath,
                node.FullPath[rootPrefixLength..],
                0,
                node.LastWrite) { NestedCount = node.Nested })
            .ToList();
    }

    private sealed class FolderRecheckReader(
        string directory, bool includeHidden, List<string> children, int maxSeen)
        : FileSystemEnumerator<bool>(directory, WalkOptions)
    {
        public bool Valid { get; private set; } = true;
        public int Seen { get; private set; }

        protected override bool ShouldIncludeEntry(ref FileSystemEntry entry)
        {
            var attributes = entry.Attributes;
            if (!entry.IsDirectory
                || (attributes & FileAttributes.ReparsePoint) != 0
                || (!includeHidden && IsHiddenOrSystem(attributes))
                || ++Seen > maxSeen)
            {
                Valid = false;
                return false;
            }
            children.Add(entry.ToFullPath());
            return false;
        }

        protected override bool TransformEntry(ref FileSystemEntry entry) => true;
    }

    /// <summary>删除前复核：文件大小和修改时间没变，文件夹里仍然没有文件。</summary>
    public static bool IsUnchanged(CleanupEntry entry, bool isFolder, bool includeHidden)
    {
        try
        {
            if (isFolder)
            {
                if (!Directory.Exists(entry.Path)) return false;
                if (File.GetAttributes(entry.Path).HasFlag(FileAttributes.ReparsePoint))
                {
                    return false;
                }
                var pending = new Stack<string>();
                pending.Push(entry.Path);
                var seen = 0;
                while (pending.Count > 0)
                {
                    var children = new List<string>();
                    using var reader = new FolderRecheckReader(
                        pending.Pop(), includeHidden, children, entry.NestedCount - seen);
                    while (reader.MoveNext()) { }
                    if (!reader.Valid) return false;
                    seen += reader.Seen;
                    foreach (var child in children) pending.Push(child);
                }
                return true;
            }
            var file = new FileInfo(entry.Path);
            return file.Exists && file.Length == entry.Size && file.LastWriteTime == entry.ModifiedAt;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException
            or System.Security.SecurityException)
        {
            return false;
        }
    }

    private static bool IsHiddenOrSystem(FileAttributes attributes)
        => (attributes & (FileAttributes.Hidden | FileAttributes.System)) != 0;
}
