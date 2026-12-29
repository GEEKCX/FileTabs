using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.IO.Enumeration;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shell;
using System.Windows.Threading;
using System.Diagnostics;
using Microsoft.WindowsAPICodePack.Controls;
using Microsoft.WindowsAPICodePack.Shell;
// WinForms (UseWindowsForms) and WPF both define these names; WPF wins here.
using DataFormats = System.Windows.DataFormats;
using DragDropEffects = System.Windows.DragDropEffects;
using DragEventArgs = System.Windows.DragEventArgs;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;
using MessageBox = System.Windows.MessageBox;
using Point = System.Windows.Point;
using Button = System.Windows.Controls.Button;
using MenuItem = System.Windows.Controls.MenuItem;
using TextBlock = System.Windows.Controls.TextBlock;
using StackPanel = System.Windows.Controls.StackPanel;
using Clipboard = System.Windows.Clipboard;
using ContextMenu = System.Windows.Controls.ContextMenu;
using MessageBoxButton = System.Windows.MessageBoxButton;
using MessageBoxResult = System.Windows.MessageBoxResult;
using Wpf.Ui.Controls;

namespace FileTabs;

/// <summary>
/// 跨标签拖放的纯判定逻辑：effect 跟随修饰键、可落目标判定、标签矩形命中。
/// 与窗口和 OLE 细节解耦，单测直接覆盖。
/// </summary>
public static class TabDropLogic
{
    // 与 OLE 的 DROPEFFECT_* 同值；WPF 的 DragDropEffects 枚举也是同一组数值。
    public const uint DropEffectNone = 0;
    public const uint DropEffectCopy = 1;
    public const uint DropEffectMove = 2;

    /// <summary>
    /// 拖放语义跟随修饰键：无修饰键与 Shift 都是移动，Ctrl 是复制，
    /// 与资源管理器的默认口径一致。
    /// </summary>
    public static uint DropEffectFor(bool ctrl, bool shift)
        => ctrl ? DropEffectCopy : DropEffectMove;

    /// <summary>
    /// 虚拟文件夹（"此电脑"等，路径以 :: 开头）与空路径都不是真实目录，
    /// 文件没法落进去，一律拒绝。
    /// </summary>
    public static bool IsDroppableTarget(string? path)
        => !string.IsNullOrWhiteSpace(path) && !path.StartsWith("::", StringComparison.Ordinal);

    /// <summary>
    /// 标签矩形命中测试：返回命中的索引，全部未命中返回 -1。
    /// 相邻标签矩形有重叠时先声明的（左侧）标签胜出。
    /// </summary>
    public static int HitTestTabIndex(IReadOnlyList<Rect> tabRects, Point p)
    {
        for (var i = 0; i < tabRects.Count; i++)
        {
            if (tabRects[i].Contains(p)) return i;
        }
        return -1;
    }
}

/// <summary>
/// 跨标签文件拖放：原生 shell 视图自己发起的拖放 WPF 看不到，接入点是标签栏
/// 上的 OLE 放置目标。悬停只高亮并回送移动/复制效果，真正的文件操作延迟到
/// Dispatcher 上执行（放置回调仍在 OLE 拖放循环内）。
/// </summary>
internal sealed class TabDropCoordinator
{
    private readonly MainWindow _window;

    // 只读别名：拖放源是当时的焦点窗格，目标是标签条里的某个标签。
    private ObservableCollection<BrowserTab> _tabs => _window.TabStripController.Tabs;
    private BrowserTab? FocusedTab => _window.DualPaneController.FocusedTab;

    internal TabDropCoordinator(MainWindow window) => _window = window;

    // ---------- 跨标签页拖放 ----------

    // 标签项左右各 8px 是负边距造型的重叠/留白区（见标签模板 TabRoot 的
    // Margin="-8,6,-8,0"），命中区按可见标签体计算：左右各收缩 8px。
    private const double TabHitInset = 8;

    // 拖放会话内只解析一次的源信息：DragOver 随每次鼠标移动回调，
    // 反复读 data object 是纯浪费。
    private bool _tabDropHasFiles;
    private string? _tabDropSourceDir;

