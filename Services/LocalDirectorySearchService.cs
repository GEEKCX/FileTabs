using System.Diagnostics;
using System.IO;
using System.IO.Enumeration;

namespace FileTabs;

/// <summary>本地递归搜索的一条命中。字段与 Everything 结果一致，结果面板共用行模板。</summary>
public sealed record LocalSearchHit(
    string Name,
    string Path,
    string FullPath,
    bool IsFolder,
    long Size,
    DateTimeOffset? Modified);

/// <summary>扫描为什么停下。</summary>
public enum LocalSearchStopReason
{
    /// <summary>整棵目录树扫完。</summary>
    Completed,
    /// <summary>命中数到达上限。</summary>
    HitLimit,
    /// <summary>到达时间上限。</summary>
    Timeout,
    /// <summary>用户点了「停止」，或关键词已经变了。</summary>
    Cancelled,
}

/// <summary>
/// 一次扫描的结果。命中数触顶或超时都算"被截断"，状态行需要明示
/// （PRD 7.4）；受限目录与未跟入的链接各自计数，供状态行提示。
/// </summary>
public sealed record LocalSearchResult(
    IReadOnlyList<LocalSearchHit> Hits,
    LocalSearchStopReason Reason,
    int ScannedEntries,
    int SkippedDirectories,
    int LinksNotFollowed)
{
    public static readonly LocalSearchResult Empty =
        new(Array.Empty<LocalSearchHit>(), LocalSearchStopReason.Completed, 0, 0, 0);

    public bool IsTruncated
        => Reason is LocalSearchStopReason.HitLimit or LocalSearchStopReason.Timeout;
}

/// <summary>硬上限：命中数与耗时，任一触达即停。</summary>
public sealed record LocalSearchLimits(int MaxHits, TimeSpan MaxDuration)
{
    /// <summary>PRD 口径：2,000 项 / 5 秒。</summary>
    public static readonly LocalSearchLimits Default = new(2_000, TimeSpan.FromSeconds(5));
}

/// <summary>进度回调的负载：截至此刻的命中快照。回调在后台线程上执行。</summary>
public sealed record LocalSearchProgress(
    IReadOnlyList<LocalSearchHit> Hits,
    int ScannedEntries,
    bool Finished,
    LocalSearchResult? Result);

public sealed record LocalSearchOptions
{
    public LocalSearchLimits Limits { get; init; } = LocalSearchLimits.Default;

    /// <summary>默认跳过隐藏与系统文件（PRD 4.2），与原生视图默认看到的条目一致。</summary>
    public bool IncludeHidden { get; init; }

    /// <summary>两次中间进度之间的最小间隔，避免每次命中都让 UI 重绘。</summary>
    public int ProgressIntervalMs { get; init; } = 100;

    /// <summary>
    /// 在短时间内复用同一根目录已扫描的内容，连续输入和切换筛选时不再重扫磁盘。
    /// 目录树有变动、执行过文件操作或刷新时自动作废。
    /// </summary>
    public bool ReuseScan { get; init; }

    public static readonly LocalSearchOptions Default = new();
}

/// <summary>
/// 本地搜索的匹配规则：空格分隔的每个词都要出现在文件名或相对路径里
/// （不区分大小写），再叠加与 Everything 一致的类型筛选。
/// "report 2026" 因此能命中 report-final-2026.xlsx，也能命中
/// 2026\report.xlsx——后者靠相对路径匹配。
/// </summary>
public sealed class LocalSearchQuery
{
    private readonly string[] _tokens;
    private readonly SearchQueryBuilder.TypeFilter? _typeFilter;
    private readonly bool _hasSeparatorToken;

    private LocalSearchQuery(string text, string[] tokens, string typeTag)
    {
        Text = text;
        _tokens = tokens;
        TypeTag = typeTag;
        _typeFilter = SearchQueryBuilder.CreateTypeFilter(typeTag);
        _hasSeparatorToken = tokens.Any(token => token.Contains(Path.DirectorySeparatorChar));
    }

