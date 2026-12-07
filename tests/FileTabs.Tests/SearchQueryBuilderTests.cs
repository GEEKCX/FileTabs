using FileTabs;

namespace FileTabs.Tests;

public sealed class SearchQueryBuilderTests
{
    [Fact]
    public void TextOnlyLeavesQueryUnchanged()
    {
        Assert.Equal("report", SearchQueryBuilder.Build("  report  ", "all", null));
    }

    [Fact]
    public void TypeFilterAppendsExtensionClause()
    {
        Assert.Equal(
            "a ext:doc;docx;xls;xlsx;ppt;pptx;pdf;txt;md;rtf;csv",
            SearchQueryBuilder.Build("a", "document", null));
    }

    [Fact]
    public void ExecutableFilterUsesEverythingExecutableExtensions()
    {
        Assert.Equal(
            "setup ext:bat;cmd;exe;msi;msp;scr",
            SearchQueryBuilder.Build("setup", "executable", null));
    }

    [Fact]
    public void FolderFilterUsesFolderClause()
    {
        Assert.Equal("a folder:", SearchQueryBuilder.Build("a", "folder", null));
    }

    [Fact]
    public void ScopeAddsQuotedPath()
    {
        Assert.Equal(
            "a path:\"C:\\Users\\Administrator\\Desktop\"",
            SearchQueryBuilder.Build("a", "all", "C:\\Users\\Administrator\\Desktop"));
    }

    [Fact]
    public void DriveRootKeepsTrailingBackslash()
    {
        Assert.Equal("a path:\"C:\\\"", SearchQueryBuilder.Build("a", "all", "C:\\"));
    }

    [Fact]
    public void TypeAndScopeKeepTextTypeScopeOrder()
    {
        Assert.Equal(
            "a ext:jpg;jpeg;png;gif;bmp;webp;ico;tif;tiff;svg path:\"D:\\Images\"",
            SearchQueryBuilder.Build("a", "image", "D:\\Images"));
    }

    [Fact]
    public void UnknownTypeTagIsIgnored()
    {
        Assert.Equal("a", SearchQueryBuilder.Build("a", "unknown", null));
    }

    [Theory]
    [InlineData("a.pdf", false, "document", true)]
    [InlineData("a.PDF", false, "document", true)]
    [InlineData("a.docx", false, "document", true)]
    [InlineData("a.jpg", false, "document", false)]
    [InlineData("a.jpeg", false, "image", true)]
    [InlineData("a.PNG", false, "IMAGE", true)]
    [InlineData("a.pdf", false, "image", false)]
    [InlineData("a.mp4", false, "video", true)]
    [InlineData("a.flac", false, "audio", true)]
    [InlineData("a.7z", false, "archive", true)]
    [InlineData("a.tar.gz", false, "archive", true)]
    [InlineData("FileTabs.exe", false, "executable", true)]
    [InlineData("setup.MSI", false, "executable", true)]
    [InlineData("run.bat", false, "executable", true)]
    [InlineData("build.cmd", false, "executable", true)]
    [InlineData("patch.msp", false, "executable", true)]
    [InlineData("saver.scr", false, "executable", true)]
    [InlineData("readme.pdf", false, "executable", false)]
    [InlineData("folder.exe", true, "executable", false)]
    [InlineData("noext", false, "document", false)]
    [InlineData("folder.pdf", true, "document", false)]
    [InlineData("folder", true, "folder", true)]
    [InlineData("a.pdf", false, "folder", false)]
    [InlineData("a.pdf", false, "all", true)]
    [InlineData("a.pdf", false, "unknown-tag", true)]
    [InlineData("folder", true, null, true)]
    public void MatchesTypeAgreesWithTheEverythingClause(string fileName, bool isFolder,
        string? typeTag, bool expected)
    {
        // 本地搜索的类型判定与 Everything 查询子句共用同一张扩展名表。
        Assert.Equal(expected, SearchQueryBuilder.MatchesType(fileName, isFolder, typeTag));
    }
}