    /// <summary>
    /// shell 视图自己发起的拖放 WPF 完全看不到，唯一接入点是窗口 HWND 上的
    /// OLE drop target。这个注册位被 WPF 自己占着（书签栏 AllowDrop 依赖它，
    /// 也不能抢），所以直接给 TabBar 开 AllowDrop：OLE 从光标下的窗口沿父链
    /// 向上找第一个注册目标——悬停在 shell 视图上时命中的是 shell 自己注册的
    /// 子窗口目标，只有悬停在标签栏这类纯 WPF 区域时才轮到 WPF 注册的窗口级
    /// 目标并路由到 TabBar，两边互不打架。
    /// </summary>
    internal void TabBar_DragEnter(object sender, DragEventArgs e)
    {
        // 源目录取第一个拖拽文件的所在目录，用于"拖回自己"的早退判断。
        try
        {
            var files = e.Data.GetData(DataFormats.FileDrop) as string[];
            _tabDropHasFiles = files is { Length: > 0 };
            _tabDropSourceDir = _tabDropHasFiles ? Path.GetDirectoryName(files![0]) : null;
        }
        catch
        {
            // data object 读取失败按非文件拖放处理，不能把异常抛回 OLE 循环。
            _tabDropHasFiles = false;
            _tabDropSourceDir = null;
        }
        UpdateTabDropHover(e);
    }

    internal void TabBar_DragOver(object sender, DragEventArgs e) => UpdateTabDropHover(e);

    internal void TabBar_DragLeave(object sender, DragEventArgs e) => ClearTabDropHints();

    internal void TabBar_Drop(object sender, DragEventArgs e)
    {
        var index = FindTabDropIndex(e.GetPosition(_window.TabStrip));
        ClearTabDropHints();
        if (index < 0 || index >= _tabs.Count) return;
        var target = _tabs[index];
        if (!TabDropLogic.IsDroppableTarget(target.CurrentPath)) return;
        string[] paths;
        try
        {
            paths = e.Data.GetData(DataFormats.FileDrop) as string[] ?? Array.Empty<string>();
        }
        catch
        {
            return;
        }
        if (paths.Length == 0) return;
        var copy = TabDropLogic.DropEffectFor(
            e.KeyStates.HasFlag(DragDropKeyStates.ControlKey),
            e.KeyStates.HasFlag(DragDropKeyStates.ShiftKey)) == TabDropLogic.DropEffectCopy;
        e.Effects = copy ? DragDropEffects.Copy : DragDropEffects.Move;
        e.Handled = true;
        var source = FocusedTab;
        var captured = paths.ToList();
        // Drop 回调仍在 OLE 拖放循环内：文件操作可能弹覆盖确认框、耗时较长，
        // 一律延后到 Dispatcher 执行，模态等待会把整个拖放流程卡死。
        _ = _window.Dispatcher.InvokeAsync(() => ExecuteTabDropAsync(captured, source, index, copy));
    }

    /// <summary>
    /// 拖放悬停：命中标签时设置提示文字并回送移动/复制效果；未命中、非文件
    /// 拖拽、拖回源目录或目标是虚拟文件夹时一律 None 且不高亮。悬停只高亮，
    /// 不切换标签。Ctrl 按下/松开时 OLE 持续回调 DragOver，提示随之实时切换。
    /// </summary>
    private void UpdateTabDropHover(DragEventArgs e)
    {
        if (!_tabDropHasFiles)
        {
            ClearTabDropHints();
            e.Effects = DragDropEffects.None;
            e.Handled = true;
            return;
        }
        var index = FindTabDropIndex(e.GetPosition(_window.TabStrip));
        var tab = index >= 0 && index < _tabs.Count ? _tabs[index] : null;
        if (tab is null
            || !TabDropLogic.IsDroppableTarget(tab.CurrentPath)
            || ShellFileOperations.IsSamePath(tab.CurrentPath, _tabDropSourceDir))
        {
            ClearTabDropHints();
            e.Effects = DragDropEffects.None;
            e.Handled = true;
            return;
        }
        var ctrl = e.KeyStates.HasFlag(DragDropKeyStates.ControlKey);
        e.Effects = TabDropLogic.DropEffectFor(ctrl, e.KeyStates.HasFlag(DragDropKeyStates.ShiftKey))
                == TabDropLogic.DropEffectCopy
            ? DragDropEffects.Copy
            : DragDropEffects.Move;
        e.Handled = true;
        SetTabDropHint(index, ctrl ? $"复制到 {tab.Title}" : $"移动到 {tab.Title}");
        ClearOtherTabHints(index);
    }