    public string Text { get; }

    public string TypeTag { get; }

    public static LocalSearchQuery Parse(string? text, string? typeTag = null)
    {
        var normalized = (text ?? string.Empty).Trim();
        var tokens = normalized.Length == 0
            ? Array.Empty<string>()
            : normalized.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return new LocalSearchQuery(
            normalized,
            tokens,
            string.IsNullOrWhiteSpace(typeTag) ? SearchQueryBuilder.AllTypes : typeTag);
    }

    /// <summary>只看文件名的快速判定：绝大多数命中在这里就能定下来，不用拼相对路径。</summary>
    public bool MatchesName(string fileName, bool isFolder)
    {
        if (!SearchQueryBuilder.MatchesType(fileName, isFolder, TypeTag)) return false;
        foreach (var token in _tokens)
        {
            if (!fileName.Contains(token, StringComparison.OrdinalIgnoreCase)) return false;
        }
        return true;
    }

    /// <summary>完整判定：某个词不在文件名里时，允许它出现在相对路径的其它部分。</summary>
    public bool Matches(string fileName, string relativePath, bool isFolder)
    {
        if (!SearchQueryBuilder.MatchesType(fileName, isFolder, TypeTag)) return false;
        foreach (var token in _tokens)
        {
            if (fileName.Contains(token, StringComparison.OrdinalIgnoreCase)) continue;
            if (relativePath.Contains(token, StringComparison.OrdinalIgnoreCase)) continue;
            return false;
        }
        return true;
    }

    /// <summary>
    /// 同一目录下的条目共享相对路径前缀：前缀已满足的词每个目录只判一次，
    /// 返回仍需在文件名里查找的词。
    /// </summary>
    internal string[] RemainingTokens(string prefix)
    {
        if (prefix.Length == 0 || _tokens.Length == 0) return _tokens;
        List<string>? remaining = null;
        for (var index = 0; index < _tokens.Length; index++)
        {
            if (prefix.Contains(_tokens[index], StringComparison.OrdinalIgnoreCase))
            {
                if (remaining is null)
                {
                    remaining = new List<string>(_tokens.Length);
                    for (var kept = 0; kept < index; kept++) remaining.Add(_tokens[kept]);
                }
            }
            else
            {
                remaining?.Add(_tokens[index]);
            }
        }
        return remaining is null ? _tokens : remaining.ToArray();
    }

    /// <summary>与 <see cref="Matches"/> 等价的无分配判定。</summary>
    internal bool MatchesEntry(string fileName, bool isFolder, string prefix, string[] remaining)
    {
        if (_typeFilter is not null && !_typeFilter.Matches(fileName, isFolder)) return false;
        foreach (var token in remaining)
        {
            if (fileName.Contains(token, StringComparison.OrdinalIgnoreCase)) continue;
            // 只有含分隔符的词可能横跨前缀与文件名。
            if (_hasSeparatorToken && prefix.Length > 0
                && token.Contains(Path.DirectorySeparatorChar)
                && (prefix + fileName).Contains(token, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }
            return false;
        }
        return true;
    }
}

/// <summary>
/// 无 Everything 时的本地降级检索：从焦点目录出发广度优先递归扫描
/// （根目录的文件最先出结果，首屏不必等整棵树），硬上限为 2,000 项命中
/// 与 5 秒耗时，可随时取消。
///
/// 目录读取由多个后台线程并行预读，结果仍按广度优先顺序逐个目录消费，
/// 所以命中顺序与串行扫描一致。
///
/// 安全与资源口径：
/// - 消费循环在调用线程上同步完成，读取线程套 <see cref="BackgroundIoScope"/>
///   降低 IO/CPU 优先级；中间没有 await，Begin/End 一定落在同一线程。
/// - 重解析点目录（符号链接 / junction）不跟入，杜绝链接成环；命中仍照常
///   报告，只是不再往下走。
/// - 无权限、已断开的网络位置等目录计入 <see cref="LocalSearchResult.SkippedDirectories"/>
///   后继续，绝不让一次搜索整体失败。
/// - 隐藏与系统条目默认跳过。
/// </summary>
public static class LocalDirectorySearchService
{
    [Flags]
    internal enum EntryKind : byte
    {
        File = 0,
        Directory = 1,
        Link = 2,
    }

