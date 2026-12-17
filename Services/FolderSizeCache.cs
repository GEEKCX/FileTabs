using System.Collections.Concurrent;
using System.IO;
using System.IO.Enumeration;
using System.Threading;
using System.Threading.Tasks;

namespace FileTabs;

/// <summary>
/// Background recursive folder size computation with a negative+positive
/// result cache. Sizes go stale as files change; entries expire after a
/// short TTL and any path touched by a shell operation is dropped eagerly
/// by the main window, so the status bar never shows week-old numbers.
/// </summary>
public static class FolderSizeCache
{
    private sealed record Entry(long Bytes, DateTimeOffset ComputedAt);

    private static readonly ConcurrentDictionary<string, Entry> Cache = new(
        StringComparer.OrdinalIgnoreCase);

    // Network paths (UNC) can take seconds per query and may wake sleeping
    // drives; sizes there are opt-in never — we simply refuse and the status
    // bar falls back to counting items only.
    private static readonly TimeSpan Ttl = TimeSpan.FromSeconds(30);

    // Long sessions touch an unbounded set of folders; keep the cache from
    // growing forever. Oldest entries go first, the same simple policy
    // DirectoryListingCache uses.
    private const int Capacity = 2000;

    // 限制并发递归扫盘数，避免一次框选几十个大目录打满磁盘 IOPS 与线程池。
    private static readonly SemaphoreSlim ConcurrencyGate = new(2, 2);

    /// <summary>Number of folders currently being computed.</summary>
    public static int PendingCount => Pending.Count;

