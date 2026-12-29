using System.IO;
using System.Text.RegularExpressions;

namespace FileTabs.Tests;

/// <summary>
/// 静态源码守卫：把"必须始终成立、却没人会在运行时发现"的约定固化成测试。
/// 1) App.xaml 声明的 FileTabs 画刷键与 ThemeManager.SetBrush 调用双向一致；
/// 2) 全部 XAML 里的 {DynamicResource FileTabs.*} 都能在 App.xaml 找到声明
///    （WPF 的 DynamicResource 缺键不会报错，只会静默变成透明/默认色）；
/// 3) 除白名单外，任何代码都不能直接访问 ExplorerBrowser.Items /
///    SelectedItems（每次访问都会全量物化 IShellItemArray，热路径 338ms）；
/// 4) MainWindow.xaml.cs 非空行数不超过红线，且各数据文件只由其所属领域写入。
/// 这里直接读源码文本，不需要 WPF 窗口，也不依赖构建顺序。
/// </summary>
public sealed partial class SourceGuardTests
{
    private static readonly string Root = FindRepositoryRoot();

    /// <summary>
    /// ExplorerBrowser 的全量物化只允许出现在宿主与它的 O(1) 替代实现里：
    /// BrowserTab 自己持有 ExplorerBrowser，ShellViewQuery 是绕过它的唯一通道。
    /// </summary>
    private static readonly HashSet<string> ShellEnumerationWhitelist = new(
        StringComparer.OrdinalIgnoreCase)
    {
        "BrowserTab.cs",
        "ShellViewQuery.cs",
    };

    [Fact]
    public void FileTabsBrushes_AreDeclaredAndAppliedBothWays()
    {
        var declared = Collect(ReadSource("App.xaml"),
            @"x:Key=""(FileTabs\.[A-Za-z]+Brush)""");
        var applied = Collect(ReadSource("App", "ThemeManager.cs"),
            @"SetBrush\(""(FileTabs\.[A-Za-z]+Brush)""");

        Assert.NotEmpty(declared);
        Assert.NotEmpty(applied);

        var missingInTheme = declared.Except(applied, StringComparer.Ordinal).ToList();
        var missingInXaml = applied.Except(declared, StringComparer.Ordinal).ToList();
        Assert.True(missingInTheme.Count == 0,
            "ThemeManager 未覆盖 App.xaml 声明的画刷键：" + string.Join(", ", missingInTheme));
        Assert.True(missingInXaml.Count == 0,
            "App.xaml 缺少 ThemeManager 要写入的画刷键：" + string.Join(", ", missingInXaml));
    }

    [Fact]
    public void EveryXamlDynamicResource_ResolvesToADeclaredResource()
    {
        var declared = Collect(ReadSource("App.xaml"), @"x:Key=""(FileTabs\.[A-Za-z]+)""");
        Assert.NotEmpty(declared);

        var dangling = new List<string>();
        foreach (var file in EnumerateSourceFiles("*.xaml"))
        {
            var relative = Path.GetRelativePath(Root, file);
            var text = File.ReadAllText(file);
            foreach (Match match in Regex.Matches(text,
                         @"DynamicResource\s+(FileTabs\.[A-Za-z]+)"))
            {
                var key = match.Groups[1].Value;
                if (!declared.Contains(key))
                {
                    dangling.Add(relative + ": " + key);
                }
            }
        }

        Assert.True(dangling.Count == 0,
            "XAML 引用了未声明的动态资源键：" + string.Join("; ", dangling));
    }

    [Fact]
    public void CommandPaletteReuse_GoesThroughTheTestedDecision()
    {
        // 命令面板的实现随领域迁到了 ShortcutRouter，MainWindow 里只剩一行胶水。
        var router = ReadSource("Controllers", "ShortcutRouter.cs");
        // 回退风险：旧条件只在 IsLoaded 为真时复用，于是"已 Show 但未 Loaded"
        // 期间的第二次快捷键会新建第二个面板。抽取后必须走纯判定。
        Assert.DoesNotContain("_commandPalette is { IsLoaded: true }", router);
        Assert.Contains("CommandPaletteLogic.DecideOpen(", router);

        var logic = ReadSource("Models", "CommandPaletteLogic.cs");
        Assert.Contains("ActivateWhenLoaded", logic);
        Assert.Contains("ActivateNow", logic);
    }

