using System.Globalization;
using Microsoft.WindowsAPICodePack.Controls;

namespace FileTabs;

/// <summary>
/// 低端电脑模式与性能相关设置的纯逻辑：默认值、一键预设、取值夹取，以及
/// 各接入点共用的派生值（本地搜索选项、滚轮视图阶梯）。抽成静态函数是为了
/// 能在不创建 WPF 窗口的情况下单测预设与关键生效分支。
/// </summary>
public static class PerformanceSettingsLogic
{
    public const string ProfileDefault = "Default";
    public const string ProfileLowEnd = "LowEnd";

    public const string ShellRedrawUpdateNow = "RdwUpdateNow";
    public const string ShellRedrawInvalidate = "RdwInvalidate";

    // ---------- 默认值（普通模式） ----------
    public const int DefaultMaxLiveViews = 8;
    public const int DefaultIdleThresholdSeconds = 120;
    public const int DefaultLocalSearchMaxResults = 2_000;
    public const int DefaultLocalSearchTimeBudgetMs = 5_000;
    public const int DefaultLocalSearchProgressIntervalMs = 100;

    // ---------- 低端档建议值（文档第 9 节第 1–15 项） ----------
    public const int LowEndMaxLiveViews = 3;
    public const int LowEndIdleThresholdSeconds = 30;
    public const int LowEndLocalSearchMaxResults = 500;
    public const int LowEndLocalSearchTimeBudgetMs = 2_000;
    public const int LowEndLocalSearchProgressIntervalMs = 300;

    /// <summary>设置页下拉选项；夹取范围也按这些档位取最近值，避免 UI 与存盘值分叉。</summary>
    public static readonly IReadOnlyList<int> MaxLiveViewsOptions = [2, 3, 4, 6, 8];
    public static readonly IReadOnlyList<int> IdleThresholdOptionsSeconds = [30, 60, 120];
    public static readonly IReadOnlyList<int> LocalSearchMaxResultsOptions = [500, 1000, 2000];
    public static readonly IReadOnlyList<int> LocalSearchTimeBudgetOptionsMs = [2000, 3000, 5000];
    public static readonly IReadOnlyList<int> LocalSearchProgressIntervalOptionsMs = [100, 200, 300];

    public static bool IsLowEndProfile(AppSettings settings)
        => NormalizeProfile(settings.PerformanceProfile) == ProfileLowEnd;

    public static string NormalizeProfile(string? value)
        => string.Equals(value, ProfileLowEnd, StringComparison.OrdinalIgnoreCase)
            ? ProfileLowEnd
            : ProfileDefault;

    /// <summary>
    /// 一键套用低端电脑模式：只写文档第 9 节「进预设 = 是」的 15 项。
    /// 不碰 AutoCheckUpdates / RestoreLastSession / 扩展开关 / 主题。
    /// </summary>
    public static void ApplyLowEndPreset(AppSettings settings)
    {
        settings.PerformanceProfile = ProfileLowEnd;
        // 第 1–2 项（已有）
        settings.ShowDetailsPane = false;
        settings.ShowNativeSidebar = false;
        // 第 3–15 项
        settings.AutoFolderSize = false;
        settings.MaxLiveViews = LowEndMaxLiveViews;
        settings.IdleThresholdSeconds = LowEndIdleThresholdSeconds;
        settings.DisableThumbnailViews = true;
        settings.EnableHoverPrefetch = false;
        settings.EnableAddressSuggestions = false;
        settings.EnableWheelViewSwitch = false;
        settings.DisableEffects = true;
        settings.DisableLayeredPopups = true;
        settings.DeferEverythingProbe = true;
        settings.LocalSearchMaxResults = LowEndLocalSearchMaxResults;
        settings.LocalSearchTimeBudgetMs = LowEndLocalSearchTimeBudgetMs;
        settings.LocalSearchProgressIntervalMs = LowEndLocalSearchProgressIntervalMs;
        settings.ShellThemeOnNavigate = false;
        settings.ShellRedrawMode = ShellRedrawInvalidate;
        // 第 15 项（已有）
        settings.ShowBookmarkBar = false;
    }

    /// <summary>
    /// 关闭低端电脑模式 / 恢复默认：把这 15 项还原为各平台默认值。
    /// 其余设置（扩展、快捷键、主题、会话恢复等）不变。
    /// </summary>
    public static void ApplyDefaults(AppSettings settings)
    {
        settings.PerformanceProfile = ProfileDefault;
        settings.ShowDetailsPane = true;
        settings.ShowNativeSidebar = true;
        settings.AutoFolderSize = true;
        settings.MaxLiveViews = DefaultMaxLiveViews;
        settings.IdleThresholdSeconds = DefaultIdleThresholdSeconds;
        settings.DisableThumbnailViews = false;
        settings.EnableHoverPrefetch = true;
        settings.EnableAddressSuggestions = true;
        settings.EnableWheelViewSwitch = true;
        settings.DisableEffects = false;
        settings.DisableLayeredPopups = false;
        settings.DeferEverythingProbe = false;
        settings.LocalSearchMaxResults = DefaultLocalSearchMaxResults;
        settings.LocalSearchTimeBudgetMs = DefaultLocalSearchTimeBudgetMs;
        settings.LocalSearchProgressIntervalMs = DefaultLocalSearchProgressIntervalMs;
        settings.ShellThemeOnNavigate = true;
        settings.ShellRedrawMode = ShellRedrawUpdateNow;
        settings.ShowBookmarkBar = true;
    }

