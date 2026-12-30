using System.IO;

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
/// </summary>
public static class DirectoryCleanupService
{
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

        var largestCount = Math.Clamp(options.LargestCount, 1, 500);
        var staleDays = Math.Clamp(options.StaleDays, 1, 36500);
        var staleLimit = Math.Clamp(options.StaleLimit, 1, 10000);
        var scannedAt = DateTime.Now;
        var cutoff = scannedAt.AddDays(-staleDays);
        var sizeThresholds = options.SizeThresholds.Distinct().ToArray();
        var sizeTotals = new CleanupTotal[sizeThresholds.Length];
        var ageThresholds = options.AgeThresholds.Distinct().ToArray();
        var ageCutoffs = ageThresholds.Select(days => scannedAt.AddDays(-days)).ToArray();
        var ageTotals = new CleanupTotal[ageThresholds.Length];
        var tree = options.CollapseEmptyFolders && options.Recursive
            ? new Dictionary<string, FolderNode>(StringComparer.OrdinalIgnoreCase)
            : null;

        var emptyFolders = new List<CleanupEntry>();
        var largestFiles = new List<CleanupEntry>();
        var staleFiles = new List<CleanupEntry>();
        var pending = new Stack<DirectoryInfo>();
        pending.Push(rootDirectory);

        var fileCount = 0;
        var folderCount = 0;
        var skippedCount = 0;
        var staleFileCount = 0;
        long totalSize = 0;
        long staleTotalSize = 0;
        var scannedCount = 0;

        while (pending.Count > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var directory = pending.Pop();
            FolderNode? node = null;
            tree?.TryGetValue(directory.FullName, out node);

            FileSystemInfo[] items;
            try
            {
                items = directory.GetFileSystemInfos();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException
                or System.Security.SecurityException)
            {
                // 读不到就不建议删这里的上级目录：里面可能还有东西。
                skippedCount++;
                continue;
            }

            if (node is not null) node.Readable = true;

            if (items.Length == 0 && !PathsEqual(directory.FullName, root))
            {
                var attributes = SafeAttributes(directory);
                if (options.IncludeHidden || !IsHiddenOrSystem(attributes))
                {
                    emptyFolders.Add(new CleanupEntry(
                        directory.FullName,
                        Path.GetRelativePath(root, directory.FullName),
                        0,
                        SafeLastWriteTime(directory)));
                }
            }

            foreach (var info in items)
            {
                cancellationToken.ThrowIfCancellationRequested();
                scannedCount++;
                if (scannedCount % 500 == 0) progress?.Report(scannedCount);

                var attributes = SafeAttributes(info);
                var isReparsePoint = attributes.HasFlag(FileAttributes.ReparsePoint);
                var isHidden = IsHiddenOrSystem(attributes);

                if (info is DirectoryInfo childDirectory)
                {
                    folderCount++;
                    if (isReparsePoint && node is not null) node.HasContent = true;
                    if (options.Recursive && !isReparsePoint)
                    {
                        pending.Push(childDirectory);
                        if (tree is not null)
                        {
                            var child = new FolderNode(childDirectory, node,
                                options.IncludeHidden || !IsHiddenOrSystem(attributes));
                            tree[childDirectory.FullName] = child;
                            node?.Children.Add(child);
                        }
                    }
                    else if (!options.Recursive && !isReparsePoint)
                    {
                        // 不递归时子目录不会被弹出，但顶层空目录仍要能报出来。
                        AddIfEmpty(emptyFolders, childDirectory, root,
                            options.IncludeHidden, ref skippedCount);
                    }
                    continue;
                }

                if (node is not null) node.HasContent = true;
                if (info is not FileInfo file) continue;

                fileCount++;
                long size;
                try
                {
                    size = file.Length;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    size = 0;
                    skippedCount++;
                }
                totalSize += size;

                var modified = SafeLastWriteTime(file);

                // 隐藏项和联接不可选，也不会出现在超期/大文件列表里，
                // 所以不计入可清理的超期数量和大小，避免“统计 4 个、列表只有 3 个”。
                if (isReparsePoint || (isHidden && !options.IncludeHidden)) continue;

                var entry = new CleanupEntry(
                    file.FullName,
                    Path.GetRelativePath(root, file.FullName),
                    size,
                    modified);

                for (var i = 0; i < sizeThresholds.Length; i++)
                {
                    if (size >= sizeThresholds[i]) sizeTotals[i] = sizeTotals[i].Plus(size);
                }
                for (var i = 0; i < ageCutoffs.Length; i++)
                {
                    if (modified != DateTime.MinValue && modified < ageCutoffs[i])
                        ageTotals[i] = ageTotals[i].Plus(size);
                }

                if (modified != DateTime.MinValue && modified < cutoff)
                {
                    staleFileCount++;
                    staleTotalSize += size;
                    staleFiles.Add(entry);
                    // 超出上限时留下最旧的。
                    if (staleFiles.Count > staleLimit * 2) KeepOldest(staleFiles, staleLimit);
                }

                largestFiles.Add(entry);
                // 只保留最大的若干项，避免全盘扫描时把每个文件都留在内存里。
                if (largestFiles.Count > largestCount * 4)
                {
                    largestFiles.Sort((left, right) => right.Size.CompareTo(left.Size));
                    largestFiles.RemoveRange(largestCount, largestFiles.Count - largestCount);
                }
            }
        }

