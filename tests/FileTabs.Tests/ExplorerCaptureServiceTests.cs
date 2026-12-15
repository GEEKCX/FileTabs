using FileTabs;

namespace FileTabs.Tests;

public sealed class ExplorerCaptureServiceTests
{
    private const string ControlPanelRoot = "::{26EE0668-A00A-44D7-9371-BEB064C98683}";

    [Fact]
    public void PowerOptionsCompositePathIsControlPanel()
    {
        // The exact path captured from a real Win11 Power Options window
        // (control panel root, category index, item CLSID).
        Assert.True(ExplorerCaptureService.IsControlPanelPath(
            $"{ControlPanelRoot}\\2\\::{{025A5937-A6BE-4686-A844-36FE4BEC8B6D}}"));
    }

    [Fact]
    public void ControlPanelRootItselfIsControlPanel()
    {
        Assert.True(ExplorerCaptureService.IsControlPanelPath(ControlPanelRoot));
    }

    [Fact]
    public void CaseInsensitiveGuidIsControlPanel()
    {
        Assert.True(ExplorerCaptureService.IsControlPanelPath(
            ControlPanelRoot.ToLowerInvariant() + @"\3\::{025A5937-A6BE-4686-A844-36FE4BEC8B6D}"));
    }

    [Fact]
    public void FilesystemFolderIsNotControlPanel()
    {
        Assert.False(ExplorerCaptureService.IsControlPanelPath(@"D:\Projects"));
    }

    [Fact]
    public void ThisPcIsNotControlPanel()
    {
        Assert.False(ExplorerCaptureService.IsControlPanelPath(
            "::{20D04FE0-3AEA-1069-A2D8-08002B30309D}"));
    }

    [Fact]
    public void NullAndEmptyAreNotControlPanel()
    {
        Assert.False(ExplorerCaptureService.IsControlPanelPath(null!));
        Assert.False(ExplorerCaptureService.IsControlPanelPath(string.Empty));
    }

    private static ExplorerCaptureTarget RequireTarget(ExplorerCaptureDecision decision)
    {
        Assert.True(decision.Target.HasValue, "决策应给出目标");
        return decision.Target.Value;
    }

    [Fact]
    public void SingleSelectedFileRevealsItInItsFolderImmediately()
    {
        var decision = ExplorerCaptureService.DecideCaptureTarget(
            @"C:\Work", @"C:\Work\report.txt", selectedIsFolder: false);

        Assert.Equal(ExplorerCaptureAction.Settle, decision.Action);
        Assert.Equal(0, decision.GraceMs);
        var target = RequireTarget(decision);
        Assert.Equal(@"C:\Work", target.FolderPath);
        Assert.Equal(@"C:\Work\report.txt", target.RevealPath);
    }

    [Fact]
    public void SelectedFileWinsOverTheViewedLocation()
    {
        // Explorer 打开的是目标所在目录，但 LocationURL 可能还没切过去；
        // 选中项自己的父目录才是权威来源。
        var decision = ExplorerCaptureService.DecideCaptureTarget(
            @"D:\Elsewhere", @"C:\Work\report.txt", selectedIsFolder: false);

        var target = RequireTarget(decision);
        Assert.Equal(@"C:\Work", target.FolderPath);
        Assert.Equal(@"C:\Work\report.txt", target.RevealPath);
    }

    [Fact]
    public void SelectedFileAtDriveRootUsesTheRootAsFolder()
    {
        var decision = ExplorerCaptureService.DecideCaptureTarget(
            null, @"C:\boot.ini", selectedIsFolder: false);

        var target = RequireTarget(decision);
        Assert.Equal(@"C:\", target.FolderPath);
        Assert.Equal(@"C:\boot.ini", target.RevealPath);
    }

    [Fact]
    public void SingleSelectedFolderOpensItWithoutReveal()
    {
        var decision = ExplorerCaptureService.DecideCaptureTarget(
            @"C:\Work", @"C:\Work\sub", selectedIsFolder: true);

        Assert.Equal(ExplorerCaptureAction.Settle, decision.Action);
        Assert.Equal(0, decision.GraceMs);
        var target = RequireTarget(decision);
        Assert.Equal(@"C:\Work\sub", target.FolderPath);
        Assert.Null(target.RevealPath);
    }

    [Fact]
    public void NoSelectionOnFilesystemFolderWaitsTheShortGrace()
    {
        var decision = ExplorerCaptureService.DecideCaptureTarget(
            @"C:\Work", null, selectedIsFolder: false);

        Assert.Equal(ExplorerCaptureAction.Settle, decision.Action);
        Assert.Equal(120, decision.GraceMs);
        var target = RequireTarget(decision);
        Assert.Equal(@"C:\Work", target.FolderPath);
        Assert.Null(target.RevealPath);
    }

    [Fact]
    public void TrailingSeparatorAndDriveRootAreKeptAsLocations()
    {
        var withSlash = ExplorerCaptureService.DecideCaptureTarget(
            @"C:\Work\", null, selectedIsFolder: false);
        Assert.Equal(@"C:\Work\", RequireTarget(withSlash).FolderPath);
        Assert.Equal(120, withSlash.GraceMs);

        var root = ExplorerCaptureService.DecideCaptureTarget(
            @"C:\", null, selectedIsFolder: false);
        Assert.Equal(@"C:\", RequireTarget(root).FolderPath);
        Assert.Equal(120, root.GraceMs);
    }

    [Fact]
    public void ControlPanelIsGivenBackEvenWhenASelectionExists()
    {
        var decision = ExplorerCaptureService.DecideCaptureTarget(
            $"{ControlPanelRoot}\\2\\::{{025A5937-A6BE-4686-A844-36FE4BEC8B6D}}",
            $"{ControlPanelRoot}\\2\\::{{025A5937-A6BE-4686-A844-36FE4BEC8B6D}}",
            selectedIsFolder: false);

        Assert.Equal(ExplorerCaptureAction.GiveBack, decision.Action);
        Assert.Null(decision.Target);
    }

    [Fact]
    public void VirtualFolderOpensImmediatelyWithoutWaitingForSelection()
    {
        const string thisPc = "::{20D04FE0-3AEA-1069-A2D8-08002B30309D}";
        var decision = ExplorerCaptureService.DecideCaptureTarget(
            thisPc, null, selectedIsFolder: false);

        Assert.Equal(ExplorerCaptureAction.Settle, decision.Action);
        Assert.Equal(0, decision.GraceMs);
        var target = RequireTarget(decision);
        Assert.Equal(thisPc, target.FolderPath);
        Assert.Null(target.RevealPath);
    }

    [Fact]
    public void EmptyReadingKeepsPolling()
    {
        var none = ExplorerCaptureService.DecideCaptureTarget(
            null, null, selectedIsFolder: false);
        Assert.Equal(ExplorerCaptureAction.Wait, none.Action);
        Assert.Null(none.Target);

        var blank = ExplorerCaptureService.DecideCaptureTarget(
            "  ", "  ", selectedIsFolder: false);
        Assert.Equal(ExplorerCaptureAction.Wait, blank.Action);
        Assert.Null(blank.Target);
    }

    [Fact]
    public void RelativeSelectedFileFallsBackToTheLocation()
    {
        // COM 正常给绝对路径；这是防御性兜底，不能因此丢掉目标。
        var decision = ExplorerCaptureService.DecideCaptureTarget(
            @"C:\Work", "report.txt", selectedIsFolder: false);

        var target = RequireTarget(decision);
        Assert.Equal(@"C:\Work", target.FolderPath);
        Assert.Equal("report.txt", target.RevealPath);
    }
}
