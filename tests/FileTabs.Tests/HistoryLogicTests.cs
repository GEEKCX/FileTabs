using System.IO;
using System.Text.Json;

namespace FileTabs.Tests;

public sealed class HistoryLogicTests
{
    // 2026-12-31 是周四。
    private static readonly DateTime Now = new(2026, 12, 31, 15, 0, 0);

    private static RecentLocation At(string path, DateTime time, int visits = 1)
        => new() { Path = path, VisitedAt = time, VisitCount = visits };

    [Fact]
    public void RecordCountsRevisitsButNotRefreshes()
    {
        var list = new List<RecentLocation>();
        Assert.True(HistoryLogic.Record(list, @"D:\a", Now));
        Assert.False(HistoryLogic.Record(list, @"d:\A\", Now.AddMinutes(1)));
        Assert.Equal(1, list[0].VisitCount);
        HistoryLogic.Record(list, @"D:\b", Now.AddMinutes(2));
        HistoryLogic.Record(list, @"D:\a", Now.AddMinutes(3));
        Assert.Equal(2, list.Count);
        Assert.Equal(@"D:\a", list[0].Path);
        Assert.Equal(2, list[0].VisitCount);
    }

    [Fact]
    public void LegacyEntriesCountAsOneVisit()
    {
        var item = JsonSerializer.Deserialize<RecentLocation>("""{"Path":"D:\\a","VisitedAt":"2026-01-01T00:00:00"}""")!;
        Assert.Equal(1, HistoryLogic.Visits(item));
        Assert.Equal(1, HistoryLogic.Visits(At(@"D:\a", Now, 0)));
    }

    [Fact]
    public void MergeAddsEarlierVisits()
    {
        var list = new List<RecentLocation> { At(@"D:\a", Now) };
        HistoryLogic.Merge(list, [At(@"D:\a", Now.AddDays(-1), 5), At(@"D:\b", Now.AddDays(-2))], Now);
        Assert.Equal(6, list[0].VisitCount);
        Assert.Equal(@"D:\b", list[1].Path);
    }

    [Fact]
    public void EvictionDropsOneOffVisitsFirst()
    {
        var list = Enumerable.Range(0, HistoryLogic.Capacity)
            .Select(i => At($@"D:\f{i}", Now.AddMinutes(-i - 1), i == 300 ? 1 : 3)).ToList();
        HistoryLogic.Record(list, @"D:\new", Now);
        Assert.Equal(HistoryLogic.Capacity, list.Count);
        Assert.Equal(@"D:\new", list[0].Path);
        Assert.DoesNotContain(list, item => item.Path == @"D:\f300");

        HistoryLogic.Record(list, @"D:\newer", Now.AddMinutes(1));
        Assert.Contains(list, item => item.Path == @"D:\new");
        Assert.DoesNotContain(list, item => item.Path == @"D:\f499");
    }

    [Fact]
    public void FrequentFoldersRankHigher()
    {
        var ranked = HistoryLogic.RankByUsage(
            [At(@"D:\once", Now), At(@"D:\often", Now.AddDays(-2), 20), At(@"D:\tie", Now)], Now);
        Assert.Equal([@"D:\often", @"D:\once", @"D:\tie"], ranked.Select(r => r.Path));
    }

    [Fact]
    public void PaletteRanksRecentItemsByWeight()
    {
        CommandPaletteItem Recent(string path, double weight)
            => new(CommandPaletteKind.Recent, path, "最近访问", path) { Weight = weight };
        var items = new[]
        {
            Recent(@"C:\work", 1),
            new CommandPaletteItem(CommandPaletteKind.Tab, @"D:\work", @"D:\work", @"D:\work"),
            Recent(@"E:\work", 5),
        };
        Assert.Equal([@"E:\work", @"D:\work", @"C:\work"],
            CommandPaletteLogic.Filter(items, "work").Select(i => i.Title));
    }

    [Fact]
    public void ClearRangesAndUndo()
    {
        var list = new List<RecentLocation>
        {
            At(@"D:\a", Now.AddMinutes(-10)), At(@"D:\b", Now.AddHours(-5)), At(@"D:\c", Now.AddDays(-1)),
        };
        Assert.Single(list, i => HistoryLogic.InRange(i.VisitedAt, HistoryClearRange.LastHour, Now));
        var removed = HistoryLogic.Remove(list, i => HistoryLogic.InRange(i.VisitedAt, HistoryClearRange.Today, Now));
        Assert.Equal(2, removed.Count);
        Assert.Single(list);
        HistoryLogic.Restore(list, removed, Now);
        Assert.Equal([@"D:\a", @"D:\b", @"D:\c"], list.Select(i => i.Path));
        Assert.Equal(3, HistoryLogic.Remove(list, i => HistoryLogic.InRange(i.VisitedAt, HistoryClearRange.All, Now)).Count);
    }

    [Theory]
    [InlineData(0, "今天", "15:00")]
    [InlineData(1, "昨天", "15:00")]
    [InlineData(3, "本周", "周一")]
    [InlineData(4, "更早", "12月27日")]
    [InlineData(400, "更早", "2025年11月26日")]
    public void GroupsAndShortTimes(int daysAgo, string group, string time)
    {
        var at = Now.AddDays(-daysAgo);
        Assert.Equal(group, HistoryLogic.GroupTitle(HistoryLogic.GroupOf(at, Now)));
        Assert.Equal(time, HistoryLogic.TimeText(at, Now));
    }

    [Fact]
    public void YesterdayWinsOnMondayAndSearchShowsTheDay()
    {
        var monday = new DateTime(2026, 12, 28, 9, 0, 0);
        Assert.Equal(HistoryGroup.Yesterday, HistoryLogic.GroupOf(monday.AddDays(-1), monday));
        Assert.Equal("昨天 15:00", HistoryLogic.TimeText(Now.AddDays(-1), Now, standalone: true));
    }

    [Fact]
    public void SearchMatchesAllTermsAndPrefersNames()
    {
        var entries = new[]
        {
            HistoryLogic.Describe(@"D:\素材\2026", Now),
            HistoryLogic.Describe(@"D:\旧素材", Now),
            HistoryLogic.Describe(@"D:\工作\素材库", Now),
            HistoryLogic.Describe("::{645FF040-5081-101B-9F08-00AA002F954E}", Now, "回收站"),
        };
        Assert.Equal("2026", entries[0].Name);
        Assert.Equal(@"D:\素材", entries[0].Parent);
        Assert.Equal(["素材库", "旧素材", "2026"],
            HistoryLogic.Search(entries, HistoryLogic.Terms(" 素材 ")).Select(e => e.Name));
        Assert.Single(HistoryLogic.Search(entries, HistoryLogic.Terms("工作  素材")));
        Assert.Single(HistoryLogic.Search(entries, HistoryLogic.Terms("工作/素材")));
        Assert.Equal("回收站", Assert.Single(HistoryLogic.Search(entries, ["回收"])).Name);
        Assert.Empty(HistoryLogic.Search(entries, ["645F"]));
    }

    [Fact]
    public void LongParentsKeepTheNearestFolders()
    {
        Assert.Equal(@"D:\work", HistoryLogic.ShortenParent(@"D:\work", 30));
        Assert.Equal(@"C:\…\2026\clients", HistoryLogic.ShortenParent(@"C:\Users\someone\Documents\2026\clients", 20));
    }

    [Fact]
    public void HighlightMergesOverlaps()
    {
        var segments = HistoryLogic.Highlight("Projects", ["pro", "roj", "S"]);
        Assert.Equal([new RenameSegment("Proj", true), new RenameSegment("ect", false), new RenameSegment("s", true)], segments);
    }

    [Fact]
    public void ProbeSkipsNetworkAndFindsOnlyMissingFolders()
    {
        Assert.False(HistoryLogic.CanProbe(@"\\nas\share\a"));
        Assert.False(HistoryLogic.CanProbe(@"C:\"));
        Assert.False(HistoryLogic.CanProbe("::{20D04FE0-3AEA-1069-A2D8-08002B30309D}"));

        var root = Directory.CreateTempSubdirectory("ft-history").FullName;
        try
        {
            if (new DriveInfo(root[..3]).DriveType != DriveType.Fixed) return;
            var zip = Path.Combine(root, "a.zip");
            File.WriteAllText(zip, "x");
            var gone = Path.Combine(root, "gone", "deep");
            var missing = HistoryLogic.FindMissing([root, gone, Path.Combine(zip, "inner")], default);
            Assert.Equal([gone], missing);
        }
        finally { Directory.Delete(root, true); }
    }
}