        progress?.Report(scannedCount);
        largestFiles.Sort((left, right) => right.Size.CompareTo(left.Size));
        if (largestFiles.Count > largestCount)
        {
            largestFiles.RemoveRange(largestCount, largestFiles.Count - largestCount);
        }
        KeepOldest(staleFiles, staleLimit);
        if (tree is not null) emptyFolders = CollapseEmpty(tree.Values, root);
        emptyFolders.Sort((left, right) =>
            StringComparer.OrdinalIgnoreCase.Compare(left.RelativePath, right.RelativePath));

        return new CleanupResult(
            root, scannedAt, emptyFolders, largestFiles, staleFiles,
            fileCount, folderCount, totalSize, skippedCount,
            staleFileCount, staleTotalSize)
        {
            SizeTotals = sizeThresholds.Select((key, i) => (key, i)).ToDictionary(p => p.key, p => sizeTotals[p.i]),
            AgeTotals = ageThresholds.Select((key, i) => (key, i)).ToDictionary(p => p.key, p => ageTotals[p.i]),
        };
    }

    private static void KeepOldest(List<CleanupEntry> files, int limit)
    {
        files.Sort((left, right) => left.ModifiedAt.CompareTo(right.ModifiedAt));
        if (files.Count > limit) files.RemoveRange(limit, files.Count - limit);
    }

    private sealed class FolderNode(DirectoryInfo directory, FolderNode? parent, bool listable)
    {
        public DirectoryInfo Directory { get; } = directory;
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
    private static List<CleanupEntry> CollapseEmpty(IEnumerable<FolderNode> nodes, string root)
    {
        var ordered = nodes.OrderByDescending(node => node.Depth).ToList();
        foreach (var node in ordered)
        {
            node.Empty = node.Readable && node.Listable && !node.HasContent && node.Children.All(c => c.Empty);
            if (node.Empty) node.Nested = node.Children.Sum(c => c.Nested + 1);
        }
        return ordered
            .Where(node => node.Empty && node.Parent is not { Empty: true })
            .Select(node => new CleanupEntry(
                node.Directory.FullName,
                Path.GetRelativePath(root, node.Directory.FullName),
                0,
                SafeLastWriteTime(node.Directory)) { NestedCount = node.Nested })
            .ToList();
    }

    /// <summary>删除前复核：文件大小和修改时间没变，文件夹里仍然没有文件。</summary>
    public static bool IsUnchanged(CleanupEntry entry, bool isFolder, bool includeHidden)
    {
        try
        {
            if (isFolder)
            {
                var pending = new Stack<DirectoryInfo>();
                var top = new DirectoryInfo(entry.Path);
                if (!top.Exists || top.Attributes.HasFlag(FileAttributes.ReparsePoint)) return false;
                pending.Push(top);
                var seen = 0;
                while (pending.Count > 0)
                {
                    foreach (var info in pending.Pop().GetFileSystemInfos())
                    {
                        if (info is not DirectoryInfo child
                            || info.Attributes.HasFlag(FileAttributes.ReparsePoint)
                            || (!includeHidden && IsHiddenOrSystem(info.Attributes))
                            || ++seen > entry.NestedCount)
                        {
                            return false;
                        }
                        pending.Push(child);
                    }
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

    private static void AddIfEmpty(
        List<CleanupEntry> emptyFolders,
        DirectoryInfo directory,
        string root,
        bool includeHidden,
        ref int skippedCount)
    {
        FileSystemInfo[] children;
        try
        {
            children = directory.GetFileSystemInfos();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException
            or System.Security.SecurityException)
        {
            skippedCount++;
            return;
        }

        if (children.Length != 0) return;
        var attributes = SafeAttributes(directory);
        if (!includeHidden && IsHiddenOrSystem(attributes)) return;
        emptyFolders.Add(new CleanupEntry(
            directory.FullName,
            Path.GetRelativePath(root, directory.FullName),
            0,
            SafeLastWriteTime(directory)));
    }

    private static bool IsHiddenOrSystem(FileAttributes attributes)
        => (attributes & (FileAttributes.Hidden | FileAttributes.System)) != 0;

    private static FileAttributes SafeAttributes(FileSystemInfo info)
    {
        try { return info.Attributes; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return FileAttributes.Normal;
        }
    }

    private static DateTime SafeLastWriteTime(FileSystemInfo info)
    {
        try { return info.LastWriteTime; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return DateTime.MinValue;
        }
    }

    private static bool PathsEqual(string left, string right)
        => string.Equals(
            left.TrimEnd(Path.DirectorySeparatorChar),
            right.TrimEnd(Path.DirectorySeparatorChar),
            StringComparison.OrdinalIgnoreCase);
}