    [Fact]
    public void EveryLiteralLucideIconKind_IsDeclaredInEnum()
    {
        // XAML 里的枚举字面量只在运行时解析，构建不会校验；写错会让整个窗口
        // InitializeComponent 抛 XamlParseException（例如曾把 Kind 写成不存在的 Zap）。
        var invalid = new List<string>();
        foreach (var file in EnumerateSourceFiles("*.xaml"))
        {
            var relative = Path.GetRelativePath(Root, file);
            var text = File.ReadAllText(file);
            foreach (Match match in Regex.Matches(text,
                         @"<local:LucideIcon\b[^>]*?\bKind=""([^""]+)""",
                         RegexOptions.Singleline))
            {
                var value = match.Groups[1].Value;
                if (value.StartsWith('{')) continue;
                if (!Enum.TryParse<LucideIconKind>(value, ignoreCase: false, out _))
                {
                    invalid.Add(relative + ": " + value);
                }
            }
        }

        Assert.True(invalid.Count == 0,
            "XAML 引用了 LucideIconKind 中不存在的图标：" + string.Join("; ", invalid));
    }

    [Fact]
    public void RuntimeThemeSwitch_RebuildsShellViews()
    {
        // 进程级 preferred app mode 只在 shell 新建视图时读取，已建好的
        // DirectUI 列表不会跟着重绘。运行时有效深浅变化必须把原生
        // ExplorerBrowser 整体拆掉重建（后台标签休眠、激活时重建），
        // 不能只在旧实例里重新导航或只重贴 per-window 主题。
        var main = ReadSource("Views", "MainWindow.xaml.cs");
        var browserTab = ReadSource("Controls", "BrowserTab.cs");
        var dualPane = ReadSource("Controllers", "DualPaneController.cs");
        var themeManager = ReadSource("App", "ThemeManager.cs");

        Assert.Contains("RefreshImmersiveColorPolicyState();", themeManager);
        Assert.DoesNotContain("public void RebuildShellForTheme()", browserTab);
        Assert.DoesNotContain("tab.RebuildShellForTheme();", main);

        Assert.Contains("var themeChanged = ThemeManager.IsDarkActive() != wasDark;", main);
        Assert.Contains("DualPaneController.DetachTabHost(tab);", main);
        Assert.Contains("tab.Hibernate();", main);
        Assert.Contains("TabStripController.EnsureTabMaterialized(tab);", main);
        Assert.Contains("DualPaneController.RebuildSecondaryForTheme();", main);

        var start = dualPane.IndexOf(
            "internal void RebuildSecondaryForTheme()", StringComparison.Ordinal);
        Assert.True(start >= 0, "DualPaneController 缺少 RebuildSecondaryForTheme()");
        var end = dualPane.IndexOf("\n    }", start, StringComparison.Ordinal);
        Assert.True(end > start, "RebuildSecondaryForTheme() 方法体未闭合");
        var body = dualPane[start..end];
        Assert.Contains("tab.Hibernate();", body);
        Assert.Contains("tab.Materialize();", body);
        Assert.Contains("SyncWindowOverrides();", body);
        Assert.Contains("_window.SplitRightPane.Children.Add(host);", body);
        Assert.Contains("tab.StartInitialNavigation", body);
    }

