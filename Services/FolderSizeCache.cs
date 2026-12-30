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

    private static readonly ConcurrentDictionary<string, Computation> Pending = new(
        StringComparer.OrdinalIgnoreCase);

    private static readonly object PendingGate = new();

    /// <summary>同一目录的共享计算；所有等待者都取消后才真正停止扫盘。</summary>
    private sealed class Computation(string folder)
    {
        public readonly string Folder = folder;
        public readonly TaskCompletionSource<long> Completion =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        public readonly CancellationTokenSource Cancellation = new();
        public int Waiters;
    }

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
        // 自己的 WaitAsync 上响应取消；没有人再等时才停掉共享计算，
        // 把并发名额让给新的选择。
        var computation = GetOrStartCompute(folder);
        return cancellationToken.CanBeCanceled
            ? WaitForAsync(computation, cancellationToken)
            : computation.Completion.Task;
    }

    private static async Task<long> WaitForAsync(Computation computation, CancellationToken token)
    {
        try
        {
            return await computation.Completion.Task.WaitAsync(token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            var abandoned = false;
            lock (PendingGate)
            {
                if (--computation.Waiters == 0)
                {
                    abandoned = Pending.TryRemove(
                        new KeyValuePair<string, Computation>(computation.Folder, computation));
                }
            }
            if (abandoned) computation.Cancellation.Cancel();
            throw;
        }
    }

    /// <summary>
    /// 为目录注册唯一的共享计算任务。先登记再启动后台工作：并发调用
    /// 只有一个任务真正执行，且任务结束时只移除自己注册的那一项，不会
    /// 误删后来者为同一目录新注册的任务。
    /// </summary>
    private static Computation GetOrStartCompute(string folder)
    {
        Computation computation;
        lock (PendingGate)
        {
            if (Pending.TryGetValue(folder, out var existing))
            {
                existing.Waiters++;
                return existing;
            }
            computation = new Computation(folder) { Waiters = 1 };
            Pending[folder] = computation;
        }

        var registration = new KeyValuePair<string, Computation>(folder, computation);
        _ = Task.Run(async () =>
        {
            try
            {
                var size = await ComputeInBackgroundAsync(
                    folder, computation.Cancellation.Token).ConfigureAwait(false);
                Pending.TryRemove(registration);
                computation.Completion.TrySetResult(size);
            }
            catch (OperationCanceledException ex)
            {
                Pending.TryRemove(registration);
                computation.Completion.TrySetCanceled(ex.CancellationToken);
            }
            catch (Exception ex)
            {
                Pending.TryRemove(registration);
                computation.Completion.TrySetException(ex);
            }
        });
        return computation;
    }

    private static async Task<long> ComputeInBackgroundAsync(string folder, CancellationToken token)
    {
        await ConcurrencyGate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            // 必须在 await 之后进入、在同步 ComputeSize 结束后退出：
            // 线程池线程会被复用，Begin/End 跑在不同线程上会把原线程
            // 永久留在后台模式。
            using var background = BackgroundIoScope.Enter();
            var size = ComputeSize(folder, token);
            token.ThrowIfCancellationRequested();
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

    private static readonly EnumerationOptions SizeOptions = new()
    {
        RecurseSubdirectories = false,
        IgnoreInaccessible = true,
        AttributesToSkip = FileAttributes.ReparsePoint, // never loop through junctions/symlinks
    };

    private static readonly int MaxWorkers = Math.Clamp(Environment.ProcessorCount / 2, 1, 6);

    // 先串行走一小段，小目录不必为并行付调度开销。
    private const int SerialWarmupDirectories = 16;

    internal static long ComputeSize(string folder, CancellationToken cancellationToken = default)
    {
        ThreadGuard.AssertBackground(nameof(ComputeSize));
        cancellationToken.ThrowIfCancellationRequested();

        var walk = new SizeWalk(cancellationToken);
        walk.Push(folder);
        walk.Run(SerialWarmupDirectories, isRoot: true);

        var workers = walk.PendingCount == 0 ? 0 : MaxWorkers;
        if (workers <= 1)
        {
            walk.Run(int.MaxValue, isRoot: false);
            return walk.Total;
        }

        var helpers = new Task[workers - 1];
        for (var i = 0; i < helpers.Length; i++)
        {
            helpers[i] = Task.Factory.StartNew(() =>
            {
                using var background = BackgroundIoScope.Enter();
                walk.RunParallel();
            }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
        }
        walk.RunParallel();
        Task.WaitAll(helpers);
        walk.ThrowIfFailed();
        return walk.Total;
    }

    private sealed class SizeWalk(CancellationToken token)
    {
        private readonly Stack<string> _pending = new();
        private int _active;
        private long _total;
        private Exception? _failure;

        public long Total => Interlocked.Read(ref _total);

        public int PendingCount => _pending.Count;

        public void Push(string path) => _pending.Push(path);

        public void ThrowIfFailed()
        {
            if (_failure is not null)
            {
                System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(_failure);
            }
        }

        public void Run(int budget, bool isRoot)
        {
            var children = new List<string>();
            while (budget-- > 0 && _pending.TryPop(out var path))
            {
                token.ThrowIfCancellationRequested();
                _total += Measure(path, children, isRoot);
                isRoot = false;
                foreach (var child in children) _pending.Push(child);
                children.Clear();
            }
        }

        public void RunParallel()
        {
            var children = new List<string>();
            long total = 0;
            try
            {
                while (true)
                {
                    string path;
                    lock (_pending)
                    {
                        while (_pending.Count == 0 && _active > 0 && _failure is null)
                        {
                            Monitor.Wait(_pending);
                        }
                        if (_failure is not null || !_pending.TryPop(out path!)) break;
                        _active++;
                    }
                    try
                    {
                        token.ThrowIfCancellationRequested();
                        total += Measure(path, children, isRoot: false);
                    }
                    catch (Exception ex)
                    {
                        lock (_pending) _failure ??= ex;
                        children.Clear();
                    }
                    finally
                    {
                        lock (_pending)
                        {
                            foreach (var child in children) _pending.Push(child);
                            _active--;
                            if (children.Count > 0 || _active == 0 || _failure is not null)
                            {
                                Monitor.PulseAll(_pending);
                            }
                        }
                        children.Clear();
                    }
                }
            }
            finally
            {
                Interlocked.Add(ref _total, total);
            }
        }

        private long Measure(string path, List<string> children, bool isRoot)
        {
            try
            {
                using var reader = new SizeReader(path, children, token);
                while (reader.MoveNext()) { }
                token.ThrowIfCancellationRequested();
                return reader.Total;
            }
            catch (DirectoryNotFoundException) when (!isRoot)
            {
                // 扫描途中被删掉的子目录，与递归枚举的默认行为一致。
                return 0;
            }
        }
    }

    // 直接在枚举回调里累加 entry.Length，不为每个文件分配托管对象。
    private sealed class SizeReader(string path, List<string> children, CancellationToken token)
        : FileSystemEnumerator<bool>(path, SizeOptions)
    {
        private int _seen;

        public long Total { get; private set; }

        protected override bool ShouldIncludeEntry(ref FileSystemEntry entry)
        {
            if ((++_seen & 0x3FF) == 0 && token.IsCancellationRequested) return true;
            // 云端占位（OneDrive 按需文件）在本地没有内容：统计大小不等于
            // 读取内容，但把占位文件算进去会在状态栏给用户"这个目录有
            // 8 GB"的错觉，同时枚举占位目录会顺着层级走得很慢。占位文件
            // 不计入大小，占位目录不递归。
            if (CloudFileGuard.IsCloudPlaceholder(entry.Attributes)) return false;
            if (entry.IsDirectory) children.Add(entry.ToFullPath());
            else Total += entry.Length;
            return false;
        }

        protected override bool TransformEntry(ref FileSystemEntry entry) => true;
    }
}
