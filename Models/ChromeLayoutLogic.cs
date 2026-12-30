namespace FileTabs;

/// <summary>settings.json 里的自由布局：各栏顺序与扩展图标的位置。全空即默认布局。</summary>
public sealed class ChromeLayoutSettings
{
    private List<string> _barOrder = new();
    private Dictionary<string, List<string>> _extensionZones = new(StringComparer.Ordinal);

    /// <summary>从上到下的各栏 Id。</summary>
    public List<string> BarOrder { get => _barOrder; set => _barOrder = value ?? new(); }

    /// <summary>放置区 Id → 该区内从左到右的扩展 Id。没出现的扩展放在默认区。</summary>
    public Dictionary<string, List<string>> ExtensionZones
    {
        get => _extensionZones;
        set => _extensionZones = value ?? new(StringComparer.Ordinal);
    }
}

/// <summary>自由布局的纯逻辑，不依赖 WPF。</summary>
public static class ChromeLayoutLogic
{
    public const string AddressBar = "address";
    public const string BookmarkBar = "bookmarks";
    public const string Toolbar = "toolbar";

    public const string AddressLeft = "address-left";
    public const string AddressRight = "address-right";
    public const string Bookmarks = "bookmarks";
    public const string ToolbarLeftEnd = "toolbar-left-end";
    /// <summary>默认区：右侧「视图」按钮之前。</summary>
    public const string DefaultZone = "toolbar-right";

    private static readonly string[] DefaultBars = [AddressBar, BookmarkBar, Toolbar];

    /// <summary>工具栏左侧放置区，键是紧跟其后的内置按钮。</summary>
    public static IReadOnlyList<string> ToolbarLeftZones { get; } =
    [
        "before-new", "before-cut", "before-copy", "before-paste", "before-rename",
        "before-delete", "before-terminal", "before-properties", ToolbarLeftEnd,
    ];

    public static IReadOnlyList<string> ToolbarRightZones { get; } =
    [
        DefaultZone, "before-dual", "before-sync", "before-recent", "before-extensions", "before-more",
    ];

    /// <summary>全部放置区，按视觉先后排列。</summary>
    public static IReadOnlyList<string> AllZones { get; } =
        [AddressLeft, AddressRight, Bookmarks, .. ToolbarLeftZones, .. ToolbarRightZones];

    public static string BarOf(string zone) => zone switch
    {
        AddressLeft or AddressRight => AddressBar,
        Bookmarks => BookmarkBar,
        _ => Toolbar,
    };

    /// <summary>去掉未知和重复项，缺的栏按默认顺序补在后面。</summary>
    public static List<string> NormalizeBars(IEnumerable<string>? order)
    {
        var result = new List<string>(DefaultBars.Length);
        foreach (var bar in order ?? [])
        {
            if (DefaultBars.Contains(bar) && !result.Contains(bar)) result.Add(bar);
        }
        foreach (var bar in DefaultBars)
        {
            if (!result.Contains(bar)) result.Add(bar);
        }
        return result;
    }

    public static bool IsDefaultBars(IReadOnlyList<string> order) => order.SequenceEqual(DefaultBars);

    public static List<string> MoveBar(IEnumerable<string>? order, string bar, int index)
    {
        var result = NormalizeBars(order);
        if (!result.Remove(bar)) return result;
        result.Insert(Math.Clamp(index, 0, result.Count), bar);
        return result;
    }

    /// <summary>用户没摆过位置时扩展所在的区：处理选中文件的扩展挨着相关操作。</summary>
    public static string DefaultZoneFor(string id) => id switch
    {
        "batch-rename" => "before-delete",
        "nekodrop-send" or "droppoint" => "before-rename",
        _ => DefaultZone,
    };

    /// <summary>
    /// 把已启用的扩展分到各放置区。区内按保存的顺序，未保存位置的按传入顺序排在各自默认区末尾。
    /// </summary>
    public static Dictionary<string, List<string>> Resolve(
        ChromeLayoutSettings? layout, IReadOnlyList<string> enabledIds)
    {
        var zones = AllZones.ToDictionary(zone => zone, _ => new List<string>(), StringComparer.Ordinal);
        var pending = new HashSet<string>(enabledIds, StringComparer.Ordinal);
        if (layout is not null)
        {
            foreach (var zone in AllZones)
            {
                if (!layout.ExtensionZones.TryGetValue(zone, out var ids) || ids is null) continue;
                foreach (var id in ids)
                {
                    if (id is not null && pending.Remove(id)) zones[zone].Add(id);
                }
            }
        }
        foreach (var id in enabledIds)
        {
            if (pending.Remove(id)) zones[DefaultZoneFor(id)].Add(id);
        }
        return zones;
    }

    /// <summary>
    /// 把扩展移到某区第 index 个已启用图标之前。暂时关闭的扩展保留原位置。
    /// </summary>
    public static void MoveExtension(
        ChromeLayoutSettings layout, IReadOnlyList<string> enabledIds, string id, string zone, int index)
    {
        if (!AllZones.Contains(zone) || !enabledIds.Contains(id)) return;
        var resolved = Resolve(layout, enabledIds);
        foreach (var ids in resolved.Values) ids.Remove(id);
        var target = resolved[zone];
        target.Insert(Math.Clamp(index, 0, target.Count), id);

        var enabled = new HashSet<string>(enabledIds, StringComparer.Ordinal);
        var next = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        foreach (var key in AllZones)
        {
            var ids = new List<string>(resolved[key]);
            if (layout.ExtensionZones.TryGetValue(key, out var saved) && saved is not null)
            {
                for (var i = 0; i < saved.Count; i++)
                {
                    if (saved[i] is { } other && !enabled.Contains(other) && !ids.Contains(other))
                        ids.Insert(Math.Min(i, ids.Count), other);
                }
            }
            if (ids.Count > 0) next[key] = ids;
        }
        layout.ExtensionZones = next;
    }

    public static void Reset(ChromeLayoutSettings layout)
    {
        layout.BarOrder = new();
        layout.ExtensionZones = new(StringComparer.Ordinal);
    }

    /// <summary>地址栏最多放几个扩展图标，保证地址框至少还有约 220px。</summary>
    public static int AddressCapacity(double width)
    {
        if (!double.IsFinite(width) || width <= 0) return int.MaxValue;
        // 四个导航按钮 + 搜索框 + 地址框留白。
        var reserved = 4 * CommandBarLayout.Slot + (width < 760 ? 168 : 240) + 16 + 220;
        return Math.Max(0, (int)((width - reserved) / CommandBarLayout.Slot));
    }

    /// <summary>书签栏的扩展图标最多占三分之一宽度。</summary>
    public static int BookmarkCapacity(double width)
        => !double.IsFinite(width) || width <= 0
            ? int.MaxValue
            : Math.Max(0, (int)(width / 3 / CommandBarLayout.Slot));
}