    [Fact]
    public void ShellTheme_DoesNotRethemeDefViewChildren()
    {
        // 对 SHELLDLL_DefView 调 SetWindowTheme 会让文件列表的选中项高亮消失
        // （列表仍能选中，但行底色不再绘制）。ThemedShellClasses 必须只覆盖
        // 外层框架节点，不能把 DefView 加回去。
        var themeManager = ReadSource("App", "ThemeManager.cs");
        var start = themeManager.IndexOf("ThemedShellClasses = new", StringComparison.Ordinal);
        Assert.True(start >= 0, "ThemeManager 缺少 ThemedShellClasses");
        var end = themeManager.IndexOf("};", start, StringComparison.Ordinal);
        Assert.True(end > start, "ThemedShellClasses 未闭合");
        var block = themeManager[start..end];
        Assert.DoesNotContain(
            "\"" + ShellFocusTarget.DefViewClassName + "\"", block, StringComparison.Ordinal);
        Assert.Contains("\"DirectUIHWND\"", block, StringComparison.Ordinal);
        Assert.DoesNotContain("\"SysTreeView32\"", block, StringComparison.Ordinal);
        Assert.DoesNotContain("\"NamespaceTreeControl\"", block, StringComparison.Ordinal);
    }

    [Fact]
    public void ShellTheme_ReappliesAfterHostIsShown()
    {
        // 导航完成时标签宿主仍是 Hidden，分割条要等揭开后才绘制。
        // 只在 NavigationComplete 下发主题，深色模式会留下粗白分割线。
        var browserTab = ReadSource("Controls", "BrowserTab.cs");
        Assert.Contains("Host.IsVisibleChanged += OnHostVisibleChanged;", browserTab);
        Assert.Contains("ApplyShellThemeAfterHostShown();", browserTab);
        Assert.Contains("ScheduleExternalShellTheme();", browserTab);
        Assert.Contains("ShellThemeHelper.Argument", ReadSource("App", "Program.cs"));
        Assert.Contains("\"--apply-shell-theme\"", ReadSource("App", "ShellThemeHelper.cs"));
    }

    [Fact]
    public void SettingsPage_ExposesExtensionsAndAppliesOnConfirm()
    {
        // 扩展默认关闭的语义由 ExtensionSettingsLogic 保证；这里守住设置页里
        // 的扩展列表与确认后的生命周期同步，防止只存设置不刷新工具栏。
        var settingsXaml = ReadSource("Views", "SettingsWindow.xaml");
        var settingsCode = ReadSource("Views", "SettingsWindow.xaml.cs");
        var main = ReadSource("Views", "MainWindow.xaml.cs");
        var coordinator = ReadSource("Controllers", "ExtensionToolbarCoordinator.cs");

        Assert.Contains("x:Name=\"PanelExtensions\"", settingsXaml);
        Assert.Contains("x:Name=\"ExtensionList\"", settingsXaml);
        Assert.Contains("ExtensionSettingsLogic.SetEnabled(", settingsCode);
        Assert.Contains("ExtensionToolbarCoordinator.ApplyExtensionsFromSettings(", main);
        Assert.Contains("internal void ApplyExtensionsFromSettings(", coordinator);
    }

    /// <summary>MainWindow.xaml.cs 非空源码行的红线（PRD 第十章：&lt;= 1,500 行）。</summary>
    private const int MainWindowLineBudget = 1_500;

    [Fact]
    public void MainWindow_StaysWithinTheLineBudget()
    {
        var nonEmpty = File.ReadAllLines(Path.Combine(Root, "Views", "MainWindow.xaml.cs"))
            .Count(line => !string.IsNullOrWhiteSpace(line));

        Assert.True(nonEmpty <= MainWindowLineBudget,
            $"MainWindow.xaml.cs 有 {nonEmpty} 个非空行，超过 {MainWindowLineBudget} 行上限。" +
            "窗口只保留 XAML 事件胶水、WndProc 与装配；新逻辑请归入对应领域：" +
            "标签/拖放 → TabStripController、TabDropCoordinator；双栏 → DualPaneController；" +
            "地址栏 → AddressOmniboxController；导航历史 → NavigationHistory；" +
            "书签 → BookmarkController；快捷键与命令面板 → ShortcutRouter；" +
            "会话/工作区 → SessionCoordinator；搜索 → OmniboxSearchCoordinator；" +
            "文件命令 → FileCommandCoordinator；扩展开关 → ExtensionToolbarCoordinator。");
    }