    /// <summary>
    /// 把拖放点换算成标签索引。矩形取自 ItemContainerGenerator 并收缩掉
    /// 负边距溢出的 8px，让命中区对齐可见标签体。
    /// </summary>
    private int FindTabDropIndex(Point p)
    {
        try
        {
            var rects = new List<Rect>(_tabs.Count);
            for (var i = 0; i < _tabs.Count; i++)
            {
                if (_window.TabStrip.ItemContainerGenerator.ContainerFromIndex(i) is FrameworkElement container)
                {
                    var bounds = container.TransformToAncestor(_window.TabStrip)
                        .TransformBounds(new Rect(container.RenderSize));
                    rects.Add(new Rect(
                        bounds.X + TabHitInset,
                        bounds.Y,
                        Math.Max(0, bounds.Width - 2 * TabHitInset),
                        bounds.Height));
                }
                else
                {
                    // 容器还没生成的标签（极端布局时机）当作不可命中。
                    rects.Add(Rect.Empty);
                }
            }
            return TabDropLogic.HitTestTabIndex(rects, p);
        }
        catch
        {
            // 布局未就绪时宁可视为未命中，也不能把异常抛回 OLE 拖放循环。
            return -1;
        }
    }

    private void SetTabDropHint(int index, string? hint)
    {
        if ((uint)index >= (uint)_tabs.Count) return;
        var tab = _tabs[index];
        if (tab.DropTargetHint == hint) return;
        tab.DropTargetHint = hint;
    }

    /// <summary>清掉指定标签以外的所有悬停提示：跨标签移动时旧提示要立刻熄灭。</summary>
    private void ClearOtherTabHints(int exceptIndex)
    {
        for (var i = 0; i < _tabs.Count; i++)
        {
            if (i != exceptIndex) SetTabDropHint(i, null);
        }
    }

    private void ClearTabDropHints()
    {
        for (var i = 0; i < _tabs.Count; i++)
        {
            SetTabDropHint(i, null);
        }
    }

    /// <summary>
    /// 执行跨标签拖放的实际文件操作（在 Dispatcher 上运行）。已在目标目录
    /// 里的文件剔除：把文件"移动回它所在目录"是无意义操作，资源管理器同样
    /// 忽略，但不能让这批文件连累同拖的其它文件。
    /// </summary>
    private bool _tabDropInProgress;

    private async Task ExecuteTabDropAsync(List<string> paths, BrowserTab? sourceTab, int targetIndex, bool copy)
    {
        if (_tabDropInProgress) return;
        if ((uint)targetIndex >= (uint)_tabs.Count) return;
        var target = _tabs[targetIndex];
        var dest = target.CurrentPath;
        if (!TabDropLogic.IsDroppableTarget(dest)) return;
        var pending = paths
            .Where(p => !ShellFileOperations.IsSamePath(Path.GetDirectoryName(p), dest))
            .ToList();
        if (pending.Count == 0) return;
        _tabDropInProgress = true;
        try
        {
            await _window.FileCommandCoordinator.RunShellOperationAsync(
                copy ? () => ShellFileOperations.CopyAsync(pending, dest)
                     : () => ShellFileOperations.MoveAsync(pending, dest),
                copy ? "复制失败" : "移动失败",
                dest);
        }
        finally
        {
            _tabDropInProgress = false;
        }
        if (_window.IsClosing) return;
        // 刷新源与目标两个视图：源按拖起时的焦点窗格记录（副窗格不在 _tabs，
        // FocusedTab 照样拿得到），目标按命中的标签；沿用 RefreshActive 的
        // "重新导航当前位置"做法而不是 Navigate。
        if (sourceTab is { CurrentLocation: { } sourceLocation })
        {
            MainWindow.RefreshTab(sourceTab, sourceLocation);
        }
        if (target.CurrentLocation is { } targetLocation)
        {
            MainWindow.RefreshTab(target, targetLocation);
        }
    }
}

