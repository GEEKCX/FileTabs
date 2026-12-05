using System.Diagnostics;
using System.IO;
using FileTabs;

namespace FileTabs.Tests;

public sealed class DirectoryFilterLogicTests
{
    private static DirectoryListingEntry Entry(string name, bool isFolder = false,
        FileAttributes attributes = FileAttributes.Normal)
        => new(@"C:\Dir\" + name, name, isFolder) { Attributes = attributes };

    private static readonly IReadOnlyList<DirectoryListingEntry> Sample =
    [
        Entry("invoice_2026_11.pdf"),
        Entry("invoice_2026_10.xlsx"),
        Entry("report_2026.docx"),
        Entry("notes.txt"),
        Entry("sub-alpha", isFolder: true),
        Entry("sub-beta", isFolder: true),
        Entry("desktop.ini", attributes: FileAttributes.Hidden | FileAttributes.System),
    ];

    [Fact]
    public void EverySpaceSeparatedTokenMustAppearCaseInsensitively()
    {
        var result = DirectoryFilterLogic.Filter(Sample, "INVOICE 2026");
        Assert.Equal(["invoice_2026_11.pdf", "invoice_2026_10.xlsx"], result.Matches.Select(m => m.Name));
        Assert.Equal(6, result.VisibleTotal);
        // 每个词都要出现："invoice notes" 没有哪一项同时包含两个词。
        Assert.Empty(DirectoryFilterLogic.Filter(Sample, "invoice notes").Matches);
    }

    [Fact]
    public void EmptyQueryMatchesEveryVisibleEntry()
    {
        var result = DirectoryFilterLogic.Filter(Sample, "   ");
        Assert.Equal(6, result.VisibleTotal);
        Assert.Equal(6, result.Matches.Count);
    }

    [Fact]
    public void FoldersOnlyKeepsFoldersAmongTheMatches()
    {
        var result = DirectoryFilterLogic.Filter(Sample, "sub", foldersOnly: true);
        Assert.Equal(["sub-alpha", "sub-beta"], result.Matches.Select(m => m.Name));
        // "总数"数的是目录里所有可见条目，不随"仅文件夹"变化。
        Assert.Equal(6, result.VisibleTotal);
    }

    [Fact]
    public void HiddenAndSystemEntriesStayOutOfResultsByDefault()
    {
        var hidden = DirectoryFilterLogic.Filter(Sample, "ini");
        Assert.Empty(hidden.Matches);
        Assert.Equal(6, hidden.VisibleTotal);

        var shown = DirectoryFilterLogic.Filter(Sample, "ini", includeHidden: true);
        Assert.Equal(["desktop.ini"], shown.Matches.Select(m => m.Name));
        Assert.Equal(7, shown.VisibleTotal);
    }

    [Fact]
    public void EntriesWithoutAttributeBitsCountAsVisible()
    {
        // 旧调用方构造的条目不带属性位（默认 0），不能因此被当成隐藏。
        var legacy = new[] { new DirectoryListingEntry(@"C:\Dir\a.txt", "a.txt", false) };
        Assert.Equal(1, DirectoryFilterLogic.Filter(legacy, "").VisibleTotal);
    }

    [Fact]
    public void FilterKeepsTheOrderItIsGiven()
    {
        IReadOnlyList<DirectoryListingEntry> reversed =
        [
            Entry("z.txt"), Entry("a.txt"), Entry("m", isFolder: true),
        ];
        Assert.Equal(
            ["z.txt", "a.txt", "m"],
            DirectoryFilterLogic.Filter(reversed, "").Matches.Select(m => m.Name));
    }

    [Fact]
    public void DisplayOrderPutsFoldersFirstThenUsesLogicalNames()
    {
        IReadOnlyList<DirectoryListingEntry> entries =
        [
            Entry("file10.txt"), Entry("file2.txt"), Entry("zeta", isFolder: true),
            Entry("file1.txt"), Entry("alpha"),
        ];
        var ordered = DirectoryFilterLogic.OrderForDisplay(entries);
        Assert.Equal(
            ["zeta", "alpha", "file1.txt", "file2.txt", "file10.txt"],
            ordered.Select(e => e.Name));
        // 原清单不被改动。
        Assert.Equal("file10.txt", entries[0].Name);
    }

    [Fact]
    public void CountTextMarksTruncatedListings()
    {
        Assert.Equal("匹配 7 / 428 项", DirectoryFilterLogic.FormatCount(7, 428, listingComplete: true));
        Assert.Equal("匹配 7 / 428+ 项", DirectoryFilterLogic.FormatCount(7, 428, listingComplete: false));
    }

    [Fact]
    public void NoMatchHintQuotesTheKeyword()
    {
        Assert.Equal("当前目录没有包含 \"invoice\" 的项目",
            DirectoryFilterLogic.NoMatchHint("  invoice "));
    }

    [Fact]
    public void TokenizeTrimsAndDropsEmptySegments()
    {
        Assert.Equal(["a", "b"], DirectoryFilterLogic.Tokenize("  a   b "));
        Assert.Empty(DirectoryFilterLogic.Tokenize(null));
        Assert.Empty(DirectoryFilterLogic.Tokenize("   "));
    }

    [Fact]
    public void FilteringAThousandEntriesStaysFarBelowTheLatencyBudget()
    {
        // PRD 第十章：1,000 项目录的过滤延迟目标 <= 25ms。这里只量纯计算
        // （清单已加载并排好序，正是每次按键真正走的那一段）。取 5 次里的
        // 最小值，排除 CI 机器上偶发的调度/GC 抖动。
        IReadOnlyList<DirectoryListingEntry> listing = DirectoryFilterLogic.OrderForDisplay(
            Enumerable.Range(0, 1_000)
                .Select(index => Entry(
                    index % 2 == 0 ? $"invoice_2026_{index:000}.pdf" : $"photo_{index:000}.jpg"))
                .ToArray());

        DirectoryFilterLogic.Filter(listing, "invoice");   // 预热
        var best = double.MaxValue;
        DirectoryFilterResult? result = null;
        for (var attempt = 0; attempt < 5; attempt++)
        {
            var stopwatch = Stopwatch.StartNew();
            result = DirectoryFilterLogic.Filter(listing, "invoice 2026");
            stopwatch.Stop();
            best = Math.Min(best, stopwatch.Elapsed.TotalMilliseconds);
        }

        Assert.Equal(500, result!.Matches.Count);
        Assert.True(best < 25,
            $"过滤 1,000 项耗时 {best:F2}ms，超过 25ms 目标");
    }
}