    [Fact]
    public void DeferredPanels_AreNotParsedInMainWindowXaml()
    {
        var xaml = ReadSource("Views", "MainWindow.xaml");
        Assert.DoesNotContain("x:Name=\"SearchResults\"", xaml);
        Assert.DoesNotContain("x:Name=\"HistoryItems\"", xaml);
        Assert.DoesNotContain("x:Name=\"SplitLeftPane\"", xaml);
        Assert.Contains("x:Name=\"SearchResultsPanel\"", xaml);
        Assert.Contains("x:Name=\"HistoryPanel\"", xaml);
        Assert.Contains("x:Name=\"SplitPaneHost\"", xaml);
        Assert.Contains("EnsureSearchPanel", ReadSource("Views", "MainWindow.DeferredPanels.cs"));
        Assert.Contains("EnsureHistoryPanel", ReadSource("Controllers", "NavigationHistory.cs"));
        Assert.Contains("EnsureSplitPane", ReadSource("Controllers", "DualPaneController.cs"));
    }

    [Fact]
    public void UserFacingFailureTitles_AreChinese()
    {
        var forbidden = new[]
        {
            "Navigate failed",
            "Copy failed",
            "Open search result failed",
        };
        var hits = new List<string>();
        foreach (var file in EnumerateSourceFiles("*.cs"))
        {
            var text = File.ReadAllText(file);
            foreach (var title in forbidden)
            {
                if (text.Contains("\"" + title + "\"", StringComparison.Ordinal))
                {
                    hits.Add(Path.GetRelativePath(Root, file) + ": " + title);
                }
            }
        }

        Assert.True(hits.Count == 0, "失败对话框标题仍是英文：" + string.Join("; ", hits));
        Assert.Equal("无法打开位置", UserFacingErrors.NavigateFailedTitle);
        Assert.Equal("复制路径失败", UserFacingErrors.CopyPathFailedTitle);
        Assert.Equal("无法打开搜索结果", UserFacingErrors.OpenSearchResultFailedTitle);
    }

    [Fact]
    public void DomainPersistenceWrites_StayInsideTheirOwner()
    {
        // PRD 3.1d：只有对应领域能触发它负责的持久化写入。写入点一旦扩散到
        // 窗口或别的领域，"谁覆盖了谁"的问题就会回来（多窗口时尤其如此）。
        AssertOnlyCaller("AppStorage.SaveBookmarksAsync(",
            Path.Combine("Controllers", "BookmarkController.cs"));
        AssertOnlyCaller("AppStorage.SaveSession(",
            Path.Combine("Controllers", "SessionCoordinator.cs"));
        AssertOnlyCaller("AppStorage.SaveSessionAsync(",
            Path.Combine("Controllers", "SessionCoordinator.cs"));
        AssertOnlyCaller("AppStorage.SaveRecentLocationsAsync(",
            Path.Combine("Controllers", "NavigationHistory.cs"));
    }

    /// <summary>某个写入调用只能出现在指定文件里；AppStorage 自己的定义不算调用。</summary>
    private static void AssertOnlyCaller(string call, params string[] allowedCallers)
    {
        var callers = new List<string>();
        foreach (var file in EnumerateSourceFiles("*.cs"))
        {
            if (Path.GetFileName(file) == "AppStorage.cs") continue;
            var hit = File.ReadAllLines(file).Any(line =>
                !line.TrimStart().StartsWith("//", StringComparison.Ordinal)
                && line.Contains(call, StringComparison.Ordinal));
            if (hit) callers.Add(Path.GetRelativePath(Root, file));
        }

        var unexpected = callers
            .Where(caller => !allowedCallers.Contains(caller, StringComparer.OrdinalIgnoreCase))
            .ToList();
        Assert.True(unexpected.Count == 0,
            $"{call} 只允许 {string.Join(", ", allowedCallers)} 调用，但出现在：" +
            string.Join(", ", unexpected));
        Assert.NotEmpty(callers);
    }

