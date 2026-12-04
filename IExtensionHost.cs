using System.Windows;

namespace FileTabs;

/// <summary>
/// 4 个工具型扩展页面依赖的宿主契约。页面只读一次打开时的快照，
/// 并可通过实时回调请求主窗口打开新路径 / 刷新当前目录。
/// 旧 ExtensionsWindow 与新 ExtensionHostWindow 都实现它，
/// 因此页面本身不需要知道承载形态。
/// </summary>
public interface IExtensionHost
{
    /// <summary>打开时的宿主快照（当前目录 + 选中项），取自 FocusedTab。</summary>
    ExtensionsContext Context { get; }

    /// <summary>目录模板的默认保存位置。</summary>
    string? InitialFolder { get; }

    /// <summary>MessageBox 等对话框的父窗口（可为 null）。</summary>
    Window? OwnerWindow { get; }

    /// <summary>宿主关闭时触发；页面据此取消后台扫描。</summary>
    event EventHandler? Closed;

    /// <summary>页面请求打开一个新路径（例如刚生成的目录）。</summary>
    event EventHandler<string>? OpenPathRequested;

    /// <summary>请求宿主异步打开一个路径。</summary>
    void RequestOpenPath(string path);

    /// <summary>请求宿主刷新当前焦点目录。</summary>
    void RequestRefresh();

    /// <summary>关闭当前插件窗口。</summary>
    void CloseHost();
}
