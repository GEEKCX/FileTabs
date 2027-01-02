using System.Diagnostics;
using System.IO;
using FileTabs;

namespace FileTabs.Tests;

[CollectionDefinition("LocalSearchCache", DisableParallelization = true)]
public sealed class LocalSearchCacheCollection;

/// <summary>
/// 本地目录内存索引：二次搜索命中、Watcher 增量、溢出重建、LRU 与句柄释放、
/// 以及与流式扫描结果一致。全程后台线程，不启动 GUI，不依赖 Everything。
/// </summary>
[Collection("LocalSearchCache")]
public sealed class LocalSearchIndexTests : IDisposable
{
    private const string BenchRoot = @"D:\Temp\ft-bench";
    private readonly string _sandbox;
    private readonly int _savedMaxEntries;
    private readonly long _savedMaxBytes;
    private readonly int _savedIdleMinutes;

    public LocalSearchIndexTests()
    {
        LocalSearchScanCache.Invalidate();
        _savedMaxEntries = AppSettings.Current.LocalSearchIndexMaxEntries;
        _savedMaxBytes = AppSettings.Current.LocalSearchIndexMaxBytes;
        _savedIdleMinutes = AppSettings.Current.LocalSearchIndexIdleMinutes;
        _sandbox = Path.Combine(BenchRoot, "case-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_sandbox);
    }

    public void Dispose()
    {
        AppSettings.Current.LocalSearchIndexMaxEntries = _savedMaxEntries;
        AppSettings.Current.LocalSearchIndexMaxBytes = _savedMaxBytes;
        AppSettings.Current.LocalSearchIndexIdleMinutes = _savedIdleMinutes;
        LocalSearchScanCache.Invalidate();
        TryDelete(BenchRoot);
    }

    [Fact]
    public void SecondSearchOnTwentyThousandFilesHitsMemoryIndexUnderFifteenMilliseconds()
    {
        var root = Path.Combine(BenchRoot, "twenty-k");
        Directory.CreateDirectory(root);
        for (var i = 0; i < 20_000; i++)
        {
            var folder = Path.Combine(root, "d" + (i / 100).ToString("000"));
            Directory.CreateDirectory(folder);
            File.WriteAllText(Path.Combine(folder, "file_" + i.ToString("00000") + ".txt"), "x");
        }

        var reuse = new LocalSearchOptions
        {
            ReuseScan = true,
            Limits = new LocalSearchLimits(50, TimeSpan.FromSeconds(30)),
        };

        var first = Run(root, "file_00042", reuse);
        Assert.Contains(first.Hits, hit => hit.Name == "file_00042.txt");
        Assert.True(LocalSearchScanCache.CachedEntryCount >= 20_000);

        var warmup = Run(root, "file_00042", reuse);
        Assert.Equal(first.Hits.Select(hit => hit.FullPath), warmup.Hits.Select(hit => hit.FullPath));

        var timed = Task.Run(() =>
        {
            var timer = Stopwatch.StartNew();
            var result = LocalDirectorySearchService.Search(
                root, LocalSearchQuery.Parse("file_19999"), reuse, CancellationToken.None);
            timer.Stop();
            return (result, timer.Elapsed);
        }).GetAwaiter().GetResult();

        Assert.Contains(timed.result.Hits, hit => hit.Name == "file_19999.txt");
        Assert.True(timed.Elapsed.TotalMilliseconds < 15,
            $"二次搜索耗时 {timed.Elapsed.TotalMilliseconds:0.###} ms，超过 15 ms。");
        Assert.Equal(LocalSearchStopReason.Completed, timed.result.Reason);
    }

    [Fact]
    public void WatcherAppliesCreateDeleteAndRename()
    {
        var root = Path.Combine(_sandbox, "watch");
        Directory.CreateDirectory(root);
        File.WriteAllText(Path.Combine(root, "invoice_a.pdf"), "x");
        Directory.CreateDirectory(Path.Combine(root, "sub"));
        File.WriteAllText(Path.Combine(root, "sub", "invoice_b.pdf"), "x");

        var reuse = new LocalSearchOptions { ReuseScan = true };
        Assert.Equal(2, Run(root, "invoice", reuse).Hits.Count);

        File.WriteAllText(Path.Combine(root, "sub", "invoice_c.pdf"), "x");
        WaitForHitCount(root, "invoice", reuse, 3);

        File.Delete(Path.Combine(root, "invoice_a.pdf"));
        WaitForMissing(root, "invoice_a", reuse);

        File.Move(Path.Combine(root, "sub", "invoice_b.pdf"), Path.Combine(root, "sub", "invoice_renamed.pdf"));
        WaitForHit(root, "invoice_renamed", reuse);
        WaitForMissing(root, "invoice_b", reuse);
    }

    [Fact]
    public void OverflowRebuildDoesNotReturnStaleEntries()
    {
        var root = Path.Combine(_sandbox, "overflow");
        Directory.CreateDirectory(root);
        File.WriteAllText(Path.Combine(root, "stale_old.txt"), "x");
        var reuse = new LocalSearchOptions { ReuseScan = true };
        Assert.Single(Run(root, "stale", reuse).Hits);

        File.Delete(Path.Combine(root, "stale_old.txt"));
        File.WriteAllText(Path.Combine(root, "stale_new.txt"), "x");
        LocalSearchScanCache.SimulateWatcherOverflow();

        var rebuilt = Run(root, "stale", reuse);
        Assert.DoesNotContain(rebuilt.Hits, hit => hit.Name == "stale_old.txt");
        Assert.Contains(rebuilt.Hits, hit => hit.Name == "stale_new.txt");
        Assert.Equal(LocalSearchStopReason.Completed, rebuilt.Reason);
    }

    [Fact]
    public void ExceedingEntryCapEvictsLeastRecentlyUsedRootAndReleasesHandles()
    {
        AppSettings.Current.LocalSearchIndexMaxEntries = 80;
        LocalSearchScanCache.Invalidate();

        var first = Path.Combine(_sandbox, "lru-a");
        var second = Path.Combine(_sandbox, "lru-b");
        Directory.CreateDirectory(first);
        Directory.CreateDirectory(second);
        for (var i = 0; i < 50; i++)
        {
            File.WriteAllText(Path.Combine(first, $"a_{i:00}.txt"), "x");
            File.WriteAllText(Path.Combine(second, $"b_{i:00}.txt"), "x");
        }

        var reuse = new LocalSearchOptions { ReuseScan = true };
        Assert.Equal(50, Run(first, "a_", reuse).Hits.Count);
        Assert.True(LocalSearchScanCache.CachedRootCount >= 1);

        Assert.Equal(50, Run(second, "b_", reuse).Hits.Count);
        Assert.True(LocalSearchScanCache.CachedRootCount <= 2);
        Assert.True(LocalSearchScanCache.CachedEntryCount <= 80
            || LocalSearchScanCache.CachedRootCount == 1);

        // 被淘汰或主动释放后，临时目录必须能立刻删掉，说明监视句柄已放开。
        LocalSearchScanCache.Invalidate();
        Directory.Delete(first, recursive: true);
        Directory.Delete(second, recursive: true);
        Assert.False(Directory.Exists(first));
        Assert.False(Directory.Exists(second));
    }

    [Fact]
    public void MemoryIndexMatchesStreamingScanExactly()
    {
        var root = Path.Combine(_sandbox, "equiv");
        Directory.CreateDirectory(root);
        for (var i = 0; i < 30; i++)
        {
            var folder = Path.Combine(root, "proj" + i.ToString("00"));
            Directory.CreateDirectory(folder);
            File.WriteAllText(Path.Combine(folder, "report.pdf"), "x");
            Directory.CreateDirectory(Path.Combine(folder, "img"));
            File.WriteAllText(Path.Combine(folder, "img", "photo.jpg"), "x");
            File.WriteAllText(Path.Combine(folder, "notes.txt"), "x");
        }

        var reuse = new LocalSearchOptions { ReuseScan = true };
        _ = Run(root, "warmup_index_only", reuse);

        foreach (var (text, type) in new[]
                 {
                     ("report", "all"), ("proj1 report", "all"), ("img\\ph", "all"),
                     ("proj", "image"), ("img", "folder"), ("nothing", "all"),
                     ("notes", "document"), ("photo", "image"),
                 })
        {
            var streaming = Run(root, text, options: null, typeTag: type);
            var indexed = Run(root, text, reuse, type);
            static LocalSearchHit Normalize(LocalSearchHit hit)
                => hit.IsFolder ? hit with { Modified = null } : hit;
            Assert.Equal(streaming.Hits.Select(Normalize), indexed.Hits.Select(Normalize));
            Assert.Equal(streaming.ScannedEntries, indexed.ScannedEntries);
            Assert.Equal(streaming.Reason, indexed.Reason);
            Assert.Equal(streaming.SkippedDirectories, indexed.SkippedDirectories);
            Assert.Equal(streaming.LinksNotFollowed, indexed.LinksNotFollowed);
        }
    }

    [Fact]
    public void InvalidateReadCachesDropsTheMemoryIndex()
    {
        var root = Path.Combine(_sandbox, "invalidate");
        Directory.CreateDirectory(root);
        File.WriteAllText(Path.Combine(root, "keep.txt"), "x");
        var reuse = new LocalSearchOptions { ReuseScan = true };
        Assert.Single(Run(root, "keep", reuse).Hits);
        Assert.True(LocalSearchScanCache.CachedEntryCount > 0);

        File.WriteAllText(Path.Combine(root, "keep_too.txt"), "x");
        ShellFileOperations.InvalidateReadCaches();
        Assert.Equal(0, LocalSearchScanCache.CachedEntryCount);
        Assert.Equal(2, Run(root, "keep", reuse).Hits.Count);
    }

    private static LocalSearchResult Run(
        string root,
        string query,
        LocalSearchOptions? options = null,
        string? typeTag = null)
        => Task.Run(() => LocalDirectorySearchService.Search(
            root, LocalSearchQuery.Parse(query, typeTag), options, CancellationToken.None))
            .GetAwaiter().GetResult();

    private static void WaitForHitCount(string root, string query, LocalSearchOptions options, int expected)
    {
        var deadline = Stopwatch.StartNew();
        var count = 0;
        while (deadline.Elapsed < TimeSpan.FromSeconds(5))
        {
            count = Run(root, query, options).Hits.Count;
            if (count == expected) return;
            Thread.Sleep(50);
        }
        Assert.Equal(expected, count);
    }

    private static void WaitForHit(string root, string query, LocalSearchOptions options)
    {
        var deadline = Stopwatch.StartNew();
        while (deadline.Elapsed < TimeSpan.FromSeconds(5))
        {
            if (Run(root, query, options).Hits.Any(hit =>
                    hit.Name.Contains(query, StringComparison.OrdinalIgnoreCase)))
            {
                return;
            }
            Thread.Sleep(50);
        }
        Assert.Contains(Run(root, query, options).Hits, hit =>
            hit.Name.Contains(query, StringComparison.OrdinalIgnoreCase));
    }

    private static void WaitForMissing(string root, string query, LocalSearchOptions options)
    {
        var deadline = Stopwatch.StartNew();
        while (deadline.Elapsed < TimeSpan.FromSeconds(5))
        {
            if (Run(root, query, options).Hits.Count == 0) return;
            Thread.Sleep(50);
        }
        Assert.Empty(Run(root, query, options).Hits);
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (Directory.Exists(path)) Directory.Delete(path, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }
}