    [Fact]
    public void ShellEnumeration_OnlyHappensInWhitelistedFiles()
    {
        // 每个匹配都必须由白名单解释：browser.Items / browser.SelectedItems
        // 以及任何 .SelectedItems 属性读取；ExplorerCaptureService 里的
        // Document.SelectedItems() 是另一个 COM 接口的方法调用，不算。
        var violations = new List<string>();
        foreach (var file in EnumerateSourceFiles("*.cs"))
        {
            var name = Path.GetFileName(file);
            var lines = File.ReadAllLines(file);
            for (var index = 0; index < lines.Length; index++)
            {
                var line = lines[index];
                var trimmed = line.TrimStart();
                if (trimmed.StartsWith("//", StringComparison.Ordinal)) continue;
                if (!HotPathEnumeration().IsMatch(line)) continue;
                if (ShellEnumerationWhitelist.Contains(name)) continue;
                violations.Add(Path.GetRelativePath(Root, file) + ":" + (index + 1));
            }
        }

        Assert.True(violations.Count == 0,
            "热路径直接访问了 ExplorerBrowser.Items / SelectedItems：" +
            string.Join(", ", violations));

        // 白名单之所以成立，是因为 ShellViewQuery 提供了 O(1) 的计数字段
        // 替代全量物化；这段实现被删掉时上面的白名单就失效了，必须报错。
        var shellQuery = ReadSource("Services", "ShellViewQuery.cs");
        Assert.Contains("ItemCount", shellQuery);
        Assert.Contains("IFolderView", shellQuery);
        // 宿主仍然持有 ExplorerBrowser 本身（白名单的第一项）。
        Assert.Contains("ExplorerBrowser", ReadSource("Controls", "BrowserTab.cs"));
    }

    [GeneratedRegex(@"\bbrowser\.(Items|SelectedItems)\b|\.SelectedItems\b(?!\s*\()")]
    private static partial Regex HotPathEnumeration();

    private static HashSet<string> Collect(string text, string pattern)
    {
        var keys = new HashSet<string>(StringComparer.Ordinal);
        foreach (Match match in Regex.Matches(text, pattern))
        {
            keys.Add(match.Groups[1].Value);
        }
        return keys;
    }

    private static string ReadSource(params string[] relativePath)
        => File.ReadAllText(Path.Combine([Root, .. relativePath]));

    private static IEnumerable<string> EnumerateSourceFiles(string pattern)
        => Directory.EnumerateFiles(Root, pattern, SearchOption.AllDirectories)
            .Where(file => !IsBuildOutput(file) && !IsTestSource(file))
            .OrderBy(file => file, StringComparer.OrdinalIgnoreCase);

    private static bool IsBuildOutput(string path)
    {
        var relative = Path.GetRelativePath(Root, path);
        var segments = relative.Split(
            Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        // bin/obj 是构建产物（且被 .gitignore 忽略），旧副本不能参与守卫。
        return segments.Any(segment => string.Equals(segment, "bin", StringComparison.OrdinalIgnoreCase)
            || string.Equals(segment, "obj", StringComparison.OrdinalIgnoreCase));
    }

    private static bool IsTestSource(string path)
    {
        // 守卫检查产品源码；测试工程自己会引用 ExplorerBrowser 的成员名
        // （正则与断言文案），不应把自己算成违规。
        var relative = Path.GetRelativePath(Root, path);
        return relative.StartsWith("tests", StringComparison.OrdinalIgnoreCase);
    }

    private static string FindRepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null)
        {
            if (File.Exists(Path.Combine(directory.FullName, "FileTabs.csproj"))
                && Directory.Exists(Path.Combine(directory.FullName, "tests")))
            {
                return directory.FullName;
            }
            directory = directory.Parent;
        }
        throw new InvalidOperationException(
            "找不到仓库根目录（FileTabs.csproj + tests）：" + AppContext.BaseDirectory);
    }
}
