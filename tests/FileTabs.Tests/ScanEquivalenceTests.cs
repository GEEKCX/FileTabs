using System.Diagnostics;
using System.IO;
using FileTabs;

namespace FileTabs.Tests;

/// <summary>
/// 重构后的并行 FileSystemEnumerator 扫描与旧版单线程 DirectoryInfo 扫描的
/// 等价性对比，以及取消响应测试。所有数据都在临时目录内构造；目录联接在
/// 清理前先单独删除，绝不递归进入联接目标以外的地方。
/// </summary>
public sealed class ScanEquivalenceTests : IDisposable
{
    private readonly string _root = CreateTempRoot();
    private readonly string? _junction;
    private readonly string? _target;

    public ScanEquivalenceTests()
    {
        Directory.CreateDirectory(_root);

        // 通用混合树：空目录、隐藏文件/目录、陈旧文件、不同大小、目录联接。
        _target = Path.Combine(_root, "target");
        Directory.CreateDirectory(_target);
        File.WriteAllBytes(Path.Combine(_target, "targetFile.txt"), new byte[21]);

        var linkParent = Directory.CreateDirectory(Path.Combine(_root, "withLink")).FullName;
        _junction = Path.Combine(linkParent, "link");
        using (var process = Process.Start(new ProcessStartInfo(
                   "cmd.exe", $"/c mklink /J \"{_junction}\" \"{_target}\"")
               {
                   CreateNoWindow = true,
                   UseShellExecute = false,
                   RedirectStandardOutput = true,
                   RedirectStandardError = true,
               })!)
        {
            process.WaitForExit();
        }
        if (!Directory.Exists(_junction)) _junction = null;

        Directory.CreateDirectory(Path.Combine(_root, "emptyDir"));
        Directory.CreateDirectory(Path.Combine(_root, "top", "mid", "leaf"));
        Directory.CreateDirectory(Path.Combine(_root, "data"));
        Directory.CreateDirectory(Path.Combine(_root, "hiddenParent"));

        WriteFile("A.txt", 1, DateTime.Now);
        WriteFile("b.txt", 2, DateTime.Now);
        WriteFile("c.txt", 3, DateTime.Now);
        WriteFile("zero.txt", 0, DateTime.Now);
        WriteFile(Path.Combine("data", "fresh.txt"), 10, DateTime.Now);
        WriteFile(Path.Combine("data", "old.txt"), 33, new DateTime(2020, 1, 2, 8, 0, 0));
        WriteFile(Path.Combine("data", "oldest.log"), 77, new DateTime(2019, 5, 6, 9, 0, 0));

        var hiddenFile = WriteFile("hiddenFile.txt", 5, new DateTime(2018, 6, 7, 10, 0, 0));
        File.SetAttributes(hiddenFile, FileAttributes.Hidden);

        var hiddenEmpty = Directory.CreateDirectory(Path.Combine(_root, "hiddenEmpty")).FullName;
        File.SetAttributes(hiddenEmpty, FileAttributes.Hidden);
        var hiddenChild = Directory.CreateDirectory(
            Path.Combine(_root, "hiddenParent", "hiddenChild")).FullName;
        File.SetAttributes(hiddenChild, FileAttributes.Hidden);

        // 固定目录时间，避免两次扫描之间 NTFS 延迟刷新目录时间戳。
        var directoryTime = new DateTime(2021, 2, 3, 4, 5, 6, DateTimeKind.Utc);
        var directories = new[]
        {
            "emptyDir", "top", "top/mid", "top/mid/leaf", "data", "target",
            "withLink", "hiddenParent", "hiddenParent/hiddenChild", "hiddenEmpty",
        };
        for (var index = 0; index < directories.Length; index++)
        {
            var directory = Path.Combine(_root, directories[index]);
            Directory.SetLastWriteTimeUtc(directory, directoryTime.AddMinutes(index));
            Directory.SetCreationTimeUtc(directory, directoryTime.AddMinutes(index));
        }
    }