    internal readonly record struct ScanEntry(string Name, long Size, long ModifiedTicks, EntryKind Kind)
    {
        public bool IsDirectory => (Kind & EntryKind.Directory) != 0;
    }

    internal sealed class ScanDirectory(string fullPath, string prefix)
    {
        public readonly string FullPath = fullPath;
        public readonly string Prefix = prefix;
        public ScanEntry[]? Entries;
        public bool Failed;
        public bool Expanded;
    }

    /// <summary>按广度优先顺序排列的目录表，可在多次搜索之间续扫。</summary>
    internal sealed class ScanTree
    {
        public readonly List<ScanDirectory> Directories = new();
        public readonly EnumerationOptions Options;
        public int LoadedEntries;

        public ScanTree(string root, bool includeHidden)
        {
            // IgnoreInaccessible=false：无权限的目录要抛出来才能计数，
            // 静默跳过会让状态行少报一个受限目录。
            Options = CreateEnumerationOptions(includeHidden);
            Directories.Add(new ScanDirectory(root, string.Empty));
        }
    }

    private const FileAttributes HiddenOrSystem = FileAttributes.Hidden | FileAttributes.System;

    // 每 64 个条目检查一次取消与时间；更密的检查只会在大目录里白白增加开销。
    private const int CheckInterval = 64;

    private static readonly int WorkerCount = Math.Clamp(Environment.ProcessorCount / 2, 1, 8);