    // ---------- 取值夹取（settings.json 可被手工编辑） ----------

    public static int ResolveMaxLiveViews(int configured)
        => configured <= 0 ? DefaultMaxLiveViews : Math.Clamp(configured, 1, 32);

    public static int ResolveIdleThresholdSeconds(int configured)
        => configured <= 0 ? DefaultIdleThresholdSeconds : Math.Clamp(configured, 5, 3600);

    public static int ResolveLocalSearchMaxResults(int configured)
        => configured <= 0 ? DefaultLocalSearchMaxResults : Math.Clamp(configured, 50, 20_000);

    public static int ResolveLocalSearchTimeBudgetMs(int configured)
        => configured <= 0 ? DefaultLocalSearchTimeBudgetMs : Math.Clamp(configured, 250, 60_000);

    public static int ResolveLocalSearchProgressIntervalMs(int configured)
        => configured <= 0 ? DefaultLocalSearchProgressIntervalMs : Math.Clamp(configured, 50, 5_000);

    /// <summary>在支持的下拉档位里选与存盘值最接近的一项（设置页回填用）。</summary>
    public static int ClosestOptionIndex(IReadOnlyList<int> options, int value)
    {
        if (options.Count == 0) return -1;
        var best = 0;
        var bestDistance = Math.Abs(options[0] - value);
        for (var index = 1; index < options.Count; index++)
        {
            var distance = Math.Abs(options[index] - value);
            if (distance < bestDistance)
            {
                best = index;
                bestDistance = distance;
            }
        }
        return best;
    }

    /// <summary>
    /// 设置页把下拉选中项写回存盘值：如果用户没动过下拉（仍是按存盘值回填的最近档位），
    /// 保留原始值，避免手改的非档位值（如 5）点确定时被静默改成最近档（4）。
    /// </summary>
    public static int ResolveSelectedOption(
        int configuredValue,
        int selectedIndex,
        IReadOnlyList<int> options,
        Func<int, int> normalize)
    {
        var normalized = normalize(configuredValue);
        if (selectedIndex == ClosestOptionIndex(options, normalized)) return configuredValue;
        return selectedIndex >= 0 && selectedIndex < options.Count
            ? options[selectedIndex]
            : normalized;
    }

    // ---------- 本地搜索兜底限流（第 13 项） ----------

    public static LocalSearchOptions BuildLocalSearchOptions(AppSettings settings)
        => new()
        {
            Limits = new LocalSearchLimits(
                ResolveLocalSearchMaxResults(settings.LocalSearchMaxResults),
                TimeSpan.FromMilliseconds(ResolveLocalSearchTimeBudgetMs(settings.LocalSearchTimeBudgetMs))),
            ProgressIntervalMs = ResolveLocalSearchProgressIntervalMs(settings.LocalSearchProgressIntervalMs),
            ReuseScan = true,
        };

    public static string FormatBudgetSeconds(TimeSpan budget)
        => (budget.TotalMilliseconds / 1000d).ToString("0.#", CultureInfo.InvariantCulture);

    /// <summary>设置页与搜索提示共用的一句限流说明，如「上限 500 项 / 2 秒」。</summary>
    public static string DescribeLocalSearchLimits(AppSettings settings)
    {
        var options = BuildLocalSearchOptions(settings);
        return $"上限 {options.Limits.MaxHits:N0} 项 / {FormatBudgetSeconds(options.Limits.MaxDuration)} 秒";
    }

    // ---------- 壳层主题下发与重绘（第 14 项） ----------

    public static string NormalizeShellRedrawMode(string? value)
        => string.Equals(value, ShellRedrawInvalidate, StringComparison.OrdinalIgnoreCase)
            ? ShellRedrawInvalidate
            : ShellRedrawUpdateNow;

    /// <summary>true = 保留 RdwUpdateNow（等待重绘完成）；false = 只用 RdwInvalidate 异步重绘。</summary>
    public static bool ShouldUseImmediateRedraw(string? mode)
        => NormalizeShellRedrawMode(mode) == ShellRedrawUpdateNow;

    // ---------- 视图模式（第 6、9 项） ----------

    public static bool IsThumbnailViewTag(string? tag)
        => tag is "LargeIcon" or "ExtraLargeIcon";

    private static readonly (ExplorerBrowserViewMode Mode, int? ThumbnailSize)[] FullWheelViewLadder =
    {
        (ExplorerBrowserViewMode.Details, null),
        (ExplorerBrowserViewMode.List, null),
        (ExplorerBrowserViewMode.SmallIcon, null),
        (ExplorerBrowserViewMode.Icon, null),
        (ExplorerBrowserViewMode.Thumbnail, 96),
        (ExplorerBrowserViewMode.Thumbnail, 256),
    };

    /// <summary>
    /// Ctrl+滚轮的视图阶梯。禁用缩略图视图时去掉两个 Thumbnail 档，避免滚轮
    /// 误触 96/256 px 缩略图导致整目录解码。
    /// </summary>
    public static IReadOnlyList<(ExplorerBrowserViewMode Mode, int? ThumbnailSize)> BuildWheelViewLadder(
        bool allowThumbnails)
    {
        if (allowThumbnails) return FullWheelViewLadder;
        return FullWheelViewLadder
            .Where(stop => stop.Mode != ExplorerBrowserViewMode.Thumbnail)
            .ToArray();
    }
}
