using FileTabs;
using Microsoft.WindowsAPICodePack.Shell;

namespace FileTabs.Tests;

public sealed class OmniboxInputClassifierTests
{
    private const string Current = @"C:\Work\Reports";

    // 普通文本一律当作"当前目录下不存在"，除非测试自己给出存在的条目。
    private static OmniboxDecision Classify(string? text, string? current = Current)
        => OmniboxInputClassifier.Classify(text, current, _ => false);

    [Fact]
    public void EmptyInputHasNoIntent()
    {
        Assert.Equal(OmniboxIntent.None, Classify(null).Intent);
        Assert.Equal(OmniboxIntent.None, Classify(string.Empty).Intent);
        Assert.Equal(OmniboxIntent.None, Classify("   \t ").Intent);
        Assert.Equal(OmniboxDecision.Empty, Classify(null));
    }

    [Theory]
    [InlineData(">")]
    [InlineData(">刷新")]
    [InlineData(">   刷新 当前")]
    public void LeadingGreaterThanIsACommandFilter(string text)
    {
        var decision = Classify(text);
        Assert.Equal(OmniboxIntent.Command, decision.Intent);
        Assert.Equal(text[1..].Trim(), decision.Argument);
    }

    [Theory]
    [InlineData(@"C:\Users")]
    [InlineData(@"C:\")]
    [InlineData(@"D:/x/y")]
    [InlineData(@"d:\data\")]
    public void DriveQualifiedPathsNavigateEvenWhenTheyDoNotExist(string text)
    {
        var decision = Classify(text);
        Assert.Equal(OmniboxIntent.Navigate, decision.Intent);
        Assert.Equal(text, decision.Argument);
    }

    [Fact]
    public void BareDriveLetterMeansDriveRoot()
    {
        Assert.Equal(@"C:\", Classify("C:").Argument);
        Assert.Equal(@"z:\", Classify(" z: ").Argument);
    }

    [Theory]
    [InlineData(@"\\server\share\dir")]
    [InlineData(@"\\server\share")]
    [InlineData(@"//server/share")]
    public void UncPathsNavigate(string text)
    {
        Assert.Equal(OmniboxIntent.Navigate, Classify(text).Intent);
        Assert.Equal(text, Classify(text).Argument);
    }

    [Theory]
    [InlineData("::{20D04FE0-3AEA-1069-A2D8-08002B30309D}")]
    [InlineData("shell:Downloads")]
    [InlineData("shell:::{20D04FE0-3AEA-1069-A2D8-08002B30309D}")]
    [InlineData("SHELL:Downloads")]
    public void ShellNamespacePathsNavigate(string text)
    {
        Assert.Equal(OmniboxIntent.Navigate, Classify(text).Intent);
        Assert.Equal(text, Classify(text).Argument);
    }

    [Fact]
    public void LeadingSeparatorResolvesAgainstTheDriveOfTheCurrentFolder()
    {
        var decision = Classify(@"\Windows", @"D:\Data\A");
        Assert.Equal(OmniboxIntent.Navigate, decision.Intent);
        Assert.Equal(@"D:\Windows", decision.Argument);
    }

    [Fact]
    public void BareSeparatorResolvesToCurrentDriveRoot()
    {
        // 回归：只输入 "\" 或 "/" 时剥掉分隔符后为空串，曾经在 KeepDirectoryShape 抛越界。
        var backslash = Classify(@"\", @"D:\Data\A");
        Assert.Equal(OmniboxIntent.Navigate, backslash.Intent);
        Assert.Equal(@"D:\", backslash.Argument);

        var slash = Classify("/", @"D:\Data\A");
        Assert.Equal(OmniboxIntent.Navigate, slash.Intent);
        Assert.Equal(@"D:\", slash.Argument);
    }

    [Fact]
    public void DotPrefixesResolveAgainstTheCurrentFolder()
    {
        Assert.Equal(Current + @"\sub", Classify(@".\sub").Argument);
        Assert.Equal(Current + @"\sub", Classify("./sub").Argument);
        Assert.Equal(Current + @"\sub\", Classify(@".\sub\").Argument);
        Assert.Equal(@"C:\Work\sibling", Classify(@"..\sibling").Argument);
        Assert.Equal(@"C:\Work\sibling", Classify("../sibling").Argument);
        // .. 向上越过盘符根停在根上，与资源管理器一致。
        Assert.Equal(@"C:\", Classify(@"..\..", @"C:\Work").Argument);
    }

    [Fact]
    public void VirtualCurrentFolderDoesNotBreakResolution()
    {
        // "此电脑"这类 Shell 位置不是文件系统路径，补全失败时原样交给导航。
        var decision = Classify(@".\sub", BrowserTab.ThisPc);
        Assert.Equal(OmniboxIntent.Navigate, decision.Intent);
        Assert.Equal(@".\sub", decision.Argument);
    }

    [Fact]
    public void ExistingRelativeEntryNavigatesToItsFullPath()
    {
        var decision = OmniboxInputClassifier.Classify("sub-alpha", Current, _ => true);
        Assert.Equal(OmniboxIntent.Navigate, decision.Intent);
        Assert.Equal(Current + @"\sub-alpha", decision.Argument);

        // 文件名同样算路径：资源管理器里输入完整文件名回车就是打开它。
        var file = OmniboxInputClassifier.Classify("notes_01.txt", Current, _ => true);
        Assert.Equal(OmniboxIntent.Navigate, file.Intent);
        Assert.Equal(Current + @"\notes_01.txt", file.Argument);
    }

    [Fact]
    public void ExistenceProbeSeesTheCombinedPath()
    {
        string? probed = null;
        OmniboxInputClassifier.Classify("a/b", Current, path =>
        {
            probed = path;
            return false;
        });
        Assert.Equal(Current + @"\a\b", probed);
    }

    [Theory]
    [InlineData("report 2026")]
    [InlineData("invoice")]
    [InlineData("a/b")]
    [InlineData("*.pdf")]
    [InlineData("此电脑")]
    [InlineData("a|b")]
    public void PlainTextThatIsNotAnExistingEntryIsSearch(string text)
    {
        var decision = Classify(text);
        Assert.Equal(OmniboxIntent.Search, decision.Intent);
        Assert.Equal(text, decision.Argument);
    }

    [Fact]
    public void PlainTextWithoutProbeIsAlwaysSearch()
    {
        var decision = OmniboxInputClassifier.Classify("sub-alpha", Current);
        Assert.Equal(OmniboxIntent.Search, decision.Intent);
        Assert.Equal("sub-alpha", decision.Argument);
    }

    [Fact]
    public void SearchKeywordKeepsInnerSpacesAndIsTrimmed()
    {
        Assert.Equal("report 2026", Classify("   report 2026   ").Argument);
    }

    [Fact]
    public void SurroundingQuotesAreRemovedFromPaths()
    {
        Assert.Equal(@"C:\My Folder", Classify("\"C:\\My Folder\"").Argument);
        // 只有一边引号不是包裹，按普通文本处理。
        Assert.Equal(OmniboxIntent.Search, Classify("\"report").Intent);
    }

    [Fact]
    public void EnvironmentVariablesExpandIntoPaths()
    {
        var decision = Classify(@"%TEMP%\filetabs-probe");
        Assert.Equal(OmniboxIntent.Navigate, decision.Intent);
        Assert.Equal(
            Environment.ExpandEnvironmentVariables(@"%TEMP%\filetabs-probe"),
            decision.Argument);
    }
}