    public static LocalSearchResult Search(
        string root,
        LocalSearchQuery query,
        LocalSearchOptions? options,
        CancellationToken cancellationToken,
        Action<LocalSearchProgress>? onProgress = null)
    {
        ThreadGuard.AssertBackground(nameof(LocalDirectorySearchService.Search));

        var settings = options ?? LocalSearchOptions.Default;
        var maxHits = Math.Max(1, settings.Limits.MaxHits);
        var maxDurationMs = Math.Max(0d, settings.Limits.MaxDuration.TotalMilliseconds);
        var progressIntervalMs = Math.Max(0, settings.ProgressIntervalMs);
        var hits = new List<LocalSearchHit>();
        var scannedEntries = 0;
        var skippedDirectories = 0;
        var linksNotFollowed = 0;

        string rootPath;
        try
        {
            // 不是文件系统上的目录（"此电脑"、已拔出的盘、拼写错误）直接按
            // "没有结果"处理，不抛异常。
            if (string.IsNullOrWhiteSpace(root) || !Path.IsPathFullyQualified(root))
            {
                return LocalSearchResult.Empty;
            }
            rootPath = Path.GetFullPath(root);
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or NotSupportedException)
        {
            return LocalSearchResult.Empty;
        }
        if (!Directory.Exists(rootPath)) return LocalSearchResult.Empty;

        var reason = LocalSearchStopReason.Completed;
        var stopwatch = Stopwatch.StartNew();
        var nextProgressMs = (long)progressIntervalMs;
        var sinceCheck = 0;

        var lease = settings.ReuseScan
            ? LocalSearchScanCache.Acquire(rootPath, settings.IncludeHidden, cancellationToken)
            : null;
        if (lease?.Index is { } cached)
        {
            try
            {
                return SearchIndex(
                    rootPath, query, settings, cached, cancellationToken, onProgress);
            }
            finally
            {
                lease.Dispose();
            }
        }

        var tree = lease?.Tree ?? new ScanTree(rootPath, settings.IncludeHidden);
        var retain = lease is not null;
        var directories = tree.Directories;

        using (BackgroundIoScope.Enter())
        using (var loader = new DirectoryLoader(tree, cancellationToken))
        {
            var expanding = false;
            try
            {
                for (var index = 0; index < directories.Count; index++)
                {
                    if (ShouldStop()) break;

                    var directory = directories[index];
                    var entries = loader.Load(index);
                    if (entries is null)
                    {
                        reason = LocalSearchStopReason.Cancelled;
                        break;
                    }

                    var prefix = directory.Prefix;
                    var remaining = query.RemainingTokens(prefix);
                    var expand = !directory.Expanded;
                    expanding = expand;

                    for (var i = 0; i < entries.Length; i++)
                    {
                        if (++sinceCheck >= CheckInterval)
                        {
                            sinceCheck = 0;
                            if (ShouldStop()) break;
                            ReportProgress(force: false);
                        }

                        scannedEntries++;
                        ref readonly var entry = ref entries[i];
                        var isDirectory = entry.IsDirectory;
                        var isHit = query.MatchesEntry(entry.Name, isDirectory, prefix, remaining);
                        if (!isHit && !isDirectory) continue;

                        var isLink = (entry.Kind & EntryKind.Link) != 0;
                        if (isLink) linksNotFollowed++;

                        string? fullPath = null;
                        if (isHit)
                        {
                            fullPath = Path.Join(directory.FullPath, entry.Name);
                            var modified = new DateTimeOffset(entry.ModifiedTicks, TimeSpan.Zero);
                            hits.Add(new LocalSearchHit(
                                entry.Name, directory.FullPath, fullPath,
                                isDirectory,
                                entry.Size,
                                modified == DateTimeOffset.UnixEpoch ? null : modified));
                            if (hits.Count >= maxHits)
                            {
                                reason = LocalSearchStopReason.HitLimit;
                                break;
                            }
                        }
                        if (isDirectory && !isLink && expand)
                        {
                            loader.Add(new ScanDirectory(
                                fullPath ?? Path.Join(directory.FullPath, entry.Name),
                                string.Concat(prefix, entry.Name, "\\")));
                        }
                    }

                    if (reason != LocalSearchStopReason.Completed) break;
                    if (expand)
                    {
                        directory.Expanded = true;
                        loader.Commit();
                        expanding = false;
                    }
                    if (directory.Failed) skippedDirectories++;

                    if (retain && tree.LoadedEntries > LocalSearchScanCache.MaxEntries)
                    {
                        // 目录树太大，放弃缓存并释放已消费的内容。
                        retain = false;
                        lease!.Discard();
                        for (var done = 0; done < index; done++) directories[done].Entries = null;
                    }
                    if (retain && LocalSearchScanCache.ExceedsByteBudget(tree.LoadedEntries))
                    {
                        retain = false;
                        lease!.Discard();
                        for (var done = 0; done < index; done++) directories[done].Entries = null;
                    }
                    if (!retain) directory.Entries = null;

                    // 根目录一扫完就推一次：首屏结果不等子目录。
                    ReportProgress(force: index == 0);
                }
            }
            finally
            {
                loader.Stop();
                // 中途停下时已追加的子目录作废，下次续扫从头展开。
                if (expanding) loader.Rollback();
                if (retain && reason == LocalSearchStopReason.Completed && lease is not null)
                {
                    lease.PublishIndex();
                }
                lease?.Dispose();
            }
        }

        var result = new LocalSearchResult(hits, reason, scannedEntries, skippedDirectories, linksNotFollowed);
        onProgress?.Invoke(new LocalSearchProgress(hits, scannedEntries, true, result));
        return result;

        bool ShouldStop()
        {
            if (cancellationToken.IsCancellationRequested)
            {
                reason = LocalSearchStopReason.Cancelled;
                return true;
            }
            if (stopwatch.ElapsedMilliseconds >= maxDurationMs)
            {
                reason = LocalSearchStopReason.Timeout;
                return true;
            }
            return false;
        }

        void ReportProgress(bool force)
        {
            if (onProgress is null || hits.Count == 0) return;
            var elapsed = stopwatch.ElapsedMilliseconds;
            if (!force && elapsed < nextProgressMs) return;
            nextProgressMs = elapsed + progressIntervalMs;
            onProgress(new LocalSearchProgress(hits.ToArray(), scannedEntries, false, null));
        }
    }

