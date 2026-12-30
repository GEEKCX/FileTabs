namespace FileTabs.Tests;

public sealed class ChromeLayoutLogicTests
{
    private static readonly string[] Ids = ["a", "b", "c"];

    [Fact]
    public void Bars_DefaultAndRepairInvalidInput()
    {
        Assert.Equal(["address", "bookmarks", "toolbar"], ChromeLayoutLogic.NormalizeBars(null));
        Assert.Equal(["toolbar", "address", "bookmarks"],
            ChromeLayoutLogic.NormalizeBars(["toolbar", "nope", "toolbar"]));
    }

    [Theory]
    [InlineData("toolbar", 0, "toolbar,address,bookmarks")]
    [InlineData("address", 9, "bookmarks,toolbar,address")]
    [InlineData("bookmarks", -3, "bookmarks,address,toolbar")]
    public void MoveBar_ClampsToRange(string bar, int index, string expected)
        => Assert.Equal(expected, string.Join(',', ChromeLayoutLogic.MoveBar(null, bar, index)));

    [Fact]
    public void Extensions_StartInTheDefaultZone()
        => Assert.Equal(Ids, ChromeLayoutLogic.Resolve(new ChromeLayoutSettings(), Ids)[ChromeLayoutLogic.DefaultZone]);

    [Fact]
    public void MoveExtension_ReordersAndChangesZone()
    {
        var layout = new ChromeLayoutSettings();
        ChromeLayoutLogic.MoveExtension(layout, Ids, "c", ChromeLayoutLogic.DefaultZone, 0);
        ChromeLayoutLogic.MoveExtension(layout, Ids, "a", ChromeLayoutLogic.AddressLeft, 5);
        var zones = ChromeLayoutLogic.Resolve(layout, Ids);
        Assert.Equal(["c", "b"], zones[ChromeLayoutLogic.DefaultZone]);
        Assert.Equal(["a"], zones[ChromeLayoutLogic.AddressLeft]);

        ChromeLayoutLogic.MoveExtension(layout, Ids, "a", "unknown", 0);
        Assert.Equal(["a"], ChromeLayoutLogic.Resolve(layout, Ids)[ChromeLayoutLogic.AddressLeft]);
    }

    [Fact]
    public void MoveExtension_KeepsThePlaceOfDisabledExtensions()
    {
        var layout = new ChromeLayoutSettings();
        ChromeLayoutLogic.MoveExtension(layout, Ids, "a", ChromeLayoutLogic.Bookmarks, 0);
        ChromeLayoutLogic.MoveExtension(layout, ["b", "c"], "c", ChromeLayoutLogic.AddressRight, 0);
        Assert.Equal(["a"], ChromeLayoutLogic.Resolve(layout, Ids)[ChromeLayoutLogic.Bookmarks]);
    }

    [Fact]
    public void Resolve_IgnoresDuplicatesAndUnknownZones()
    {
        var layout = new ChromeLayoutSettings();
        layout.ExtensionZones["gone"] = ["a"];
        layout.ExtensionZones[ChromeLayoutLogic.AddressLeft] = ["b", "b"];
        layout.ExtensionZones[ChromeLayoutLogic.Bookmarks] = ["b"];
        var zones = ChromeLayoutLogic.Resolve(layout, Ids);
        Assert.Equal(["b"], zones[ChromeLayoutLogic.AddressLeft]);
        Assert.Empty(zones[ChromeLayoutLogic.Bookmarks]);
        Assert.Equal(["a", "c"], zones[ChromeLayoutLogic.DefaultZone]);
    }

    [Fact]
    public void Reset_RestoresDefaults()
    {
        var layout = new ChromeLayoutSettings { BarOrder = ["toolbar"] };
        ChromeLayoutLogic.MoveExtension(layout, Ids, "a", ChromeLayoutLogic.Bookmarks, 0);
        ChromeLayoutLogic.Reset(layout);
        Assert.True(ChromeLayoutLogic.IsDefaultBars(ChromeLayoutLogic.NormalizeBars(layout.BarOrder)));
        Assert.Equal(Ids, ChromeLayoutLogic.Resolve(layout, Ids)[ChromeLayoutLogic.DefaultZone]);
    }

    [Fact]
    public void Capacity_ShrinksWithTheWindow()
    {
        Assert.Equal(0, ChromeLayoutLogic.AddressCapacity(500));
        Assert.True(ChromeLayoutLogic.AddressCapacity(1000) >= 7);
        Assert.True(ChromeLayoutLogic.BookmarkCapacity(500) < ChromeLayoutLogic.BookmarkCapacity(1000));
    }

    [Fact]
    public void ForcedOverflow_ReservesRoomForTheOverflowButton()
    {
        Assert.Equal(0, CommandBarLayout.Compute(1000, false, 0, forceOverflow: true).VisibleExtensions);
        Assert.Equal(3, CommandBarLayout.Compute(1000, false, 3, forceOverflow: true).VisibleExtensions);
        var narrow = CommandBarLayout.Compute(600, false, 6, forceOverflow: true).VisibleExtensions;
        Assert.InRange(narrow, 1, 5);
        Assert.Equal(CommandBarLayout.Compute(600, false, 7).VisibleExtensions, narrow);
    }
}