    private static string CreateTempRoot()
    {
        // 临时目录不落在 C 盘（满足任务的静默/磁盘约束）。
        var drive = Path.GetPathRoot(Environment.CurrentDirectory) ?? "D:\\";
        var root = Path.Combine(drive, "Temp", $"filetabs-scan-eq-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        return root;
    }

    private static void AssertTimestampClose(string relativePath, DateTime expected, DateTime actual)
    {
        // 旧 FileInfo/DirectoryInfo 属性 API 与 FindFirstFileExW 的时间戳精度
        // 允许 1 ms 内的取整差（尤其是重解析点元数据）。
        Assert.True(
            Math.Abs((expected - actual).TotalMilliseconds) <= 1.0,
            $"{relativePath}: expected {expected:O}, actual {actual:O}");
    }

    private string WriteFile(string relative, int size, DateTime modified)
    {
        var path = Path.Combine(_root, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, new byte[size]);
        File.SetLastWriteTime(path, modified);
        return path;
    }

    public void Dispose()
    {
        try
        {
            if (_junction is not null && Directory.Exists(_junction))
            {
                Directory.Delete(_junction, recursive: false);
            }
            foreach (var entry in Directory.EnumerateFileSystemEntries(
                         _root, "*", SearchOption.AllDirectories))
            {
                var attributes = File.GetAttributes(entry);
                if (attributes.HasFlag(FileAttributes.ReparsePoint)) continue;
                File.SetAttributes(entry, FileAttributes.Normal);
            }
            Directory.Delete(_root, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // 临时目录清理失败不影响断言结果。
        }
    }

    // ---------- 目录清单等价性 ----------

    [Fact]
    public void Inventory_MatchesLegacyScanAcrossOptions()
    {
        var optionSets = new[]
        {
            new InventoryOptions(true, true, true, false),
            new InventoryOptions(true, true, true, true),
            new InventoryOptions(false, true, true, false),
            new InventoryOptions(true, false, true, false),
            new InventoryOptions(true, true, false, true),
        };

        foreach (var options in optionSets)
        {
            var expected = LegacyInventory(_root, options);
            var actual = FolderInventoryService.Scan(_root, options);

            Assert.Equal(expected.FileCount, actual.FileCount);
            Assert.Equal(expected.FolderCount, actual.FolderCount);
            Assert.Equal(expected.TotalSize, actual.TotalSize);
            Assert.Equal(expected.SkippedCount, actual.SkippedCount);
            Assert.Equal(expected.Entries.Count, actual.Entries.Count);
            for (var index = 0; index < expected.Entries.Count; index++)
            {
                var left = expected.Entries[index];
                var right = actual.Entries[index];
                Assert.Equal(left.RelativePath, right.RelativePath);
                Assert.Equal(left.Name, right.Name);
                Assert.Equal(left.IsDirectory, right.IsDirectory);
                Assert.Equal(left.Size, right.Size);
                Assert.Equal(left.Extension, right.Extension);
                AssertTimestampClose(left.RelativePath, left.ModifiedAt, right.ModifiedAt);
                AssertTimestampClose(left.RelativePath, left.CreatedAt, right.CreatedAt);
            }
        }
    }

    [Fact]
    public void Inventory_ExportsEntriesInDeterministicRelativePathOrder()
    {
        var result = FolderInventoryService.Scan(
            _root, new InventoryOptions(true, true, true, false));

        var expected = result.Entries
            .OrderBy(entry => entry.RelativePath, StringComparer.OrdinalIgnoreCase)
            .ThenBy(entry => entry.RelativePath, StringComparer.Ordinal)
            .Select(entry => entry.RelativePath)
            .ToList();
        Assert.Equal(expected, result.Entries.Select(entry => entry.RelativePath).ToList());
    }

    // ---------- 目录清理等价性 ----------

    [Fact]
    public void Cleanup_MatchesLegacyScanAcrossOptions()
    {
        var optionSets = new[]
        {
            new CleanupOptions(true, false, 50, 30, 100) { CollapseEmptyFolders = true },
            new CleanupOptions(true, true, 50, 30, 100) { CollapseEmptyFolders = true },
            new CleanupOptions(true, false, 50, 30, 100),
            new CleanupOptions(true, true, 50, 30, 100),
            new CleanupOptions(false, false, 50, 30, 100),
            new CleanupOptions(false, true, 50, 30, 100),
            CleanupSelection.CreateOptions(true, false),
        };

        foreach (var options in optionSets)
        {
            var expected = LegacyCleanup(_root, options);
            var actual = DirectoryCleanupService.Scan(_root, options);

            Assert.Equal(expected.FileCount, actual.FileCount);
            Assert.Equal(expected.FolderCount, actual.FolderCount);
            Assert.Equal(expected.TotalSize, actual.TotalSize);
            Assert.Equal(expected.SkippedCount, actual.SkippedCount);
            Assert.Equal(expected.StaleFileCount, actual.StaleFileCount);
            Assert.Equal(expected.StaleTotalSize, actual.StaleTotalSize);
            Assert.Equal(expected.EmptyFolders.Select(FullSignature), actual.EmptyFolders.Select(FullSignature));
            Assert.Equal(expected.LargestFiles.Select(FullSignature), actual.LargestFiles.Select(FullSignature));
            Assert.Equal(expected.StaleFiles.Select(FullSignature), actual.StaleFiles.Select(FullSignature));
            Assert.Equal(expected.SizeTotals, actual.SizeTotals);
            Assert.Equal(expected.AgeTotals, actual.AgeTotals);
        }
    }

    private static string FullSignature(CleanupEntry entry)
        => $"{entry.RelativePath}|{entry.Size}|{entry.ModifiedAt:O}|{entry.NestedCount}";

    // ---------- 取消响应 ----------

    [Fact]
    public void Inventory_CancellationStopsWithin100Ms()
    {
        var root = Path.Combine(_root, "cancel-inventory");
        Directory.CreateDirectory(root);
        for (var dir = 0; dir < 8; dir++)
        {
            var folder = Directory.CreateDirectory(Path.Combine(root, $"d{dir}")).FullName;
            for (var file = 0; file < 120; file++)
            {
                File.WriteAllBytes(Path.Combine(folder, $"f{file}.tmp"), [1]);
            }
        }

        using var cts = new CancellationTokenSource();
        long cancelAt = 0;
        var fired = 0;
        var progress = new InlineProgress(count =>
        {
            if (count <= 0 || Interlocked.Exchange(ref fired, 1) != 0) return;
            Volatile.Write(ref cancelAt, Stopwatch.GetTimestamp());
            cts.Cancel();
        });

        Assert.Throws<OperationCanceledException>(() =>
            FolderInventoryService.Scan(
                root,
                new InventoryOptions(true, true, true, false),
                cts.Token,
                progress));

        Assert.NotEqual(0, Volatile.Read(ref cancelAt));
        var elapsedMs = Stopwatch.GetElapsedTime(Volatile.Read(ref cancelAt)).TotalMilliseconds;
        Assert.True(elapsedMs < 100, $"目录清单取消响应耗时 {elapsedMs:F1} ms");
    }

    [Fact]
    public void Cleanup_CancellationStopsWithin100Ms()
    {
        var root = Path.Combine(_root, "cancel-cleanup");
        Directory.CreateDirectory(root);
        for (var dir = 0; dir < 10; dir++)
        {
            var folder = Directory.CreateDirectory(Path.Combine(root, $"d{dir}")).FullName;
            for (var file = 0; file < 100; file++)
            {
                File.WriteAllBytes(Path.Combine(folder, $"f{file}.tmp"), [1]);
            }
        }

        using var cts = new CancellationTokenSource();
        long cancelAt = 0;
        var fired = 0;
        var progress = new InlineProgress(count =>
        {
            if (count <= 0 || Interlocked.Exchange(ref fired, 1) != 0) return;
            Volatile.Write(ref cancelAt, Stopwatch.GetTimestamp());
            cts.Cancel();
        });

        Assert.Throws<OperationCanceledException>(() =>
            DirectoryCleanupService.Scan(
                root,
                CleanupSelection.CreateOptions(true, false),
                cts.Token,
                progress));

        Assert.NotEqual(0, Volatile.Read(ref cancelAt));
        var elapsedMs = Stopwatch.GetElapsedTime(Volatile.Read(ref cancelAt)).TotalMilliseconds;
        Assert.True(elapsedMs < 100, $"目录清理取消响应耗时 {elapsedMs:F1} ms");
    }

    private sealed class InlineProgress(Action<int> report) : IProgress<int>
    {
        public void Report(int value) => report(value);
    }

    // ---------- 旧实现参考（与重构前源码一致，仅用于对比） ----------

    private static InventoryScanResult LegacyInventory(string root, InventoryOptions options)
    {
        var rootDirectory = new DirectoryInfo(root);
        var entries = new List<InventoryEntry>();
        var pending = new Stack<DirectoryInfo>();
        pending.Push(rootDirectory);
        var fileCount = 0;
        var folderCount = 0;
        var skippedCount = 0;
        long totalSize = 0;

        while (pending.Count > 0)
        {
            var directory = pending.Pop();
            FileSystemInfo[] items;
            try
            {
                items = directory.GetFileSystemInfos();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException
                or System.Security.SecurityException)
            {
                skippedCount++;
                continue;
            }

            foreach (var info in items)
            {
                FileAttributes attributes;
                try
                {
                    attributes = info.Attributes;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    skippedCount++;
                    continue;
                }

                var isReparsePoint = attributes.HasFlag(FileAttributes.ReparsePoint);
                if (!options.IncludeHidden &&
                    (attributes & (FileAttributes.Hidden | FileAttributes.System)) != 0)
                {
                    continue;
                }

                string relativePath;
                try
                {
                    relativePath = Path.GetRelativePath(root, info.FullName);
                }
                catch (ArgumentException)
                {
                    skippedCount++;
                    continue;
                }

                if (info is DirectoryInfo childDirectory)
                {
                    folderCount++;
                    if (options.IncludeFolders)
                    {
                        entries.Add(new InventoryEntry(
                            relativePath, info.Name, true, 0,
                            SafeLastWriteTime(info), SafeCreationTime(info), ""));
                    }
                    if (options.Recursive && !isReparsePoint) pending.Push(childDirectory);
                }
                else if (info is FileInfo file)
                {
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
                    fileCount++;
                    totalSize += size;
                    if (options.IncludeFiles)
                    {
                        entries.Add(new InventoryEntry(
                            relativePath, file.Name, false, size,
                            SafeLastWriteTime(file), SafeCreationTime(file), file.Extension));
                    }
                }
            }
        }

        entries = entries
            .OrderBy(entry => entry.RelativePath, StringComparer.OrdinalIgnoreCase)
            .ThenBy(entry => entry.RelativePath, StringComparer.Ordinal)
            .ToList();
        return new InventoryScanResult(
            root, DateTime.Now, entries, fileCount, folderCount, totalSize, skippedCount);
    }

    private static DateTime SafeLastWriteTime(FileSystemInfo info)
    {
        try { return info.LastWriteTime; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return DateTime.MinValue;
        }
    }

    private static DateTime SafeCreationTime(FileSystemInfo info)
    {
        try { return info.CreationTime; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return DateTime.MinValue;
        }
    }

    private static CleanupResult LegacyCleanup(string root, CleanupOptions options)
    {
        var rootDirectory = new DirectoryInfo(root);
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
            ? new Dictionary<string, LegacyNode>(StringComparer.OrdinalIgnoreCase)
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

        while (pending.Count > 0)
        {
            var directory = pending.Pop();
            LegacyNode? node = null;
            tree?.TryGetValue(directory.FullName, out node);
            FileSystemInfo[] items;
            try
            {
                items = directory.GetFileSystemInfos();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException
                or System.Security.SecurityException)
            {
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
                        SafeDirectoryLastWrite(directory)));
                }
            }

            foreach (var info in items)
            {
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
                            var child = new LegacyNode(childDirectory, node,
                                options.IncludeHidden || !IsHiddenOrSystem(attributes));
                            tree[childDirectory.FullName] = child;
                            node?.Children.Add(child);
                        }
                    }
                    else if (!options.Recursive && !isReparsePoint)
                    {
                        LegacyAddIfEmpty(emptyFolders, childDirectory, root,
                            options.IncludeHidden, ref skippedCount);
                    }
                    continue;
                }
                if (node is not null) node.HasContent = true;
                if (info is not FileInfo file) continue;
                fileCount++;
                long size;
                try { size = file.Length; }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    size = 0;
                    skippedCount++;
                }
                totalSize += size;
                var modified = SafeLastWriteTime(file);
                if (isReparsePoint || (isHidden && !options.IncludeHidden)) continue;
                var entry = new CleanupEntry(
                    file.FullName, Path.GetRelativePath(root, file.FullName), size, modified);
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
                    if (staleFiles.Count > staleLimit * 2) KeepOldest(staleFiles, staleLimit);
                }
                largestFiles.Add(entry);
                if (largestFiles.Count > largestCount * 4)
                {
                    largestFiles.Sort((left, right) => right.Size.CompareTo(left.Size));
                    largestFiles.RemoveRange(largestCount, largestFiles.Count - largestCount);
                }
            }
        }

        largestFiles.Sort((left, right) =>
        {
            var compare = right.Size.CompareTo(left.Size);
            return compare != 0
                ? compare
                : StringComparer.OrdinalIgnoreCase.Compare(left.Path, right.Path);
        });
        if (largestFiles.Count > largestCount)
        {
            largestFiles.RemoveRange(largestCount, largestFiles.Count - largestCount);
        }
        KeepOldest(staleFiles, staleLimit);
        if (tree is not null) emptyFolders = LegacyCollapse(tree.Values, root);
        emptyFolders.Sort((left, right) =>
            StringComparer.OrdinalIgnoreCase.Compare(left.RelativePath, right.RelativePath));

        return new CleanupResult(
            root, scannedAt, emptyFolders, largestFiles, staleFiles,
            fileCount, folderCount, totalSize, skippedCount,
            staleFileCount, staleTotalSize)
        {
            SizeTotals = sizeThresholds.Select((key, i) => (key, i))
                .ToDictionary(p => p.key, p => sizeTotals[p.i]),
            AgeTotals = ageThresholds.Select((key, i) => (key, i))
                .ToDictionary(p => p.key, p => ageTotals[p.i]),
        };
    }

    private static void KeepOldest(List<CleanupEntry> files, int limit)
    {
        files.Sort((left, right) =>
        {
            var compare = left.ModifiedAt.CompareTo(right.ModifiedAt);
            return compare != 0
                ? compare
                : StringComparer.OrdinalIgnoreCase.Compare(left.Path, right.Path);
        });
        if (files.Count > limit) files.RemoveRange(limit, files.Count - limit);
    }

    private sealed class LegacyNode(DirectoryInfo directory, LegacyNode? parent, bool listable)
    {
        public DirectoryInfo Directory { get; } = directory;
        public LegacyNode? Parent { get; } = parent;
        public bool Listable { get; } = listable;
        public int Depth { get; } = (parent?.Depth ?? 0) + 1;
        public List<LegacyNode> Children { get; } = new();
        public bool Readable { get; set; }
        public bool HasContent { get; set; }
        public bool Empty { get; set; }
        public int Nested { get; set; }
    }

    private static List<CleanupEntry> LegacyCollapse(IEnumerable<LegacyNode> nodes, string root)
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
                node.Directory.FullName,
                Path.GetRelativePath(root, node.Directory.FullName),
                0,
                SafeDirectoryLastWrite(node.Directory)) { NestedCount = node.Nested })
            .ToList();
    }

    private static void LegacyAddIfEmpty(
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
            SafeDirectoryLastWrite(directory)));
    }

    private static FileAttributes SafeAttributes(FileSystemInfo info)
    {
        try { return info.Attributes; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return FileAttributes.Normal;
        }
    }

    private static DateTime SafeDirectoryLastWrite(FileSystemInfo info)
    {
        try { return info.LastWriteTime; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return DateTime.MinValue;
        }
    }

    private static bool IsHiddenOrSystem(FileAttributes attributes)
        => (attributes & (FileAttributes.Hidden | FileAttributes.System)) != 0;

    private static bool PathsEqual(string left, string right)
        => string.Equals(
            left.TrimEnd(Path.DirectorySeparatorChar),
            right.TrimEnd(Path.DirectorySeparatorChar),
            StringComparison.OrdinalIgnoreCase);
}