    /// <summary>读取单个目录。取消时返回 null，不留下半份列表。</summary>
    private static ScanEntry[]? ReadDirectory(
        ScanDirectory directory, EnumerationOptions options, CancellationToken token, out bool failed)
        => ReadDirectory(directory.FullPath, options, token, out failed);

    internal static EnumerationOptions CreateEnumerationOptions(bool includeHidden)
        => new()
        {
            RecurseSubdirectories = false,
            IgnoreInaccessible = false,
            AttributesToSkip = includeHidden ? FileAttributes.None : HiddenOrSystem,
            ReturnSpecialDirectories = false,
        };

    /// <summary>读取单个目录。取消时返回 null，不留下半份列表。</summary>
    internal static ScanEntry[]? ReadDirectory(
        string fullPath, EnumerationOptions options, CancellationToken token, out bool failed)
    {
        failed = false;
        var entries = new List<ScanEntry>();
        try
        {
            using var reader = new DirectoryReader(fullPath, options, entries, token);
            reader.ReadAll();
            if (reader.Cancelled) return null;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException
            or IOException
            or System.Security.SecurityException
            or ArgumentException
            or NotSupportedException)
        {
            failed = true;
        }
        return entries.Count == 0 ? [] : entries.ToArray();
    }

    /// <summary>在已完成的紧凑内存表上做与磁盘扫描相同的匹配、上限与进度语义。</summary>
    private static LocalSearchResult SearchIndex(
        string rootPath,
        LocalSearchQuery query,
        LocalSearchOptions settings,
        LocalSearchScanCache.CompactIndex index,
        CancellationToken cancellationToken,
        Action<LocalSearchProgress>? onProgress)
    {
        var maxHits = Math.Max(1, settings.Limits.MaxHits);
        var maxDurationMs = Math.Max(0d, settings.Limits.MaxDuration.TotalMilliseconds);
        var progressIntervalMs = Math.Max(0, settings.ProgressIntervalMs);
        var hits = new List<LocalSearchHit>();
        var scannedEntries = 0;
        var skippedDirectories = 0;
        var linksNotFollowed = 0;
        var reason = LocalSearchStopReason.Completed;
        var stopwatch = Stopwatch.StartNew();
        var nextProgressMs = (long)progressIntervalMs;
        var sinceCheck = 0;

        var dirCount = index.DirectoryCount;
        var prefixes = new string[dirCount];
        var fullPaths = new string[dirCount];
        prefixes[0] = string.Empty;
        fullPaths[0] = rootPath;
        for (var dir = 1; dir < dirCount; dir++)
        {
            var parentEntry = index.DirectoryEntryIndex[dir];
            var parentDir = index.EntryDirectory[parentEntry];
            ref readonly var parent = ref index.Entries[parentEntry];
            prefixes[dir] = string.Concat(prefixes[parentDir], parent.Name, "\\");
            fullPaths[dir] = Path.Join(fullPaths[parentDir], parent.Name);
        }

        for (var dir = 0; dir < dirCount; dir++)
        {
            if (ShouldStop()) break;

            var prefix = prefixes[dir];
            var remaining = query.RemainingTokens(prefix);
            var start = index.DirectoryStart[dir];
            var count = index.DirectoryCountOf(dir);
            var entries = index.Entries;

            for (var i = 0; i < count; i++)
            {
                if (++sinceCheck >= CheckInterval)
                {
                    sinceCheck = 0;
                    if (ShouldStop()) break;
                    ReportProgress(force: false);
                }

                scannedEntries++;
                ref readonly var entry = ref entries[start + i];
                var isDirectory = entry.IsDirectory;
                var isHit = query.MatchesEntry(entry.Name, isDirectory, prefix, remaining);
                if (!isHit && !isDirectory) continue;

                var isLink = (entry.Kind & EntryKind.Link) != 0;
                if (isLink) linksNotFollowed++;

                if (isHit)
                {
                    var fullPath = Path.Join(fullPaths[dir], entry.Name);
                    var modified = new DateTimeOffset(entry.ModifiedTicks, TimeSpan.Zero);
                    hits.Add(new LocalSearchHit(
                        entry.Name, fullPaths[dir], fullPath,
                        isDirectory,
                        entry.Size,
                        modified == DateTimeOffset.UnixEpoch ? null : modified));
                    if (hits.Count >= maxHits)
                    {
                        reason = LocalSearchStopReason.HitLimit;
                        break;
                    }
                }
            }

            if (reason != LocalSearchStopReason.Completed) break;
            if (index.DirectoryFailed[dir]) skippedDirectories++;
            ReportProgress(force: dir == 0);
        }

        var result = new LocalSearchResult(hits, reason, scannedEntries, skippedDirectories, linksNotFollowed);
        onProgress?.Invoke(new LocalSearchProgress(hits, scannedEntries, true, result));
        return result;

        bool ShouldStop()
        {
            if (cancellationToken.IsCancellationRequested)
            {
                reason = LocalSearchStopReason.Cancelled;
                return true;
            }
            if (stopwatch.ElapsedMilliseconds >= maxDurationMs)
            {
                reason = LocalSearchStopReason.Timeout;
                return true;
            }
            return false;
        }

        void ReportProgress(bool force)
        {
            if (onProgress is null || hits.Count == 0) return;
            var elapsed = stopwatch.ElapsedMilliseconds;
            if (!force && elapsed < nextProgressMs) return;
            nextProgressMs = elapsed + progressIntervalMs;
            onProgress(new LocalSearchProgress(hits.ToArray(), scannedEntries, false, null));
        }
    }

