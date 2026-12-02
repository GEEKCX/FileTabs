using FileTabs;
using Microsoft.WindowsAPICodePack.Controls;

namespace FileTabs.Tests;

public class FolderViewMemoryTests
{
    [Theory]
    [InlineData(ExplorerBrowserViewMode.Details, null, "Details")]
    [InlineData(ExplorerBrowserViewMode.List, null, "List")]
    [InlineData(ExplorerBrowserViewMode.SmallIcon, null, "SmallIcon")]
    [InlineData(ExplorerBrowserViewMode.Icon, null, "Icon")]
    [InlineData(ExplorerBrowserViewMode.Tile, null, "Tile")]
    [InlineData(ExplorerBrowserViewMode.Content, null, "Content")]
    [InlineData(ExplorerBrowserViewMode.Thumbnail, 96, "LargeIcon")]
    [InlineData(ExplorerBrowserViewMode.Thumbnail, 256, "ExtraLargeIcon")]
    [InlineData(ExplorerBrowserViewMode.Thumbnail, null, "LargeIcon")]
    [InlineData(ExplorerBrowserViewMode.Auto, null, null)]
    public void TagFor_MapsViewModeToMenuTag(
        ExplorerBrowserViewMode mode, int? thumbnailSize, string? expected)
    {
        Assert.Equal(expected, FolderViewMemory.TagFor(mode, thumbnailSize));
    }

    [Theory]
    [InlineData("Details", ExplorerBrowserViewMode.Details)]
    [InlineData("List", ExplorerBrowserViewMode.List)]
    [InlineData("SmallIcon", ExplorerBrowserViewMode.SmallIcon)]
    [InlineData("Icon", ExplorerBrowserViewMode.Icon)]
    [InlineData("LargeIcon", ExplorerBrowserViewMode.Thumbnail)]
    [InlineData("ExtraLargeIcon", ExplorerBrowserViewMode.Thumbnail)]
    [InlineData("Tile", ExplorerBrowserViewMode.Tile)]
    [InlineData("Content", ExplorerBrowserViewMode.Content)]
    [InlineData("nonsense", null)]
    public void ModeFor_MapsMenuTagToViewMode(string tag, ExplorerBrowserViewMode? expected)
    {
        Assert.Equal(expected, FolderViewMemory.ModeFor(tag));
    }

    [Fact]
    public void ThumbnailSizeFor_DistinguishesIconSizes()
    {
        Assert.Equal(96, FolderViewMemory.ThumbnailSizeFor("LargeIcon"));
        Assert.Equal(256, FolderViewMemory.ThumbnailSizeFor("ExtraLargeIcon"));
        Assert.Null(FolderViewMemory.ThumbnailSizeFor("Details"));
    }

    [Fact]
    public void TagFor_AutoHasNoSavedTag()
    {
        Assert.Null(FolderViewMemory.TagFor(ExplorerBrowserViewMode.Auto, null));
    }

    [Fact]
    public void Upsert_ReplacesSamePathAndEvictsOldest()
    {
        var views = new List<FolderViewEntry>();
        for (var i = 0; i < 500; i++)
        {
            FolderViewMemory.Upsert(views, $@"C:\dir{i}", "Details", DateTime.Now, limit: 500);
        }
        Assert.Equal(500, views.Count);
        Assert.Equal(@"C:\dir499", views[0].Path);

        // 同路径（大小写不同）只更新，不增加条目。
        FolderViewMemory.Upsert(views, @"c:\DIR499", "List", DateTime.Now, limit: 500);
        Assert.Equal(500, views.Count);
        Assert.Equal(@"c:\DIR499", views[0].Path);
        Assert.Equal("List", views[0].Tag);
        Assert.DoesNotContain(views, entry => entry.Path == @"C:\dir499");

        // 新增一条淘汰最旧的一条，且容量不超。
        FolderViewMemory.Upsert(views, @"C:\new", "Icon", DateTime.Now, limit: 500);
        Assert.Equal(500, views.Count);
        Assert.Equal(@"C:\new", views[0].Path);
        Assert.DoesNotContain(views, entry => entry.Path == @"C:\dir0");
    }
}