    private static readonly ConcurrentDictionary<string, Task<long>> Pending = new(
        StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Try to get a cached size. Returns null when unknown or expired; does
    /// NOT start computation — call <see cref="BeginCompute"/> for that.
    /// </summary>
    public static long? TryGet(string folder)
    {
        if (Cache.TryGetValue(folder, out var entry) &&
            DateTimeOffset.UtcNow - entry.ComputedAt < Ttl)
        {
            return entry.Bytes;
        }
        return null;
    }

    /// <summary>
    /// Start computing the size of a folder on the thread pool. When done the
    /// result lands in the cache; call <see cref="TryGet"/> again afterwards.
    /// Multiple concurrent requests for the same folder are coalesced.
    /// </summary>
    public static void BeginCompute(string folder)
    {
        _ = GetOrComputeAsync(folder, CancellationToken.None);
    }

    /// <summary>
    /// 获取缓存大小或在后台计算（带并发限流与可取消支持），供 UI 直接 await，
    /// 替代轮询。取消时不会把半成品写入缓存。
    /// </summary>
    public static Task<long> GetOrComputeAsync(string folder, CancellationToken cancellationToken)
    {
        // 已取消的请求不启动共享计算（否则后台仍会把结果写进缓存）。
        if (cancellationToken.IsCancellationRequested)
        {
            return Task.FromCanceled<long>(cancellationToken);
        }
        if (TryGet(folder) is { } cached) return Task.FromResult(cached);
        if (!CanCompute(folder)) return Task.FromResult(-1L);

        // 合并后的共享计算不能用第一个调用方的 token：第一个调用方取消
        // 时会把其它仍在等待同一目录的调用方一起取消。每个调用方只在
        // 自己的 WaitAsync 上响应取消，共享计算本身跑完并写入缓存。
        var task = GetOrStartCompute(folder);
        return cancellationToken.CanBeCanceled ? task.WaitAsync(cancellationToken) : task;
    }

    /// <summary>
    /// 为目录注册唯一的共享计算任务。先 TryAdd 再启动后台工作：并发调用
    /// 只有一个任务真正执行，且任务结束时只移除自己注册的那一项，不会
    /// 误删后来者为同一目录新注册的任务。
    /// </summary>
    private static Task<long> GetOrStartCompute(string folder)
    {
        if (Pending.TryGetValue(folder, out var existing)) return existing;

        var completion = new TaskCompletionSource<long>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var registered = Pending.GetOrAdd(folder, completion.Task);
        if (!ReferenceEquals(registered, completion.Task)) return registered;

        _ = Task.Run(async () =>
        {
            try
            {
                var size = await ComputeInBackgroundAsync(folder).ConfigureAwait(false);
                Pending.TryRemove(
                    new KeyValuePair<string, Task<long>>(folder, completion.Task));
                completion.TrySetResult(size);
            }
            catch (OperationCanceledException ex)
            {
                Pending.TryRemove(
                    new KeyValuePair<string, Task<long>>(folder, completion.Task));
                completion.TrySetCanceled(ex.CancellationToken);
            }
            catch (Exception ex)
            {
                Pending.TryRemove(
                    new KeyValuePair<string, Task<long>>(folder, completion.Task));
                completion.TrySetException(ex);
            }
        });
        return completion.Task;
    }

    private static async Task<long> ComputeInBackgroundAsync(string folder)
    {
        await ConcurrencyGate.WaitAsync().ConfigureAwait(false);
        try
        {
            // 必须在 await 之后进入、在同步 ComputeSize 结束后退出：
            // 线程池线程会被复用，Begin/End 跑在不同线程上会把原线程
            // 永久留在后台模式。
            using var background = BackgroundIoScope.Enter();
            var size = ComputeSize(folder);
            Store(folder, size);
            return size;
        }
        catch (Exception ex) when (ex is IOException
            or UnauthorizedAccessException
            or System.ComponentModel.Win32Exception)
        {
            // Inaccessible subtree: cache a "known unknown" so we do not
            // hammer the same denied folder every status refresh.
            Store(folder, -1);
            return -1L;
        }
        finally
        {
            ConcurrencyGate.Release();
        }
    }

    /// <summary>
    /// Invalidate a folder (or the whole cache with null) after file
    /// operations so stale sizes are not shown.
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

    private static void Store(string folder, long bytes)
    {
        TrimCache();
        Cache[folder] = new Entry(bytes, DateTimeOffset.UtcNow);
    }

    private static void TrimCache()
    {
        if (Cache.Count < Capacity) return;

        // Expired entries cost nothing to drop and usually free the slot.
        var now = DateTimeOffset.UtcNow;
        foreach (var pair in Cache)
        {
            if (now - pair.Value.ComputedAt >= Ttl)
            {
                Cache.TryRemove(new KeyValuePair<string, Entry>(pair.Key, pair.Value));
            }
        }
        if (Cache.Count < Capacity) return;

        // 单次 O(N) 线性扫描找最旧条目，避免 OrderBy 排序分配。
        string? oldestKey = null;
        var oldestAt = DateTimeOffset.MaxValue;
        foreach (var pair in Cache)
        {
            if (pair.Value.ComputedAt < oldestAt)
            {
                oldestAt = pair.Value.ComputedAt;
                oldestKey = pair.Key;
            }
        }
        if (oldestKey is not null)
        {
            Cache.TryRemove(oldestKey, out _);
        }
    }

    private static bool CanCompute(string folder)
    {
        if (Cache.TryGetValue(folder, out var entry) &&
            DateTimeOffset.UtcNow - entry.ComputedAt < Ttl)
        {
            return false; // fresh entry already, nothing to do
        }
        // Refuse UNC/network paths — unbounded latency, may spin up a
        // disconnected drive.
        return !folder.StartsWith(@"\\", StringComparison.Ordinal);
    }

    internal static long ComputeSize(string folder, CancellationToken cancellationToken = default)
    {
        ThreadGuard.AssertBackground(nameof(ComputeSize));
        // 直接用 FileSystemEnumerable<long> 在内核枚举回调中读取 entry.Length，
        // 避免 DirectoryInfo.EnumerateFiles 为每个文件分配托管 FileInfo 对象。
        var options = new EnumerationOptions
        {
            RecurseSubdirectories = true,
            IgnoreInaccessible = true,
            AttributesToSkip = FileAttributes.ReparsePoint, // never loop through junctions/symlinks
        };
        var enumerable = new FileSystemEnumerable<long>(
            folder,
            static (ref FileSystemEntry entry) => entry.Length,
            options)
        {
            // 云端占位（OneDrive 按需文件）在本地没有内容：统计大小不等于
            // 读取内容，但把占位文件算进去会在状态栏给用户"这个目录有
            // 8 GB"的错觉，同时枚举占位目录会顺着层级走得很慢。占位文件
            // 不计入大小，占位目录不递归。
            ShouldIncludePredicate = static (ref FileSystemEntry entry)
                => !entry.IsDirectory && !CloudFileGuard.IsCloudPlaceholder(entry.Attributes),
            ShouldRecursePredicate = static (ref FileSystemEntry entry)
                => !CloudFileGuard.IsCloudPlaceholder(entry.Attributes),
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
}
