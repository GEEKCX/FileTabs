using System.Windows;

namespace FileTabs;

public enum ExtensionFeedbackKind
{
    Info,
    Success,
    Error,
}

/// <summary>
/// 工具型扩展页面依赖的宿主契约。页面读打开时的快照，
/// 并可通过实时回调请求主窗口打开路径、刷新目录或预览文件。
/// </summary>
public interface IExtensionHost
{
    /// <summary>宿主快照（当前目录 + 选中项），取自 FocusedTab。用户点「切换」后更新。</summary>
    ExtensionsContext Context { get; }

    /// <summary>目录模板的默认保存位置。</summary>
    string? InitialFolder { get; }

    /// <summary>对话框的父窗口（可为 null）。</summary>
    Window? OwnerWindow { get; }

    /// <summary>宿主关闭时触发；页面据此取消后台扫描。</summary>
    event EventHandler? Closed;

    /// <summary>页面请求打开一个新路径（例如刚生成的目录）。</summary>
    event EventHandler<string>? OpenPathRequested;

    /// <summary>请求宿主异步打开一个路径。</summary>
    void RequestOpenPath(string path);

    /// <summary>请求宿主刷新快照里的目录。</summary>
    void RequestRefresh();

    /// <summary>刷新正显示这些目录的所有标签和窗格。</summary>
    void RequestRefresh(IEnumerable<string> folders);

    /// <summary>在主窗口里定位并选中一个项目。</summary>
    void RequestReveal(string path);

    /// <summary>预览一个文件，不要求启用快速预览扩展。</summary>
    void RequestPreview(string path);

    /// <summary>关闭由本窗口打开的预览，释放被占用的文件。</summary>
    void ClosePreview();

    /// <summary>关闭当前插件窗口。</summary>
    void CloseHost();

    /// <summary>在顶部目标栏写明正在处理的目录和补充说明。</summary>
    void SetTarget(string? folder, string? detail = null);

    /// <summary>在窗口底部显示结果提示，可带一个操作。</summary>
    void ShowFeedback(string message, ExtensionFeedbackKind kind = ExtensionFeedbackKind.Info,
        string? actionLabel = null, Action? action = null);

    void ClearFeedback();

    /// <summary>在主窗口状态栏显示提示，窗口关闭后仍可见。</summary>
    void ShowStatus(string message, string? actionLabel = null, Action? action = null);

    string GetOption(string key, string fallback);
    bool GetOption(string key, bool fallback);
    int GetOption(string key, int fallback, int min, int max);

    /// <summary>记住一个选项，窗口关闭时统一落盘。</summary>
    void SetOption(string key, object value);
}

/// <summary>扩展页面接入统一外框的约定，全部可选。</summary>
public interface IExtensionPage
{
    /// <summary>页面自己铺满窗口；否则由外框加边距。</summary>
    bool EdgeToEdge => false;

    /// <summary>目标是否取决于选中项。决定「切换」比较的是选中项还是目录。</summary>
    bool FollowsSelection => false;

    /// <summary>是否在目标栏提供「更改」按钮。</summary>
    bool CanChooseFolder => false;

    void ChooseFolder() { }

    /// <summary>正在写入文件时不允许切换目标或关闭窗口。</summary>
    bool IsBusy => false;

    void ApplyContext(ExtensionsContext context) { }

    /// <summary>Ctrl+Enter。</summary>
    void ExecutePrimary() { }

    /// <summary>Esc。返回 true 表示页面自己处理了（例如退出确认状态）。</summary>
    bool HandleEscape() => false;

    void SaveOptions() { }
}
