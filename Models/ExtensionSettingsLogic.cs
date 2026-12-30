using System.Globalization;

namespace FileTabs;

/// <summary>
/// 扩展开关的纯逻辑：默认全关、按 Id 查询、排序归一化与旧字段迁移策略。
/// 不依赖 WPF 或文件系统，便于单测固定 "升级后不自动开启" 的硬约束。
/// </summary>
public static class ExtensionSettingsLogic
{
    public const int CurrentVersion = 1;

    /// <summary>是否固定到工具栏。与启用分开，缺省固定。</summary>
    public static bool IsPinned(ExtensionSettings? settings, string id)
        => settings is null || !settings.Unpinned.Contains(id);

    public static void SetPinned(ExtensionSettings settings, string id, bool pinned)
    {
        settings.Unpinned.RemoveAll(other => other == id);
        if (!pinned) settings.Unpinned.Add(id);
    }

    /// <summary>工具栏上的扩展：已启用且已固定。</summary>
    public static IReadOnlyList<ExtensionFeature> PinnedFeatures(
        IEnumerable<ExtensionFeature> features, ExtensionSettings? settings)
        => VisibleFeatures(features, settings).Where(feature => IsPinned(settings, feature.Id)).ToList();

    public static string GetOption(ExtensionSettings settings, string key, string fallback)
        => settings.Options.TryGetValue(key, out var value) && value is not null ? value : fallback;

    public static bool GetOption(ExtensionSettings settings, string key, bool fallback)
        => bool.TryParse(GetOption(settings, key, ""), out var value) ? value : fallback;

    public static int GetOption(ExtensionSettings settings, string key, int fallback, int min, int max)
        => int.TryParse(GetOption(settings, key, ""), NumberStyles.Integer, CultureInfo.InvariantCulture, out var value)
           && value >= min && value <= max ? value : fallback;

    public static void SetOption(ExtensionSettings settings, string key, object value)
        => settings.Options[key] = Convert.ToString(value, CultureInfo.InvariantCulture) ?? "";

    /// <summary>记住的窗口尺寸夹在最小尺寸与工作区之间；没记过或数据损坏时用默认值。</summary>
    public static (double Width, double Height) ResolveWindowSize(
        ExtensionSettings settings, ExtensionFeature feature, double workWidth, double workHeight)
    {
        var width = feature.DefaultWidth;
        var height = feature.DefaultHeight;
        if (settings.WindowSizes.TryGetValue(feature.Id, out var saved) && saved is not null)
        {
            if (double.IsFinite(saved.Width) && saved.Width > 0) width = saved.Width;
            if (double.IsFinite(saved.Height) && saved.Height > 0) height = saved.Height;
        }
        return (
            Math.Max(feature.MinWidth, Math.Min(width, workWidth)),
            Math.Max(feature.MinHeight, Math.Min(height, workHeight)));
    }

    /// <summary>记下用户调整后的尺寸。与当前生效值一致时不写，返回是否有变化。</summary>
    public static bool RememberWindowSize(
        ExtensionSettings settings, string id, double width, double height, double openedWidth, double openedHeight)
    {
        if (!double.IsFinite(width) || !double.IsFinite(height) || width <= 0 || height <= 0) return false;
        if (Math.Abs(width - openedWidth) < 1 && Math.Abs(height - openedHeight) < 1) return false;
        settings.WindowSizes[id] = new ExtensionWindowSize { Width = Math.Round(width), Height = Math.Round(height) };
        return true;
    }

    /// <summary>
    /// 是否启用。字典里没有的 Id 一律视为 false（默认全关），
    /// 因此旧版 settings.json 缺整个 Extensions 节点时自然全关。
    /// </summary>
    public static bool IsEnabled(ExtensionSettings? settings, string id)
        => settings?.Enabled is { } enabled
           && enabled.TryGetValue(id, out var value)
           && value;

    /// <summary>写入单个开关；只改内存，落盘由调用方统一负责。</summary>
    public static void SetEnabled(ExtensionSettings settings, string id, bool enabled)
    {
        settings.Enabled ??= new Dictionary<string, bool>(StringComparer.Ordinal);
        if (enabled) settings.Enabled[id] = true;
        else settings.Enabled.Remove(id);
    }

    public static int EnabledCount(ExtensionSettings? settings)
        => settings?.Enabled?.Count(pair => pair.Value) ?? 0;

    /// <summary>
    /// 老版本顶层 DropPointEnabled 的迁移策略。产品硬约束是"全部默认关闭"，
    /// 所以这里刻意返回 false：旧字段只被 ExtensionData 容错保留，不自动开启。
    /// 若产品后续改变主意，只需要改这一个函数。
    /// </summary>
    public static bool ShouldMigrateLegacyDropPoint(bool legacyDropPointEnabled)
        => false;

    /// <summary>
    /// 取扩展的展示序号；没有显式排序时退回注册顺序。
    /// 同序号按注册顺序稳定排列，避免每次启动顺序漂移。
    /// </summary>
    public static int OrderOf(ExtensionSettings? settings, string id, int registrationIndex)
        => settings?.Order is { } order && order.TryGetValue(id, out var value)
            ? value
            : registrationIndex;

    /// <summary>
    /// 归一化排序表：补齐已注册 Id（按注册顺序），清掉未知 Id，
    /// 并把重号改写成注册顺序，保证工具栏渲染顺序确定。
    /// </summary>
    public static void NormalizeOrder(ExtensionSettings settings, IReadOnlyList<string> registeredIds)
    {
        settings.Order ??= new Dictionary<string, int>(StringComparer.Ordinal);
        var normalized = new Dictionary<string, int>(StringComparer.Ordinal);
        var used = new HashSet<int>();

        // 第一遍：保留用户显式设置且不重复的序号，自定义顺序优先。
        foreach (var id in registeredIds)
        {
            if (settings.Order.TryGetValue(id, out var order)
                && order >= 0
                && used.Add(order))
            {
                normalized[id] = order;
            }
        }

        // 第二遍：缺失或重号的按注册顺序补一个未被占用的序号。
        for (var index = 0; index < registeredIds.Count; index++)
        {
            var id = registeredIds[index];
            if (normalized.ContainsKey(id)) continue;
            var candidate = index;
            while (!used.Add(candidate)) candidate++;
            normalized[id] = candidate;
        }

        settings.Order = normalized;
    }

    /// <summary>
    /// 按启用状态与排序返回要显示在工具栏上的扩展（注册顺序作为兜底）。
    /// </summary>
    public static IReadOnlyList<ExtensionFeature> VisibleFeatures(
        IEnumerable<ExtensionFeature> features, ExtensionSettings? settings)
    {
        var list = features.ToList();
        return list
            .Select((feature, index) => (feature, index))
            .Where(pair => IsEnabled(settings, pair.feature.Id))
            // 显式排序永远排在未设置项之前；同组内按序号与注册顺序稳定排列。
            .OrderBy(pair => settings?.Order?.ContainsKey(pair.feature.Id) == true ? 0 : 1)
            .ThenBy(pair => OrderOf(settings, pair.feature.Id, pair.index))
            .ThenBy(pair => pair.index)
            .Select(pair => pair.feature)
            .ToList();
    }
}
