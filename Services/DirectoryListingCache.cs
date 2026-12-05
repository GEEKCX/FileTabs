using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.IO.Enumeration;

namespace FileTabs;

/// <summary>One item of a directory listing.</summary>
public sealed record DirectoryListingEntry(string FullName, string Name, bool IsFolder)
{
    /// <summary>
    /// 文件属性位。较早的调用方（补全）不关心它，默认 0 表示"不带任何
    /// 隐藏/系统标记"；当前目录过滤靠它把原生视图里看不见的条目排除掉。
    /// </summary>
    public FileAttributes Attributes { get; init; }

    /// <summary>字节数与修改时间，供过滤结果行展示；不取也为默认值。</summary>
    public long Size { get; init; }

    public DateTimeOffset? Modified { get; init; }
}

/// <summary>Result of a directory scan. <see cref="Complete"/> is false when the
/// scanner stopped at a cap or hit an error, so a partial listing is never
/// cached as if it were the whole folder.
/// </summary>
public readonly record struct DirectoryListingScan(
    IReadOnlyList<DirectoryListingEntry> Entries, bool Complete);

/// <summary>
/// 目录条目扫描：直接用 <see cref="FileSystemEnumerable{TResult}"/>，避免每项
/// 分配 FileInfo / DirectoryInfo 对象；带条目数与耗时上限，触顶或出错时返回
/// 已扫到的部分并标记"不完整"。必须在后台线程调用（网络目录可能阻塞数秒）。
/// </summary>
public static class DirectoryListingScanner
{
    public static DirectoryListingScan Scan(
        string directory, int maxEntries, long maxMilliseconds, CancellationToken token)
    {
        ThreadGuard.AssertBackground(nameof(DirectoryListingScanner.Scan));

        var entries = new List<DirectoryListingEntry>();
        // A capped scan must not be cached as if it were the full listing:
        // an entry past the cutoff would then stay invisible for the cache
        // lifetime, and every rescan would stop at the same place.
        var truncated = false;
        try
        {
            var stopwatch = Stopwatch.StartNew();
            var scanned = 0;
            var enumerable = new FileSystemEnumerable<DirectoryListingEntry>(
                directory,
                static (ref FileSystemEntry entry) => new DirectoryListingEntry(
                    entry.ToFullPath(),
                    entry.FileName.ToString(),
                    entry.IsDirectory)
                {
                    Attributes = entry.Attributes,
                    Size = entry.IsDirectory ? 0 : entry.Length,
                    Modified = entry.LastWriteTimeUtc == DateTimeOffset.UnixEpoch
                        ? null
                        : entry.LastWriteTimeUtc,
                });

            foreach (var item in enumerable)
            {
                token.ThrowIfCancellationRequested();
                if (scanned >= maxEntries)
                {
                    truncated = true;
                    break;
                }
                scanned++;
                if ((scanned & 0x7F) == 0 && stopwatch.ElapsedMilliseconds >= maxMilliseconds)
                {
                    truncated = true;
                    break;
                }
                entries.Add(item);
            }
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException
            or IOException
            or System.Security.SecurityException
            or ArgumentException
            or NotSupportedException)
        {
            // A protected or disconnected directory should never break typing.
            // A partial listing is still useful for this keystroke, but must
            // not be cached as complete.
            truncated = true;
        }

        return new DirectoryListingScan(entries, Complete: !truncated);
    }
}

/// <summary>
/// Short-lived cache of complete directory listings, built like
/// <see cref="FolderSizeCache"/>: entries expire after a few seconds, file
/// operations drop them eagerly, and concurrent scans of the same folder are
/// coalesced. The address bar autocomplete re-reads the same parent on every
/// keystroke; a five-second window keeps that off the disk without making
/// renames or deletions invisible for long.
/// </summary>
public static class DirectoryListingCache
{
    private sealed record Entry(
        IReadOnlyList<DirectoryListingEntry> Entries, DateTimeOffset CreatedAt);

    private static readonly ConcurrentDictionary<string, Entry> Cache = new(
        StringComparer.OrdinalIgnoreCase);

    // Network paths (UNC) can take seconds per query and may wake sleeping
    // drives; listings there are never cached — callers just scan directly.
    // Directory contents change faster than recursive sizes, so the window is
    // shorter than FolderSizeCache's 30s.
    private static readonly TimeSpan Ttl = TimeSpan.FromSeconds(5);

