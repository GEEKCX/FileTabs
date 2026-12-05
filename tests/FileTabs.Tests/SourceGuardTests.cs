using System.IO;
using System.Text.RegularExpressions;

namespace FileTabs.Tests;

/// <summary>
/// 静态源码守卫：把"必须始终成立、却没人会在运行时发现"的约定固化成测试。
/// 1) App.xaml 声明的 FileTabs 画刷键与 ThemeManager.SetBrush 调用双向一致；
/// 2) 全部 XAML 里的 {DynamicResource FileTabs.*} 都能在 App.xaml 找到声明
///    （WPF 的 DynamicResource 缺键不会报错，只会静默变成透明/默认色）；
/// 3) 除白名单外，任何代码都不能直接访问 ExplorerBrowser.Items /
///    SelectedItems（每次访问都会全量物化 IShellItemArray，热路径 338ms）。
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
        var main = ReadSource("Views", "MainWindow.xaml.cs");
        // 回退风险：旧条件只在 IsLoaded 为真时复用，于是"已 Show 但未 Loaded"
        // 期间的第二次快捷键会新建第二个面板。抽取后必须走纯判定。
        Assert.DoesNotContain("_commandPalette is { IsLoaded: true }", main);
        Assert.Contains("CommandPaletteLogic.DecideOpen(", main);

        var logic = ReadSource("Models", "CommandPaletteLogic.cs");
        Assert.Contains("ActivateWhenLoaded", logic);
        Assert.Contains("ActivateNow", logic);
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
