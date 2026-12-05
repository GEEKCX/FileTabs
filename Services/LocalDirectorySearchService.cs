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

    private LocalSearchQuery(string text, string[] tokens, string typeTag)
    {
        Text = text;
        _tokens = tokens;
        TypeTag = typeTag;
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
}

/// <summary>
/// 无 Everything 时的本地降级检索：从焦点目录出发广度优先递归扫描
/// （根目录的文件最先出结果，首屏不必等整棵树），硬上限为 2,000 项命中
/// 与 5 秒耗时，可随时取消。
///
/// 安全与资源口径：
/// - 整个扫描在调用线程上同步完成，外面套 <see cref="BackgroundIoScope"/>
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
    private enum EntryKind : byte
    {
        None = 0,
        Hit = 1,
        Directory = 2,
        Recurse = 4,
        Link = 8,
    }

    private readonly record struct ScanEntry(
        EntryKind Kind,
        string Name,
        string FullPath,
        string RelativePath,
        long Size,
        DateTimeOffset? Modified);

    private const FileAttributes HiddenOrSystem = FileAttributes.Hidden | FileAttributes.System;

    // 每 64 个条目检查一次取消与时间；更密的检查只会在大目录里白白增加开销。
    private const int CheckInterval = 64;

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

        var pending = new Queue<(string FullPath, string RelativePath)>();
        pending.Enqueue((rootPath, string.Empty));
        var reason = LocalSearchStopReason.Completed;

        using (BackgroundIoScope.Enter())
        {
            var stopwatch = Stopwatch.StartNew();
            var nextProgressMs = (long)progressIntervalMs;
            var sinceCheck = 0;
            var firstDirectory = true;

            while (pending.Count > 0)
            {
                if (cancellationToken.IsCancellationRequested)
                {
                    reason = LocalSearchStopReason.Cancelled;
                    break;
                }
                if (stopwatch.ElapsedMilliseconds >= maxDurationMs)
                {
                    reason = LocalSearchStopReason.Timeout;
                    break;
                }

                var (directory, relative) = pending.Dequeue();
                try
                {
                    // IgnoreInaccessible=false：无权限的目录要抛出来才能计数，
                    // 静默跳过会让状态行少报一个受限目录。
                    var enumerationOptions = new EnumerationOptions
                    {
                        RecurseSubdirectories = false,
                        IgnoreInaccessible = false,
                        AttributesToSkip = settings.IncludeHidden ? FileAttributes.None : HiddenOrSystem,
                        ReturnSpecialDirectories = false,
                    };
                    var enumerable = new FileSystemEnumerable<ScanEntry>(
                        directory,
                        (ref FileSystemEntry entry) => Transform(ref entry, directory, relative, query),
                        enumerationOptions);

                    foreach (var entry in enumerable)
                    {
                        scannedEntries++;
                        var kind = entry.Kind;
                        if (kind == EntryKind.None) continue;

                        if ((kind & EntryKind.Link) != 0) linksNotFollowed++;

                        if ((kind & EntryKind.Hit) != 0)
                        {
                            hits.Add(new LocalSearchHit(
                                entry.Name, directory, entry.FullPath,
                                (kind & EntryKind.Directory) != 0,
                                entry.Size, entry.Modified));
                            if (hits.Count >= maxHits)
                            {
                                reason = LocalSearchStopReason.HitLimit;
                                break;
                            }
                        }
                        if ((kind & EntryKind.Recurse) != 0)
                        {
                            pending.Enqueue((entry.FullPath, entry.RelativePath + Path.DirectorySeparatorChar));
                        }

                        if (++sinceCheck >= CheckInterval)
                        {
                            sinceCheck = 0;
                            if (cancellationToken.IsCancellationRequested)
                            {
                                reason = LocalSearchStopReason.Cancelled;
                                break;
                            }
                            if (stopwatch.ElapsedMilliseconds >= maxDurationMs)
                            {
                                reason = LocalSearchStopReason.Timeout;
                                break;
                            }
                            ReportProgress(ref nextProgressMs, force: false);
                        }
                    }
                }
                catch (Exception ex) when (ex is UnauthorizedAccessException
                    or IOException
                    or System.Security.SecurityException
                    or ArgumentException
                    or NotSupportedException)
                {
                    skippedDirectories++;
                }

                if (reason != LocalSearchStopReason.Completed) break;
                // 根目录一扫完就推一次：首屏结果不等子目录。
                ReportProgress(ref nextProgressMs, force: firstDirectory);
                firstDirectory = false;

                void ReportProgress(ref long nextAt, bool force)
                {
                    if (onProgress is null || hits.Count == 0) return;
                    var elapsed = stopwatch.ElapsedMilliseconds;
                    if (!force && elapsed < nextAt) return;
                    nextAt = elapsed + progressIntervalMs;
                    onProgress(new LocalSearchProgress(hits.ToArray(), scannedEntries, false, null));
                }
            }
        }

        var result = new LocalSearchResult(hits, reason, scannedEntries, skippedDirectories, linksNotFollowed);
        onProgress?.Invoke(new LocalSearchProgress(hits, scannedEntries, true, result));
        return result;
    }

    /// <summary>
    /// 每个条目只在这里做一次判定，绝大多数条目（不命中的文件）返回 None，
    /// 不产生任何字符串分配；只有目录与命中项才取出完整路径。
    /// </summary>
    private static ScanEntry Transform(
        ref FileSystemEntry entry,
        string directory,
        string relative,
        LocalSearchQuery query)
    {
        var isDirectory = entry.IsDirectory;
        var name = entry.FileName.ToString();
        // 先只看文件名；某个词不在文件名里时才拼相对路径再做完整判定。
        var isHit = query.MatchesName(name, isDirectory);
        var childRelative = relative;
        if (isDirectory || !isHit)
        {
            childRelative = relative + name;
            if (!isHit) isHit = query.Matches(name, childRelative, isDirectory);
        }
        if (!isDirectory && !isHit) return default;

        var kind = isDirectory ? EntryKind.Directory : EntryKind.None;
        if (isHit) kind |= EntryKind.Hit;
        // 重解析点目录可能是 junction / 符号链接：跟进去会成环，也可能指向
        // 断开的位置。照常报告命中，但不再往下走。
        var isLink = isDirectory && (entry.Attributes & FileAttributes.ReparsePoint) != 0;
        if (isDirectory && !isLink) kind |= EntryKind.Recurse;
        if (isLink) kind |= EntryKind.Link;

        return new ScanEntry(
            kind,
            name,
            entry.ToFullPath(),
            childRelative,
            isDirectory ? 0 : entry.Length,
            entry.LastWriteTimeUtc == DateTimeOffset.UnixEpoch ? null : entry.LastWriteTimeUtc);
    }
}
