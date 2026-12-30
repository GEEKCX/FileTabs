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
    public void FavoritesMenu_IsWiredIntoBlankAreaDoubleClick()
    {
        // 链路：shell 子类化收 WM_LBUTTONDBLCLK → BrowserTab 空白判定并上报事件
        // → 主/副窗格都订阅 → FavoritesMenuController 弹 Popup → XAML 卡片存在。
        var browserTab = ReadSource("Controls", "BrowserTab.cs");
        Assert.Contains("WmLeftButtonDblClk", browserTab);
        Assert.Contains("BlankAreaDoubleClicked", browserTab);
        Assert.Contains("ShellPointHitTest.TryIsBlankArea(", browserTab);

        Assert.Contains("BlankAreaDoubleClicked", ReadSource("Controllers", "TabStripController.cs"));
        Assert.Contains("BlankAreaDoubleClicked", ReadSource("Controllers", "DualPaneController.cs"));

        var controller = ReadSource("Controllers", "FavoritesMenuController.cs");
        Assert.Contains("FavoriteMenuLogic.IsBlankHit", ReadSource("Services", "ShellPointHitTest.cs"));
        Assert.Contains("FavoritesMenuPopup", controller);
        var content = ReadSource("Controllers", "FavoritesMenuController.Content.cs");
        Assert.Contains("FavoriteMenuLogic.BuildContent(", content);
        Assert.Contains("OpenTerminalAt(", content);
        Assert.Contains("OpenSettings(", content);
        Assert.Contains("OpenCommandPalette(", content);

        var xaml = ReadSource("Views", "MainWindow.xaml");
        Assert.Contains("x:Name=\"FavoritesMenuPopup\"", xaml);
        Assert.Contains("x:Name=\"FavoritesMenuCard\"", xaml);
        Assert.Contains("FavoritesMenuController", ReadSource("Views", "MainWindow.xaml.cs"));

        // 焦点在原生列表里时，面板的按键只能从消息过滤器进来。
        var router = ReadSource("Controllers", "ShortcutRouter.cs");
        Assert.Contains("FavoritesMenuController.HandleKey(", router);
        Assert.Contains("FavoritesMenuController.ShowFromKeyboard(", router);

        // 设置页选项与持久化字段必须接上，否则用户改不了这个行为。
        Assert.Contains("FavoritesMenuCombo", ReadSource("Views", "SettingsWindow.xaml"));
        var settings = ReadSource("Views", "SettingsWindow.xaml.cs");
        Assert.Contains("EnableFavoritesMenu", settings);
        Assert.Contains("BlankDoubleClickGoesUp", settings);
        Assert.Contains("AppSettings.Current.EnableFavoritesMenu", controller);
    }

    [Fact]
    public void ExternalOpen_ActivatesMainWindowWithForegroundHandoff()
    {
        // 外部软件打开文件夹时前台锁在发起方手里，必须走 ForegroundActivation
        // 的逐级解锁，并读回 GetForegroundWindow 确认，而不是只调 Activate()。
        var main = ReadSource("Views", "MainWindow.xaml.cs");
        Assert.Contains("ForegroundActivation.BringToForeground(hwnd)", main);

        // 第二实例与被拉起的 --api CLI 都把前台权限转交给运行中的实例。
        var app = ReadSource("App", "App.xaml.cs");
        Assert.Contains("ForegroundActivation.AllowRunningInstanceToTakeForeground();", app);
        var api = ReadSource("Services", "IntegrationApi.cs");
        Assert.Contains("ForegroundActivation.AllowRunningInstanceToTakeForeground();", api);

        // 静默启动用过的 ShowActivated=false 必须还原，否则后续 Show 永不激活。
        var silentShow = app.IndexOf("main.ShowActivated = false;", StringComparison.Ordinal);
        var restore = app.IndexOf("main.ShowActivated = true;", StringComparison.Ordinal);
        Assert.True(silentShow >= 0 && restore > silentShow,
            "静默启动 Show/Hide 之后没有还原 ShowActivated");
    }

    [Fact]
    public void InstallerScript_OffersChineseAndEnglish()
    {
        var iss = File.ReadAllText(Path.Combine(FindRepositoryRoot(), "installer.iss"));
        Assert.Contains("ChineseSimplified", iss);
        Assert.Contains("english", iss, StringComparison.OrdinalIgnoreCase);
    }
}
