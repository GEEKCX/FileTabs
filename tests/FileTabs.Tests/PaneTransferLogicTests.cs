using FileTabs;

namespace FileTabs.Tests;

public class PaneTransferLogicTests
{
    [Fact]
    public void SourcesOutside_DropsItemsAlreadyInDestination()
    {
        var sources = new[]
        {
            @"C:\work\a.txt",
            @"C:\work\sub\b.txt",
            @"D:\other\c.txt",
        };

        var result = PaneTransferLogic.SourcesOutside(@"C:\work", sources);

        Assert.Equal(new[] { @"C:\work\sub\b.txt", @"D:\other\c.txt" }, result);
    }

    [Fact]
    public void SourcesOutside_IgnoresTrailingSeparatorAndCase()
    {
        var sources = new[] { @"C:\work\a.txt", @"C:\work\b.txt" };

        var result = PaneTransferLogic.SourcesOutside(@"c:\WORK\", sources);

        Assert.Empty(result);
    }

    [Fact]
    public void SourcesOutside_KeepsItemsWithoutAParent()
    {
        var result = PaneTransferLogic.SourcesOutside(@"C:\work", new[] { "relative.txt" });

        Assert.Equal(new[] { "relative.txt" }, result);
    }
}
