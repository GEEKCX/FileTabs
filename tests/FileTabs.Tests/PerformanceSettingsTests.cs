using System.IO;
using FileTabs;
using Microsoft.WindowsAPICodePack.Controls;

namespace FileTabs.Tests;

/// <summary>
/// 低端电脑 / 性能设置的纯逻辑与接线测试：默认值、一键预设、恢复默认、
/// 取值夹取、休眠策略参数、本地搜索限流选项、滚轮视图阶梯、壳层重绘模式，
/// 以及各设置 key 确实被产品代码读取（防止死代码 / UI 空壳）。
/// </summary>
public sealed class PerformanceSettingsTests
{
    private static readonly string Root = FindRepositoryRoot();

    private static string ReadSource(params string[] relativePath)
        => File.ReadAllText(Path.Combine([Root, .. relativePath]));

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
        throw new InvalidOperationException("找不到仓库根目录：" + AppContext.BaseDirectory);
    }

    [Fact]
    public void DefaultsMatchNormalMode()
    {
        var settings = new AppSettings();

        Assert.Equal(PerformanceSettingsLogic.ProfileDefault, settings.PerformanceProfile);
        Assert.True(settings.ShowDetailsPane);
        Assert.True(settings.ShowNativeSidebar);
        Assert.True(settings.ShowBookmarkBar);
        Assert.True(settings.AutoFolderSize);
        Assert.Equal(8, settings.MaxLiveViews);
        Assert.Equal(120, settings.IdleThresholdSeconds);
        Assert.False(settings.DisableThumbnailViews);
        Assert.True(settings.EnableHoverPrefetch);
        Assert.True(settings.EnableAddressSuggestions);
        Assert.True(settings.EnableWheelViewSwitch);
        Assert.False(settings.DisableEffects);
        Assert.False(settings.DisableLayeredPopups);
        Assert.False(settings.DeferEverythingProbe);
        Assert.Equal(2_000, settings.LocalSearchMaxResults);
        Assert.Equal(5_000, settings.LocalSearchTimeBudgetMs);
        Assert.Equal(100, settings.LocalSearchProgressIntervalMs);
        Assert.True(settings.ShellThemeOnNavigate);
        Assert.Equal(PerformanceSettingsLogic.ShellRedrawUpdateNow, settings.ShellRedrawMode);
    }

    [Fact]
    public void LowEndPresetWritesTheFifteenDocumentedItemsOnly()
    {
        var settings = new AppSettings
        {
            // 预设不应碰这些字段（第 16–20 项 / 其他页设置 / 扩展）。
            AutoCheckUpdates = false,
            RestoreLastSession = false,
            ShowPreviewPane = true,
            ShowSecondPane = true,
            ShowNativeCommandBar = true,
            Theme = nameof(AppTheme.Dark),
            CaptureExplorer = true,
        };
        ExtensionSettingsLogic.SetEnabled(settings.Extensions, "quick-look", true);

        PerformanceSettingsLogic.ApplyLowEndPreset(settings);

        Assert.Equal(PerformanceSettingsLogic.ProfileLowEnd, settings.PerformanceProfile);
        // 第 1–15 项
        Assert.False(settings.ShowDetailsPane);
        Assert.False(settings.ShowNativeSidebar);
        Assert.False(settings.AutoFolderSize);
        Assert.Equal(3, settings.MaxLiveViews);
        Assert.Equal(30, settings.IdleThresholdSeconds);
        Assert.True(settings.DisableThumbnailViews);
        Assert.False(settings.EnableHoverPrefetch);
        Assert.False(settings.EnableAddressSuggestions);
        Assert.False(settings.EnableWheelViewSwitch);
        Assert.True(settings.DisableEffects);
        Assert.True(settings.DisableLayeredPopups);
        Assert.True(settings.DeferEverythingProbe);
        Assert.Equal(500, settings.LocalSearchMaxResults);
        Assert.Equal(2_000, settings.LocalSearchTimeBudgetMs);
        Assert.Equal(300, settings.LocalSearchProgressIntervalMs);
        Assert.False(settings.ShellThemeOnNavigate);
        Assert.Equal(PerformanceSettingsLogic.ShellRedrawInvalidate, settings.ShellRedrawMode);
        Assert.False(settings.ShowBookmarkBar);

        // 未被预设改动的项
        Assert.False(settings.AutoCheckUpdates);
        Assert.False(settings.RestoreLastSession);
        Assert.True(settings.ShowPreviewPane);
        Assert.True(settings.ShowSecondPane);
        Assert.True(settings.ShowNativeCommandBar);
        Assert.Equal(nameof(AppTheme.Dark), settings.Theme);
        Assert.True(settings.CaptureExplorer);
        Assert.True(settings.IsExtensionEnabled("quick-look"));
    }

    [Fact]
    public void ApplyDefaultsRestoresPresetItemsWithoutTouchingOthers()
    {
        var settings = new AppSettings { Theme = nameof(AppTheme.Dark) };
        ExtensionSettingsLogic.SetEnabled(settings.Extensions, "quick-look", true);
        PerformanceSettingsLogic.ApplyLowEndPreset(settings);

        PerformanceSettingsLogic.ApplyDefaults(settings);

        var fresh = new AppSettings();
        Assert.Equal(fresh.PerformanceProfile, settings.PerformanceProfile);
        Assert.Equal(fresh.ShowDetailsPane, settings.ShowDetailsPane);
        Assert.Equal(fresh.ShowNativeSidebar, settings.ShowNativeSidebar);
        Assert.Equal(fresh.ShowBookmarkBar, settings.ShowBookmarkBar);
        Assert.Equal(fresh.AutoFolderSize, settings.AutoFolderSize);
        Assert.Equal(fresh.MaxLiveViews, settings.MaxLiveViews);
        Assert.Equal(fresh.IdleThresholdSeconds, settings.IdleThresholdSeconds);
        Assert.Equal(fresh.DisableThumbnailViews, settings.DisableThumbnailViews);
        Assert.Equal(fresh.EnableHoverPrefetch, settings.EnableHoverPrefetch);
        Assert.Equal(fresh.EnableAddressSuggestions, settings.EnableAddressSuggestions);
        Assert.Equal(fresh.EnableWheelViewSwitch, settings.EnableWheelViewSwitch);
        Assert.Equal(fresh.DisableEffects, settings.DisableEffects);
        Assert.Equal(fresh.DisableLayeredPopups, settings.DisableLayeredPopups);
        Assert.Equal(fresh.DeferEverythingProbe, settings.DeferEverythingProbe);
        Assert.Equal(fresh.LocalSearchMaxResults, settings.LocalSearchMaxResults);
        Assert.Equal(fresh.LocalSearchTimeBudgetMs, settings.LocalSearchTimeBudgetMs);
        Assert.Equal(fresh.LocalSearchProgressIntervalMs, settings.LocalSearchProgressIntervalMs);
        Assert.Equal(fresh.ShellThemeOnNavigate, settings.ShellThemeOnNavigate);
        Assert.Equal(fresh.ShellRedrawMode, settings.ShellRedrawMode);
        // 不相关字段保留
        Assert.Equal(nameof(AppTheme.Dark), settings.Theme);
        Assert.True(settings.IsExtensionEnabled("quick-look"));
    }

    [Fact]
    public void EnumsAndNumericSettingsAreNormalizedAndClamped()
    {
        Assert.Equal(PerformanceSettingsLogic.ProfileDefault, PerformanceSettingsLogic.NormalizeProfile(null));
        Assert.Equal(PerformanceSettingsLogic.ProfileDefault, PerformanceSettingsLogic.NormalizeProfile("unknown"));
        Assert.Equal(PerformanceSettingsLogic.ProfileLowEnd, PerformanceSettingsLogic.NormalizeProfile("lowend"));

        Assert.Equal(8, PerformanceSettingsLogic.ResolveMaxLiveViews(0));
        Assert.Equal(8, PerformanceSettingsLogic.ResolveMaxLiveViews(-3));
        Assert.Equal(3, PerformanceSettingsLogic.ResolveMaxLiveViews(3));
        Assert.Equal(32, PerformanceSettingsLogic.ResolveMaxLiveViews(999));

        Assert.Equal(120, PerformanceSettingsLogic.ResolveIdleThresholdSeconds(0));
        Assert.Equal(5, PerformanceSettingsLogic.ResolveIdleThresholdSeconds(1));
        Assert.Equal(3600, PerformanceSettingsLogic.ResolveIdleThresholdSeconds(99999));

        Assert.Equal(2_000, PerformanceSettingsLogic.ResolveLocalSearchMaxResults(0));
        Assert.Equal(50, PerformanceSettingsLogic.ResolveLocalSearchMaxResults(1));
        Assert.Equal(500, PerformanceSettingsLogic.ResolveLocalSearchMaxResults(500));

        Assert.Equal(5_000, PerformanceSettingsLogic.ResolveLocalSearchTimeBudgetMs(0));
        Assert.Equal(250, PerformanceSettingsLogic.ResolveLocalSearchTimeBudgetMs(1));
        Assert.Equal(2_000, PerformanceSettingsLogic.ResolveLocalSearchTimeBudgetMs(2_000));

        Assert.Equal(100, PerformanceSettingsLogic.ResolveLocalSearchProgressIntervalMs(0));
        Assert.Equal(50, PerformanceSettingsLogic.ResolveLocalSearchProgressIntervalMs(1));
        Assert.Equal(300, PerformanceSettingsLogic.ResolveLocalSearchProgressIntervalMs(300));

        // 下拉选项回填取最近档位。
        Assert.Equal(1, PerformanceSettingsLogic.ClosestOptionIndex([2, 3, 4, 6, 8], 3));
        Assert.Equal(3, PerformanceSettingsLogic.ClosestOptionIndex([2, 3, 4, 6, 8], 7));
        Assert.Equal(4, PerformanceSettingsLogic.ClosestOptionIndex([2, 3, 4, 6, 8], 9));
        Assert.Equal(0, PerformanceSettingsLogic.ClosestOptionIndex([2, 3, 4, 6, 8], 1));

        // 手改的非档位值（5）回填成最近档（4）后未被用户改动时，保存时保留原值；
        // 只有用户真的切换到别的档位才写新档位。
        Assert.Equal(5, PerformanceSettingsLogic.ResolveSelectedOption(
            5, 2, PerformanceSettingsLogic.MaxLiveViewsOptions,
            PerformanceSettingsLogic.ResolveMaxLiveViews));
        Assert.Equal(6, PerformanceSettingsLogic.ResolveSelectedOption(
            5, 3, PerformanceSettingsLogic.MaxLiveViewsOptions,
            PerformanceSettingsLogic.ResolveMaxLiveViews));
        Assert.Equal(3, PerformanceSettingsLogic.ResolveSelectedOption(
            3, 1, PerformanceSettingsLogic.MaxLiveViewsOptions,
            PerformanceSettingsLogic.ResolveMaxLiveViews));
    }

    [Fact]
    public void LocalSearchOptionsFollowSettings()
    {
        var normal = PerformanceSettingsLogic.BuildLocalSearchOptions(new AppSettings());
        Assert.Equal(2_000, normal.Limits.MaxHits);
        Assert.Equal(TimeSpan.FromSeconds(5), normal.Limits.MaxDuration);
        Assert.Equal(100, normal.ProgressIntervalMs);
        Assert.Equal("上限 2,000 项 / 5 秒", PerformanceSettingsLogic.DescribeLocalSearchLimits(new AppSettings()));

        var lowEndSettings = new AppSettings();
        PerformanceSettingsLogic.ApplyLowEndPreset(lowEndSettings);
        var lowEnd = PerformanceSettingsLogic.BuildLocalSearchOptions(lowEndSettings);
        Assert.Equal(500, lowEnd.Limits.MaxHits);
        Assert.Equal(TimeSpan.FromSeconds(2), lowEnd.Limits.MaxDuration);
        Assert.Equal(300, lowEnd.ProgressIntervalMs);
        Assert.Equal("上限 500 项 / 2 秒", PerformanceSettingsLogic.DescribeLocalSearchLimits(lowEndSettings));
    }

    [Fact]
    public void HibernationPolicyHonorsConfiguredQuotaAndThreshold()
    {
        var now = new DateTime(2026, 1, 1, 12, 0, 0, DateTimeKind.Utc);
        // 4 个已物化标签，最近 3 个（1/2/3）在配额内，0 号空闲 45 秒。
        var tabs = new[]
        {
            new TabHibernationPolicy.Candidate(false, true, true, false, now.AddSeconds(-45)),
            new TabHibernationPolicy.Candidate(false, true, true, false, now.AddSeconds(-40)),
            new TabHibernationPolicy.Candidate(false, true, true, false, now.AddSeconds(-35)),
            new TabHibernationPolicy.Candidate(true, true, true, false, now),
        };

        // 默认配额 8：4 个标签全在配额内，不休眠。
        Assert.Empty(TabHibernationPolicy.SelectForHibernation(tabs, now));

        // 低端档 3 个配额 + 30 秒阈值：0 号超配额且空闲 45 秒 → 休眠。
        Assert.Equal(
            new[] { 0 },
            TabHibernationPolicy.SelectForHibernation(tabs, now, 3, TimeSpan.FromSeconds(30)));

        // 同一个 3 配额，但空闲阈值仍是默认 2 分钟：45 秒不够，不休眠。
        Assert.Empty(TabHibernationPolicy.SelectForHibernation(tabs, now, 3, TimeSpan.FromMinutes(2)));
    }

    [Fact]
    public void WheelViewLadderDropsThumbnailsWhenDisabled()
    {
        var allow = PerformanceSettingsLogic.BuildWheelViewLadder(allowThumbnails: true);
        Assert.Equal(6, allow.Count);
        Assert.Contains(allow, stop => stop.Mode == ExplorerBrowserViewMode.Thumbnail && stop.ThumbnailSize == 96);
        Assert.Contains(allow, stop => stop.Mode == ExplorerBrowserViewMode.Thumbnail && stop.ThumbnailSize == 256);

        var disabled = PerformanceSettingsLogic.BuildWheelViewLadder(allowThumbnails: false);
        Assert.Equal(4, disabled.Count);
        Assert.DoesNotContain(disabled, stop => stop.Mode == ExplorerBrowserViewMode.Thumbnail);
        Assert.Equal(ExplorerBrowserViewMode.Details, disabled[0].Mode);

        Assert.True(PerformanceSettingsLogic.IsThumbnailViewTag("LargeIcon"));
        Assert.True(PerformanceSettingsLogic.IsThumbnailViewTag("ExtraLargeIcon"));
        Assert.False(PerformanceSettingsLogic.IsThumbnailViewTag("Details"));
        Assert.False(PerformanceSettingsLogic.IsThumbnailViewTag(null));
    }

    [Fact]
    public void ShellRedrawModeNormalizesAndSelectsFlags()
    {
        Assert.Equal(
            PerformanceSettingsLogic.ShellRedrawUpdateNow,
            PerformanceSettingsLogic.NormalizeShellRedrawMode(null));
        Assert.Equal(
            PerformanceSettingsLogic.ShellRedrawUpdateNow,
            PerformanceSettingsLogic.NormalizeShellRedrawMode("bogus"));
        Assert.Equal(
            PerformanceSettingsLogic.ShellRedrawInvalidate,
            PerformanceSettingsLogic.NormalizeShellRedrawMode("rdwinvalidate"));

        Assert.True(PerformanceSettingsLogic.ShouldUseImmediateRedraw(
            PerformanceSettingsLogic.ShellRedrawUpdateNow));
        Assert.False(PerformanceSettingsLogic.ShouldUseImmediateRedraw(
            PerformanceSettingsLogic.ShellRedrawInvalidate));
    }

    [Fact]
    public void EveryPerformanceSettingIsReadByProductCode()
    {
        // 防止设置只存在于 AppStorage / 设置页却没人读取（死代码 / UI 空壳）。
        var command = ReadSource("Controllers", "FileCommandCoordinator.cs");
        Assert.Contains("AppSettings.Current.AutoFolderSize", command);

        var tabStrip = ReadSource("Controllers", "TabStripController.cs");
        Assert.Contains("AppSettings.Current.MaxLiveViews", tabStrip);
        Assert.Contains("AppSettings.Current.IdleThresholdSeconds", tabStrip);
        Assert.Contains("AppSettings.Current.EnableHoverPrefetch", tabStrip);

        var browserTab = ReadSource("Controls", "BrowserTab.cs");
        Assert.Contains("AppSettings.Current.DisableThumbnailViews", browserTab);
        Assert.Contains("AppSettings.Current.EnableWheelViewSwitch", browserTab);
        Assert.Contains("AppSettings.Current.ShellThemeOnNavigate", browserTab);

        Assert.Contains("AppSettings.Current.EnableAddressSuggestions",
            ReadSource("Controllers", "AddressOmniboxController.cs"));
        Assert.Contains("AppSettings.Current.DisableEffects",
            ReadSource("Views", "DropPointWindow.cs"));
        Assert.Contains("AppSettings.Current.ShellRedrawMode",
            ReadSource("App", "ThemeManager.cs"));

        var search = ReadSource("Controllers", "OmniboxSearchCoordinator.cs");
        Assert.Contains("PerformanceSettingsLogic.BuildLocalSearchOptions(", search);
        Assert.Contains("EnsureEverythingProbed", search);

        var main = ReadSource("Views", "MainWindow.xaml.cs");
        Assert.Contains("AppSettings.Current.DeferEverythingProbe", main);
        Assert.Contains("ApplyPerformanceVisualSettings();", main);
        Assert.Contains("CapturePerformanceSnapshot()", main);
        Assert.Contains("ApplyPerformanceSettingsAfterDialog(", main);

        var performance = ReadSource("Views", "MainWindow.Performance.cs");
        Assert.Contains("DisableEffects", performance);
        Assert.Contains("DisableLayeredPopups", performance);
        Assert.Contains("DisableThumbnailViews", performance);
        Assert.Contains("EnableAddressSuggestions", performance);
        Assert.Contains("AutoFolderSize", performance);
        Assert.Contains("AllowsTransparency = !disableLayeredPopups", performance);

        var settingsXaml = ReadSource("Views", "SettingsWindow.xaml");
        Assert.Contains("x:Name=\"PanelPerformance\"", settingsXaml);
        foreach (var control in new[]
                 {
                     "LowEndModeCheckBox", "AutoFolderSizeCheckBox", "MaxLiveViewsCombo",
                     "IdleThresholdCombo", "DisableThumbnailViewsCheckBox", "EnableHoverPrefetchCheckBox",
                     "EnableAddressSuggestionsCheckBox", "EnableWheelViewSwitchCheckBox",
                     "DisableEffectsCheckBox", "DisableLayeredPopupsCheckBox", "DeferEverythingProbeCheckBox",
                     "LocalSearchMaxResultsCombo", "LocalSearchTimeBudgetCombo",
                     "LocalSearchProgressIntervalCombo", "ShellThemeOnNavigateCheckBox",
                     "ShellRedrawWaitCheckBox", "PerformanceResetButton",
                 })
        {
            Assert.Contains($"x:Name=\"{control}\"", settingsXaml);
        }

        var settingsCode = ReadSource("Views", "SettingsWindow.xaml.cs");
        Assert.Contains("LoadPerformanceSettings();", settingsCode);
        Assert.Contains("WritePerformanceSettings(AppSettings.Current);", settingsCode);
        Assert.Contains("PerformanceSettingsLogic.ApplyLowEndPreset(preview)", settingsCode);
        Assert.Contains("PerformanceSettingsLogic.ApplyDefaults(defaults)", settingsCode);
        Assert.Contains("HasPerformanceUnsavedChanges()", settingsCode);
    }
}