    private sealed class DirectoryReader(
        string path, EnumerationOptions options, List<ScanEntry> entries, CancellationToken token)
        : FileSystemEnumerator<bool>(path, options)
    {
        public bool Cancelled { get; private set; }

        public void ReadAll()
        {
            while (MoveNext()) { }
        }

        protected override bool ShouldIncludeEntry(ref FileSystemEntry entry)
        {
            if ((entries.Count & 0xFF) == 0xFF && token.IsCancellationRequested)
            {
                Cancelled = true;
                return true;
            }
            var kind = EntryKind.File;
            if (entry.IsDirectory)
            {
                // 重解析点目录可能是 junction / 符号链接：跟进去会成环，也可能指向
                // 断开的位置。照常报告命中，但不再往下走。
                kind = (entry.Attributes & FileAttributes.ReparsePoint) != 0
                    ? EntryKind.Directory | EntryKind.Link
                    : EntryKind.Directory;
            }
            entries.Add(new ScanEntry(
                entry.FileName.ToString(),
                kind == EntryKind.File ? entry.Length : 0,
                entry.LastWriteTimeUtc.UtcTicks,
                kind));
            return false;
        }

        protected override bool TransformEntry(ref FileSystemEntry entry) => true;
    }

    /// <summary>
    /// 并行预读排在后面的目录。目录表只由消费线程修改；工作线程只写各自
    /// 领到的 <see cref="ScanDirectory"/>。
    /// </summary>
    private sealed class DirectoryLoader : IDisposable
    {
        private const int LookAhead = 64;

