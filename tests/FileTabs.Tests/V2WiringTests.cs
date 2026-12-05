using System.IO;

namespace FileTabs.Tests;

/// <summary>
/// v2.0 功能接线守卫：纯逻辑类如果只被单测引用、没有被产品代码调用，
/// 用户其实什么都得不到。这里把「必须真的接上」的调用点固化成测试。
/// </summary>
public sealed partial class SourceGuardTests
{
    [Fact]
    public void OmniboxRouting_IsWiredIntoTheAddressBar()
    {
        var omnibox = ReadSource("Controllers", "AddressOmniboxController.cs");
        // PRD 3.2：回车必须经过意图分类，> 走命令面板，关键词走搜索。
        Assert.Contains("OmniboxInputClassifier.Classify(", omnibox);
        Assert.Contains("OmniboxIntent.Command", omnibox);
        Assert.Contains("OmniboxIntent.Search", omnibox);
        Assert.Contains("OpenCommandPalette(", omnibox);
        Assert.Contains("SearchFromOmnibox(", omnibox);

        var search = ReadSource("Controllers", "OmniboxSearchCoordinator.cs");
        Assert.Contains("LocalDirectorySearchService.Search(", search);
        Assert.Contains("StartLocalSearch(", search);
    }

    [Fact]
    public void DirectoryFilter_IsReachableFromShortcutsAndToolbar()
    {
        var router = ReadSource("Controllers", "ShortcutRouter.cs");
        Assert.Contains("DirectoryFilterController.Open", router);

        var xaml = ReadSource("Views", "MainWindow.xaml");
        Assert.Contains("DirectoryFilterBar", xaml);
        Assert.Contains("DirectoryFilterBox", xaml);
    }

    [Fact]
    public void UpdateService_IsWiredIntoStartupAndSettings()
    {
        // 更新检查必须有两个入口：启动静默检查（24h 节流）与设置页手动检查。
        var window = ReadSource("Views", "MainWindow.xaml.cs");
        Assert.Contains("CheckForUpdatesOnStartupAsync", window);
        Assert.Contains("UpdateService.CheckAsync(", window);

        var settings = ReadSource("Views", "SettingsWindow.xaml.cs");
        Assert.Contains("UpdateService.CheckAsync(", settings);
        Assert.Contains("UpdateService.DownloadAsync(", settings);
        // SHA-256 校验是安装前的硬门槛：下载结果必须带 Success 判定。
        Assert.Contains("download.Success", settings);
    }

    [Fact]
    public void ReleasePipeline_PublishesChecksumsAndUpdateManifest()
    {
        var root = FindRepositoryRoot();
        var workflow = Path.Combine(root, ".github", "workflows", "release.yml");
        Assert.True(File.Exists(workflow), "缺少 .github/workflows/release.yml");
        var yaml = File.ReadAllText(workflow);
        Assert.Contains("sha256", yaml, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("latest.json", yaml);
        // 发布产物必须同时包含安装包与便携版。
        Assert.Contains("installer.iss", yaml, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void InstallerScript_OffersChineseAndEnglish()
    {
        var iss = File.ReadAllText(Path.Combine(FindRepositoryRoot(), "installer.iss"));
        Assert.Contains("ChineseSimplified", iss);
        Assert.Contains("english", iss, StringComparison.OrdinalIgnoreCase);
    }
}