    // Long sessions visit many folders; cap the number of cached listings so
    // the dictionary cannot grow unbounded. Oldest entries go first, the
    // same simple policy FolderSizeCache uses.
    private const int Capacity = 2000;

    /// <summary>Number of folders currently being scanned.</summary>
    public static int PendingCount => Pending.Count;

    /// <summary>Number of cached listings (including not-yet-expired ones).</summary>
    public static int Count => Cache.Count;

    private static readonly ConcurrentDictionary<string, Lazy<DirectoryListingScan>> Pending =
        new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Get a cached listing. Returns null when unknown or expired; does NOT
    /// start a scan — call <see cref="GetOrScan"/> for that.
    /// </summary>
    public static IReadOnlyList<DirectoryListingEntry>? TryGet(string folder)
    {
        if (!Cache.TryGetValue(folder, out var entry)) return null;
        if (DateTimeOffset.UtcNow - entry.CreatedAt >= Ttl)
        {
            // Drop it rather than leaving expired entries to occupy capacity.
            Cache.TryRemove(new KeyValuePair<string, Entry>(folder, entry));
            return null;
        }
        return entry.Entries;
    }

    /// <summary>
    /// Return the cached listing for <paramref name="folder"/>, or run
    /// <paramref name="scan"/> once for all concurrent callers of the same
    /// folder and cache the result when the scan reports it complete.
    /// </summary>
    public static DirectoryListingScan GetOrScan(
        string folder, Func<DirectoryListingScan> scan)
    {
        if (TryGet(folder) is { } cached)
        {
            return new DirectoryListingScan(cached, Complete: true);
        }
        if (!CanCache(folder))
        {
            // UNC: never share or store, each caller scans for itself.
            return scan();
        }

        // Coalesce concurrent scans: two keystrokes for the same parent share
        // one enumeration instead of hammering the disk twice. The entry is
        // removed in finally so a failed scan does not poison later calls.
        var pending = Pending.GetOrAdd(
            folder,
            _ => new Lazy<DirectoryListingScan>(
                scan, LazyThreadSafetyMode.ExecutionAndPublication));
        try
        {
            var result = pending.Value;
            if (result.Complete) Store(folder, result.Entries);
            return result;
        }
        finally
        {
            Pending.TryRemove(
                new KeyValuePair<string, Lazy<DirectoryListingScan>>(folder, pending));
        }
    }

    /// <summary>
    /// Invalidate a folder (or the whole cache with null) after file
    /// operations so autocomplete does not show a stale listing.
    /// </summary>
    public static void Invalidate(string? folder)
    {
        if (folder is null)
        {
            Cache.Clear();
            return;
        }
        Cache.TryRemove(folder, out _);
    }

    private static int _storeCounter;

    private static void Store(string folder, IReadOnlyList<DirectoryListingEntry> entries)
    {
        if (!CanCache(folder)) return;
        // 按写入计数抽样或达到容量时再清理，避免每次写入都全表遍历。
        if (Cache.Count >= Capacity || (Interlocked.Increment(ref _storeCounter) & 0x3F) == 0)
        {
            TrimCache();
        }
        Cache[folder] = new Entry(entries, DateTimeOffset.UtcNow);
    }

    private static void TrimCache()
    {
        // Expired entries cost nothing to drop and usually free the slot.
        var now = DateTimeOffset.UtcNow;
        foreach (var pair in Cache)
        {
            if (now - pair.Value.CreatedAt >= Ttl)
            {
                Cache.TryRemove(new KeyValuePair<string, Entry>(pair.Key, pair.Value));
            }
        }

        // 单次 O(N) 找最旧条目淘汰，避免 OrderBy 排序分配。
        while (Cache.Count >= Capacity)
        {
            string? oldestKey = null;
            var oldestAt = DateTimeOffset.MaxValue;
            foreach (var pair in Cache)
            {
                if (pair.Value.CreatedAt < oldestAt)
                {
                    oldestAt = pair.Value.CreatedAt;
                    oldestKey = pair.Key;
                }
            }
            if (oldestKey is null || !Cache.TryRemove(oldestKey, out _)) break;
        }
    }

    private static bool CanCache(string folder)
    {
        return !folder.StartsWith(@"\\", StringComparison.Ordinal);
    }
}
