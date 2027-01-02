using System.Diagnostics;
using System.IO;
using System.Security.Principal;
using FileTabs;

namespace FileTabs.Tests;

/// <summary>
/// 本地递归搜索：真实文件系统上的行为测试——广度优先与首屏、多词与路径
/// 匹配、类型筛选、命中/时间硬上限、取消、符号链接成环、无权限目录、隐藏项。
/// 每个测试用自己的一次性临时目录，结束后整体删除。
/// </summary>
[Collection("LocalSearchCache")]
public sealed class LocalDirectorySearchServiceTests : IDisposable
{
    private readonly string _sandbox;
    private readonly string _root;

    public LocalDirectorySearchServiceTests()
    {
        LocalSearchScanCache.Invalidate();
        _sandbox = Path.Combine(
            Path.GetTempPath(), "filetabs-local-search-" + Guid.NewGuid().ToString("N"));
        _root = Path.Combine(_sandbox, "root");
        Directory.CreateDirectory(_root);
    }

    public void Dispose()
    {
        // 先单独摘掉 junction，再删沙盒：即使递归删除真的穿过链接，
        // 目标也只是沙盒里的 root 自己。
        var link = Path.Combine(_root, "loop");
        try
        {
            LocalSearchScanCache.Invalidate();
            if (Directory.Exists(link)) Directory.Delete(link);
            if (Directory.Exists(_sandbox)) Directory.Delete(_sandbox, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // 清理失败不影响断言；系统临时目录会自行清理。
        }
    }

    private string AddFile(string relative)
    {
        var path = Path.Combine(_root, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        System.IO.File.WriteAllText(path, "x");
        return path;
    }

    private string AddFolder(string relative)
    {
        var path = Path.Combine(_root, relative);
        Directory.CreateDirectory(path);
        return path;
    }

    // 与产品代码一致：扫描永远在后台线程上跑。
    private LocalSearchResult Run(
        string query,
        LocalSearchOptions? options = null,
        string? typeTag = null,
        CancellationToken token = default,
        Action<LocalSearchProgress>? onProgress = null,
        string? root = null)
        => Task.Run(() => LocalDirectorySearchService.Search(
            root ?? _root, LocalSearchQuery.Parse(query, typeTag), options, token, onProgress))
            .GetAwaiter().GetResult();

    [Fact]
    public void FindsMatchesBreadthFirstSoTheRootReportsFirst()
    {
        AddFile("invoice_root.pdf");
        AddFile("notes.txt");
        AddFile("2026\\report-final.xlsx");
        AddFile("a\\invoice_a.txt");
        AddFile("b\\c\\d\\invoice_deep.pdf");

        var result = Run("invoice");

        Assert.Equal(
            ["invoice_root.pdf", "invoice_a.txt", "invoice_deep.pdf"],
            result.Hits.Select(hit => hit.Name));
        Assert.Equal(LocalSearchStopReason.Completed, result.Reason);
        Assert.False(result.IsTruncated);
        Assert.Equal(0, result.SkippedDirectories);
        Assert.Equal(Path.Combine(_root, "a", "invoice_a.txt"), result.Hits[1].FullPath);
    }

    [Fact]
    public void EveryTokenMustAppearInNameOrRelativePath()
    {
        AddFile("2026\\report-final.xlsx");
        AddFile("report\\2026-final.txt");
        AddFile("report-old.docx");
        AddFile("2026\\budget.xlsx");

        var result = Run("report 2026");
        Assert.Equal(
            ["report-final.xlsx", "2026-final.txt"],
            result.Hits.Select(hit => hit.Name));
        Assert.Empty(Run("report budget").Hits);
    }

    [Fact]
    public void TypeFilterFollowsTheSameExtensionTableAsEverything()
    {
        AddFile("a.PDF");
        AddFile("b.jpg");
        AddFile("c.mp3");
        AddFolder("alpha");

        Assert.Equal(["a.PDF"], Run("", typeTag: "document").Hits.Select(hit => hit.Name));
        Assert.Equal(["b.jpg"], Run("", typeTag: "image").Hits.Select(hit => hit.Name));
        Assert.Equal(["c.mp3"], Run("", typeTag: "audio").Hits.Select(hit => hit.Name));
        // "文件夹"筛选只留目录，不管它的名字像不像文件。
        Assert.Equal(["alpha"], Run("a", typeTag: "folder").Hits.Select(hit => hit.Name));
        Assert.True(Run("alpha", typeTag: "folder").Hits[0].IsFolder);
    }

    [Fact]
    public void HitLimitStopsAtExactlyTheCap()
    {
        for (var index = 0; index < 30; index++) AddFile($"hit_{index:00}.txt");

        var result = Run("hit", new LocalSearchOptions
        {
            Limits = new LocalSearchLimits(5, TimeSpan.FromSeconds(5)),
        });

        Assert.Equal(5, result.Hits.Count);
        Assert.Equal(LocalSearchStopReason.HitLimit, result.Reason);
        Assert.True(result.IsTruncated);
    }

    [Fact]
    public void ExhaustedTimeBudgetReturnsImmediatelyAsTruncated()
    {
        for (var index = 0; index < 200; index++) AddFile($"hit_{index:00}.txt");

        var result = Run("hit", new LocalSearchOptions
        {
            Limits = new LocalSearchLimits(2_000, TimeSpan.Zero),
        });

        Assert.Equal(LocalSearchStopReason.Timeout, result.Reason);
        Assert.True(result.IsTruncated);
        Assert.Empty(result.Hits);
    }

    [Fact]
    public void CancellationBeforeTheScanReturnsNoHits()
    {
        AddFile("invoice_a.pdf");
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();

        var result = Run("invoice", token: cancelled.Token);

        Assert.Equal(LocalSearchStopReason.Cancelled, result.Reason);
        Assert.Empty(result.Hits);
        Assert.False(result.IsTruncated);
    }

    [Fact]
    public void CancellationDuringTheScanKeepsTheHitsFoundSoFar()
    {
        for (var index = 0; index < 300; index++) AddFile($"hit_{index:00}.txt");
        for (var folder = 0; folder < 5; folder++) AddFile($"sub{folder}\\hit_nested.txt");
        using var stop = new CancellationTokenSource();

        // 进度间隔设为 0：根目录扫到第 64 项时就发出第一份快照，回调在那里
        // 取消；下一个检查点（第 128 项）立刻停下，子目录一条都不会被扫到。
        var result = Run("hit", options: new LocalSearchOptions { ProgressIntervalMs = 0 },
            token: stop.Token, onProgress: progress =>
            {
                if (!progress.Finished) stop.Cancel();
            });

        Assert.Equal(LocalSearchStopReason.Cancelled, result.Reason);
        Assert.InRange(result.Hits.Count, 64, 300);
        Assert.DoesNotContain(result.Hits, hit => hit.Name == "hit_nested.txt");
        Assert.False(result.IsTruncated);
    }

    [Fact]
    public void ProgressReportsIntermediateSnapshotsAndAFinalOne()
    {
        AddFile("invoice_root.pdf");
        AddFile("sub\\invoice_nested.pdf");
        var reports = new List<LocalSearchProgress>();

        var result = Run("invoice", onProgress: reports.Add);

        Assert.Equal(2, reports.Count);
        var first = reports[0];
        Assert.False(first.Finished);
        // 根目录一扫完就推：首批结果全是根目录的，不等子目录。
        Assert.Equal(["invoice_root.pdf"], first.Hits.Select(hit => hit.Name));

        var last = reports[^1];
        Assert.True(last.Finished);
        Assert.Same(result, last.Result);
        Assert.Equal(2, last.Hits.Count);
    }

    [Fact]
    public void JunctionLoopsAreNotFollowed()
    {
        AddFile("invoice_a.pdf");
        AddFile("invoice_b.pdf");
        var created = TryCreateJunction(Path.Combine(_root, "loop"), _root);

        var result = Run("invoice");

        Assert.Equal(LocalSearchStopReason.Completed, result.Reason);
        if (created)
        {
            // 没有穿过去：根目录的两条命中各只报一次。
            Assert.Equal(2, result.Hits.Count);
            Assert.Equal(1, result.LinksNotFollowed);
            var link = Assert.Single(Run("loop").Hits);
            Assert.True(link.IsFolder);
            Assert.Equal(Path.Combine(_root, "loop"), link.FullPath);
        }
        else
        {
            // 这台机器上建不了 junction（极少见）：至少确认没有链接时的基线。
            Assert.Equal(2, result.Hits.Count);
            Assert.Equal(0, result.LinksNotFollowed);
        }
    }

    [Fact]
    public void UnauthorizedDirectoriesAreCountedAndSkipped()
    {
        AddFile("invoice_a.pdf");
        var locked = Path.GetDirectoryName(AddFile("locked\\secret_invoice.pdf"))!;
        var denied = TryDenyListing(locked);
        try
        {
            var result = Run("invoice");

            Assert.Equal(LocalSearchStopReason.Completed, result.Reason);
            if (denied)
            {
                // 受限目录里的命中拿不到，但扫描继续，别的结果照常返回。
                Assert.Equal(["invoice_a.pdf"], result.Hits.Select(hit => hit.Name));
                Assert.Equal(1, result.SkippedDirectories);
            }
            else
            {
                // 这台机器上改不了 ACL（极少见）：至少确认无限制时的基线。
                Assert.Equal(2, result.Hits.Count);
                Assert.Equal(0, result.SkippedDirectories);
            }
        }
        finally
        {
            if (denied) AllowListingAgain(locked);
        }
    }

    [Fact]
    public void HiddenAndSystemEntriesAreSkippedUnlessRequested()
    {
        AddFile("invoice_visible.pdf");
        System.IO.File.SetAttributes(
            AddFile("invoice_hidden.pdf"), FileAttributes.Hidden);
        System.IO.File.SetAttributes(
            AddFile("invoice_system.pdf"), FileAttributes.System);
        System.IO.File.SetAttributes(AddFolder("hidden_dir"), FileAttributes.Hidden);
        AddFile("hidden_dir\\invoice_in_hidden_dir.txt");

        // 文件与目录在同一层里谁先被枚举到取决于文件系统，所以按名字排序后比较。
        Assert.Equal(["invoice_visible.pdf"], Run("invoice").Hits.Select(hit => hit.Name));
        Assert.Equal(
            new[] { "invoice_in_hidden_dir.txt", "invoice_hidden.pdf", "invoice_system.pdf", "invoice_visible.pdf" }.Order(),
            Run("invoice", new LocalSearchOptions { IncludeHidden = true })
                .Hits.Select(hit => hit.Name).Order());
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("sub")]
    public void RootsThatAreNotFileSystemDirectoriesYieldAnEmptyResult(string root)
    {
        var result = Run("invoice", root: root);
        Assert.Equal(LocalSearchResult.Empty, result);
    }

    [Fact]
    public void NullRootYieldsAnEmptyResult()
    {
        var result = Task.Run(() => LocalDirectorySearchService.Search(
            null!, LocalSearchQuery.Parse("invoice"), null, CancellationToken.None)).GetAwaiter().GetResult();
        Assert.Same(LocalSearchResult.Empty, result);
    }

    [Fact]
    public void MissingRootYieldsAnEmptyResult()
    {
        var result = Run("invoice", root: Path.Combine(_sandbox, "does-not-exist"));
        Assert.Empty(result.Hits);
        Assert.Equal(LocalSearchStopReason.Completed, result.Reason);
        Assert.Equal(0, result.SkippedDirectories);
    }

    [Fact]
    public void ParallelScanKeepsBreadthFirstOrder()
    {
        for (var index = 0; index < 40; index++)
        {
            AddFile($"d{index:00}\\hit_1.txt");
            AddFile($"d{index:00}\\inner\\hit_2.txt");
        }

        var result = Run("hit");

        Assert.Equal(80, result.Hits.Count);
        Assert.All(result.Hits.Take(40), hit => Assert.Equal("hit_1.txt", hit.Name));
        Assert.All(result.Hits.Skip(40), hit => Assert.Equal("hit_2.txt", hit.Name));
        for (var index = 0; index < 40; index++)
        {
            Assert.Equal(result.Hits[index].Path, Path.GetDirectoryName(result.Hits[index + 40].Path));
        }
    }

    [Fact]
    public void ReusedScanMatchesAFreshScan()
    {
        for (var index = 0; index < 20; index++)
        {
            AddFile($"proj{index:00}\\report.pdf");
            AddFile($"proj{index:00}\\img\\photo.jpg");
        }
        var reuse = new LocalSearchOptions { ReuseScan = true };

        // 先在中途触顶，留下半棵树，再验证续扫结果。
        var capped = Run("report", reuse with { Limits = new LocalSearchLimits(5, TimeSpan.FromSeconds(5)) });
        Assert.Equal(LocalSearchStopReason.HitLimit, capped.Reason);

        foreach (var (text, type) in new[]
                 {
                     ("report", "all"), ("proj1 report", "all"), ("img\\ph", "all"),
                     ("proj", "image"), ("img", "folder"), ("nothing", "all"),
                 })
        {
            var fresh = Run(text, typeTag: type);
            var reused = Run(text, reuse, type);
            // NTFS 会延迟更新父目录索引里的子目录时间戳，目录不比较修改时间。
            static LocalSearchHit Normalize(LocalSearchHit hit)
                => hit.IsFolder ? hit with { Modified = null } : hit;
            Assert.Equal(fresh.Hits.Select(Normalize), reused.Hits.Select(Normalize));
            Assert.Equal(fresh.ScannedEntries, reused.ScannedEntries);
            Assert.Equal(fresh.Reason, reused.Reason);
        }
        Assert.Equal(20, Run("img\\ph", reuse).Hits.Count);
    }

    [Fact]
    public void ReusedScanSeesNewFiles()
    {
        AddFile("sub\\invoice_a.pdf");
        var reuse = new LocalSearchOptions { ReuseScan = true };
        Assert.Single(Run("invoice", reuse).Hits);

        AddFile("sub\\invoice_b.pdf");
        var deadline = Stopwatch.StartNew();
        var count = 1;
        while (count < 2 && deadline.Elapsed < TimeSpan.FromSeconds(5))
        {
            Thread.Sleep(50);
            count = Run("invoice", reuse).Hits.Count;
        }
        Assert.Equal(2, count);

        AddFile("invoice_c.pdf");
        ShellFileOperations.InvalidateReadCaches();
        Assert.Equal(3, Run("invoice", reuse).Hits.Count);
    }

    [Fact]
    public void DefaultLimitsMatchThePrd()
    {
        Assert.Equal(2_000, LocalSearchLimits.Default.MaxHits);
        Assert.Equal(TimeSpan.FromSeconds(5), LocalSearchLimits.Default.MaxDuration);
        Assert.Equal(LocalSearchLimits.Default, LocalSearchOptions.Default.Limits);
    }

    // ---------- 测试环境的进程辅助 ----------

    private static bool TryCreateJunction(string link, string target)
    {
        try
        {
            // mklink /J 不需要管理员权限，也不需要开发者模式。
            using var process = Process.Start(new ProcessStartInfo("cmd.exe")
            {
                Arguments = $"/c mklink /J \"{link}\" \"{target}\"",
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
            });
            process!.WaitForExit();
            return process.ExitCode == 0 && Directory.Exists(link);
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception
            or InvalidOperationException or IOException)
        {
            return false;
        }
    }

    private static bool TryDenyListing(string directory)
    {
        try
        {
            // 对当前用户拒绝"列出目录"：即使测试进程以管理员身份运行，
            // 针对用户 SID 的拒绝项同样生效。
            var account = "*" + WindowsIdentity.GetCurrent().User!.Value;
            return RunTool("icacls.exe", directory, "/deny", $"{account}:(OI)(CI)(RX)") == 0;
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception
            or InvalidOperationException or IOException)
        {
            return false;
        }
    }

    private static void AllowListingAgain(string directory)
    {
        var account = "*" + WindowsIdentity.GetCurrent().User!.Value;
        _ = RunTool("icacls.exe", directory, "/remove:d", account);
    }

    private static int RunTool(string fileName, params string[] arguments)
    {
        var startInfo = new ProcessStartInfo(fileName)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
        };
        // ArgumentList 逐项传参，路径里有空格也不会被拆开。
        foreach (var argument in arguments) startInfo.ArgumentList.Add(argument);
        using var process = Process.Start(startInfo);
        process!.WaitForExit();
        return process.ExitCode;
    }
}
