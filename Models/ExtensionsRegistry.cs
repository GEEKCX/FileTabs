using System.Windows;

namespace FileTabs;

/// <summary>扩展的承载形态：独立小窗 / 锚定浮层 / 专属窗口（Custom）。</summary>
public enum ExtensionPresentation
{
    Window,
    Popup,
    Custom,
}

/// <summary>
/// 扩展开关中心与工具栏共用的功能元数据。
/// Id 决定持久化键与单实例键；CreateContent 仅 Window 形态使用。
/// </summary>
public sealed record ExtensionFeature(
    string Id,
    string Title,
    string Description,
    LucideIconKind Icon,
    ExtensionPresentation Presentation,
    Func<IExtensionHost, FrameworkElement>? CreateContent = null,
    bool IsModal = false,
    double DefaultWidth = 640,
    double DefaultHeight = 520,
    double MinWidth = 480,
    double MinHeight = 380,
    bool DockToSide = false);

/// <summary>
/// 打开扩展时的宿主快照。页面只依赖这份数据，不再各自向宿主加专用属性。
/// </summary>
public sealed class ExtensionsContext
{
    /// <summary>当前标签所在目录；特殊位置（此电脑等）为 null。</summary>
    public string? CurrentFolder { get; init; }

    /// <summary>文件列表里当前选中的项（完整路径，按 shell 选择顺序）。</summary>
    public IReadOnlyList<string> SelectedPaths { get; init; } = Array.Empty<string>();
}

/// <summary>
/// 扩展功能注册表：8 个内置扩展的唯一真源。新增功能时在静态构造里
/// 追加一个 Register 调用即可同时获得开关中心条目、工具栏按钮与
/// 命令面板检索；不引入插件加载系统。
/// 所有内置扩展默认关闭（开关状态在 AppSettings.Extensions 中，缺省即 false）。
/// </summary>
public static class ExtensionsRegistry
{
    private static readonly List<ExtensionFeature> Features = new();

    /// <summary>注册一个扩展功能；Id 重复直接抛异常，便于开发期发现冲突。</summary>
    public static void Register(ExtensionFeature feature)
    {
        if (Features.Any(existing => existing.Id == feature.Id))
        {
            throw new InvalidOperationException($"扩展功能 Id 重复：{feature.Id}");
        }
        Features.Add(feature);
    }

    /// <summary>获取全部已注册功能（按注册顺序）。</summary>
    public static IReadOnlyList<ExtensionFeature> Snapshot() => Features.ToList();

    /// <summary>按 Id 查找；不存在时返回 null。</summary>
    public static ExtensionFeature? Find(string id)
        => Features.FirstOrDefault(feature =>
            string.Equals(feature.Id, id, StringComparison.Ordinal));

    static ExtensionsRegistry()
    {
        Register(new ExtensionFeature(
            "folder-template",
            "目录模板",
            "把重复的目录结构保存成可复用模板。",
            LucideIconKind.FolderTree,
            ExtensionPresentation.Window,
            host => new FolderTemplatePage(host),
            DefaultWidth: 660,
            DefaultHeight: 660,
            MinWidth: 520,
            MinHeight: 560));

        Register(new ExtensionFeature(
            "batch-rename",
            "批量重命名",
            "替换、加前后缀或按格式批量改名，执行前预览冲突。",
            LucideIconKind.ReplaceAll,
            ExtensionPresentation.Window,
            host => new BatchRenamePage(host),
            DefaultWidth: 920,
            DefaultHeight: 600,
            MinWidth: 720,
            MinHeight: 460));

        Register(new ExtensionFeature(
            "folder-inventory",
            "目录清单",
            "导出目录内容为 CSV、Markdown 或 JSON。",
            LucideIconKind.Table2,
            ExtensionPresentation.Window,
            host => new FolderInventoryPage(host),
            DefaultWidth: 680,
            DefaultHeight: 580,
            MinWidth: 540,
            MinHeight: 420));

        Register(new ExtensionFeature(
            "folder-cleanup",
            "目录清理",
            "找出空文件夹、大文件和长期未改动的文件。",
            LucideIconKind.BrushCleaning,
            ExtensionPresentation.Window,
            host => new DirectoryCleanupPage(host),
            DefaultWidth: 820,
            DefaultHeight: 640,
            MinWidth: 640,
            MinHeight: 480,
            DockToSide: true));

        Register(new ExtensionFeature(
            "nekodrop-send",
            "NekoDrop 互传",
            "启动本机 NekoDrop；有选中项时直接交给它发送。",
            LucideIconKind.Send,
            ExtensionPresentation.Custom));

        // DropPoint / QuickLook 保持各自专属窗口，由 MainWindow 的 Custom 启动器托管。
        Register(new ExtensionFeature(
            "droppoint",
            "DropPoint 拖放中转",
            "跨窗口置顶的拖放中转站，在任何程序里都能按 Shift+CapsLock 唤出。",
            LucideIconKind.Grip,
            ExtensionPresentation.Custom));

        Register(new ExtensionFeature(
            "quick-look",
            "QuickLook 快速预览",
            "优先调用本机 QuickLook 预览（可用空格），未运行时用内置预览。",
            LucideIconKind.Eye,
            ExtensionPresentation.Custom));

        Register(new ExtensionFeature(
            FastTransferLogic.ExtensionId,
            "快速传输",
            "在固态硬盘上并行复制大量文件，加快同盘移动。有重名等情况时仍由系统处理。",
            LucideIconKind.Zap,
            ExtensionPresentation.Custom));
    }
}