        private readonly ScanTree _tree;
        private readonly CancellationTokenSource _stop;
        private readonly object _gate = new();
        private readonly Dictionary<int, TaskCompletionSource<ScanEntry[]?>> _inFlight = new();
        private readonly Queue<(int Index, ScanDirectory Directory, TaskCompletionSource<ScanEntry[]?> Done)> _queue = new();
        private readonly List<Task> _workers = new();
        private int _next;
        private int _committed;
        private bool _stopped;

        public DirectoryLoader(ScanTree tree, CancellationToken token)
        {
            _tree = tree;
            _stop = CancellationTokenSource.CreateLinkedTokenSource(token);
            _committed = tree.Directories.Count;
        }

        public void Add(ScanDirectory directory) => _tree.Directories.Add(directory);

        public void Commit() => _committed = _tree.Directories.Count;

        public void Rollback()
        {
            var list = _tree.Directories;
            list.RemoveRange(_committed, list.Count - _committed);
        }

        public ScanEntry[]? Load(int index)
        {
            if (_next < _committed) Prefetch(index + 1);
            if (_inFlight.Count > 0 && _inFlight.Remove(index, out var pending))
            {
                return pending.Task.GetAwaiter().GetResult();
            }
            if (_next <= index) _next = index + 1;
            var directory = _tree.Directories[index];
            return directory.Entries ?? Fill(directory);
        }

        private void Prefetch(int from)
        {
            if (WorkerCount <= 1) return;
            if (_next < from) _next = from;
            var limit = Math.Min(_committed, from + LookAhead);
            while (_next < limit && _tree.Directories[_next].Entries is not null) _next++;
            if (_next >= limit) return;
            var added = false;
            lock (_gate)
            {
                for (; _next < limit; _next++)
                {
                    var directory = _tree.Directories[_next];
                    if (directory.Entries is not null) continue;
                    var done = new TaskCompletionSource<ScanEntry[]?>(
                        TaskCreationOptions.RunContinuationsAsynchronously);
                    _inFlight[_next] = done;
                    _queue.Enqueue((_next, directory, done));
                    added = true;
                }
                if (!added) return;
                while (_workers.Count < WorkerCount && _workers.Count < _queue.Count)
                {
                    _workers.Add(Task.Factory.StartNew(
                        Work, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default));
                }
                Monitor.PulseAll(_gate);
            }
        }

        private void Work()
        {
            using var background = BackgroundIoScope.Enter();
            while (true)
            {
                (int Index, ScanDirectory Directory, TaskCompletionSource<ScanEntry[]?> Done) job;
                lock (_gate)
                {
                    while (_queue.Count == 0 && !_stopped) Monitor.Wait(_gate);
                    if (_stopped) return;
                    job = _queue.Dequeue();
                }
                try
                {
                    job.Done.TrySetResult(Fill(job.Directory));
                }
                catch (Exception ex)
                {
                    job.Done.TrySetException(ex);
                }
            }
        }

        private ScanEntry[]? Fill(ScanDirectory directory)
        {
            if (_stop.IsCancellationRequested) return null;
            var entries = ReadDirectory(directory, _tree.Options, _stop.Token, out var failed);
            if (entries is null) return null;
            directory.Failed = failed;
            Interlocked.Add(ref _tree.LoadedEntries, entries.Length);
            directory.Entries = entries;
            return entries;
        }

        public void Stop()
        {
            lock (_gate)
            {
                if (_stopped) return;
                _stopped = true;
                Monitor.PulseAll(_gate);
            }
            _stop.Cancel();
            // 等在途读取收尾，缓存的目录表交还后不能再有线程写它。
            if (_workers.Count > 0) Task.WaitAll(_workers.ToArray());
            foreach (var pending in _inFlight.Values)
            {
                if (pending.Task.IsFaulted) _ = pending.Task.Exception;
            }
        }

        public void Dispose()
        {
            Stop();
            _stop.Dispose();
        }
    }
}
