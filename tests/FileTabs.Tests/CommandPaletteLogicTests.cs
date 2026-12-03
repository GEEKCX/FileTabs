using FileTabs;

namespace FileTabs.Tests;

public sealed class CommandPaletteLogicTests
{
    private static CommandPaletteItem Item(
        CommandPaletteKind kind, string title, string subtitle = "", string? target = null)
        => new(kind, title, subtitle, target ?? title);

    private static List<CommandPaletteItem> Sample() =>
    [
        Item(CommandPaletteKind.WindowCommand, "刷新当前文件夹", "Ctrl+R", "refresh"),
        Item(CommandPaletteKind.WindowCommand, "新建标签页", "Ctrl+T", "new-tab"),
        Item(CommandPaletteKind.Extension, "批量重命名", "按模板批量改名，执行前预览冲突。", "batch-rename"),
        Item(CommandPaletteKind.Workspace, "工作区 A", "工作区 · 3 个标签", "工作区 A"),
        Item(CommandPaletteKind.Tab, @"C:\Windows", @"C:\Windows", @"C:\Windows"),
        Item(CommandPaletteKind.Recent, @"D:\Projects", "最近访问", @"D:\Projects"),
    ];

    [Fact]
    public void EmptyQueryKeepsEveryItem()
    {
        var filtered = CommandPaletteLogic.Filter(Sample(), "   ");
        Assert.Equal(Sample().Count, filtered.Count);
    }

    [Fact]
    public void MatchesTitleAndSubtitleCaseInsensitively()
    {
        var byTitle = CommandPaletteLogic.Filter(Sample(), "重命名");
        Assert.Single(byTitle);
        Assert.Equal(CommandPaletteKind.Extension, byTitle[0].Kind);

        var bySubtitle = CommandPaletteLogic.Filter(Sample(), "模板");
        Assert.Single(bySubtitle);
        Assert.Equal("批量重命名", bySubtitle[0].Title);

        // 路径大小写不同也要命中（Windows 路径语义）。
        var byPath = CommandPaletteLogic.Filter(Sample(), "c:\\windows");
        Assert.Single(byPath);
        Assert.Equal(CommandPaletteKind.Tab, byPath[0].Kind);
    }

    [Fact]
    public void EveryTokenMustMatch()
    {
        // 两个词分别在标题与副标题里，词序与位置都不同。
        var filtered = CommandPaletteLogic.Filter(Sample(), "刷新 ctrl");
        Assert.Single(filtered);
        Assert.Equal("刷新当前文件夹", filtered[0].Title);

        // 一个词不命中就整体不命中。
        Assert.Empty(CommandPaletteLogic.Filter(Sample(), "刷新 不存在的词"));
    }

    [Fact]
    public void TitlePrefixRanksBeforeContainsAndSubtitleOnly()
    {
        var items = new List<CommandPaletteItem>
        {
            Item(CommandPaletteKind.Recent, "打开 D 盘", "项目"),
            Item(CommandPaletteKind.WindowCommand, "重新打开项目", "Ctrl+O"),
            Item(CommandPaletteKind.Extension, "扩展", "打开项目功能页"),
        };

        var filtered = CommandPaletteLogic.Filter(items, "打开");
        Assert.Equal(3, filtered.Count);
        // 标题前缀最先，然后标题包含，最后仅副标题命中。
        Assert.Equal("打开 D 盘", filtered[0].Title);
        Assert.Equal("重新打开项目", filtered[1].Title);
        Assert.Equal("扩展", filtered[2].Title);
    }

    [Fact]
    public void ResultCountIsBounded()
    {
        var items = Enumerable.Range(0, CommandPaletteLogic.MaxResults + 25)
            .Select(index => Item(CommandPaletteKind.Tab, $"folder-{index:000}"))
            .ToList();

        var filtered = CommandPaletteLogic.Filter(items, "folder");
        Assert.Equal(CommandPaletteLogic.MaxResults, filtered.Count);
    }

    [Fact]
    public void MatchesAgreesWithFilter()
    {
        var item = Item(CommandPaletteKind.Extension, "目录清理", "找出空目录");
        Assert.True(CommandPaletteLogic.Matches(item, "目录"));
        Assert.True(CommandPaletteLogic.Matches(item, "空 目录"));
        Assert.False(CommandPaletteLogic.Matches(item, "重命名"));
        Assert.True(CommandPaletteLogic.Matches(item, ""));
    }

    [Fact]
    public void KindLabelsAreStable()
    {
        Assert.Equal("命令", Item(CommandPaletteKind.WindowCommand, "x").KindLabel);
        Assert.Equal("扩展", Item(CommandPaletteKind.Extension, "x").KindLabel);
        Assert.Equal("工作区", Item(CommandPaletteKind.Workspace, "x").KindLabel);
        Assert.Equal("标签", Item(CommandPaletteKind.Tab, "x").KindLabel);
        Assert.Equal("最近", Item(CommandPaletteKind.Recent, "x").KindLabel);
    }
}
