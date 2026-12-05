using Microsoft.WindowsAPICodePack.Controls;

namespace FileTabs;

/// <summary>
/// 视图菜单 Tag 与 shell 视图模式的双向映射。settings.json 里只存字符串
/// Tag（Details / LargeIcon…），不把 WindowsAPICodePack 的枚举写进用户数据，
/// 这样枚举改名或升级不会让旧配置整体反序列化失败。
/// </summary>
public static class FolderViewMemory
{
    public static string? TagFor(ExplorerBrowserViewMode mode, int? thumbnailSize) => mode switch
    {
        ExplorerBrowserViewMode.Details => "Details",
        ExplorerBrowserViewMode.List => "List",
        ExplorerBrowserViewMode.SmallIcon => "SmallIcon",
        ExplorerBrowserViewMode.Icon => "Icon",
        ExplorerBrowserViewMode.Tile => "Tile",
        ExplorerBrowserViewMode.Content => "Content",
        ExplorerBrowserViewMode.Thumbnail or ExplorerBrowserViewMode.ThumbStrip
            => (thumbnailSize ?? 96) >= 160 ? "ExtraLargeIcon" : "LargeIcon",
        _ => null,
    };

    public static ExplorerBrowserViewMode? ModeFor(string tag) => tag switch
    {
        "Details" => ExplorerBrowserViewMode.Details,
        "List" => ExplorerBrowserViewMode.List,
        "SmallIcon" => ExplorerBrowserViewMode.SmallIcon,
        "Icon" => ExplorerBrowserViewMode.Icon,
        "LargeIcon" or "ExtraLargeIcon" => ExplorerBrowserViewMode.Thumbnail,
        "Tile" => ExplorerBrowserViewMode.Tile,
        "Content" => ExplorerBrowserViewMode.Content,
        _ => null,
    };

    public static int? ThumbnailSizeFor(string tag) => tag switch
    {
        "LargeIcon" => 96,
        "ExtraLargeIcon" => 256,
        _ => null,
    };

    /// <summary>
    /// 把一条视图记忆插到最前：先去掉同路径旧项（大小写不敏感），再按上限淘汰最旧的。
    /// </summary>
    public static void Upsert(List<FolderViewEntry> views, string path, string tag,
        DateTime updatedAt, int limit = 500)
    {
        views.RemoveAll(entry => string.Equals(entry.Path, path, StringComparison.OrdinalIgnoreCase));
        views.Insert(0, new FolderViewEntry { Path = path, Tag = tag, UpdatedAt = updatedAt });
        if (views.Count > limit) views.RemoveRange(limit, views.Count - limit);
    }
}
