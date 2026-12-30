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
/// 书签栏领域：书签集合的加载、增删、拖动排序、右键菜单，以及和工具栏文件
/// 重命名共用的那个重命名弹窗。运行时集合与 bookmarks.json 只由这里读写。
/// 打开书签本身是导航或开标签，交给窗口上对应的领域对象完成。
/// </summary>
internal sealed class BookmarkController
{
    private readonly MainWindow _window;

    // 构造函数运行在窗口的 InitializeComponent 之前（XAML 加载期间就可能
    // 触发事件胶水），所以这里只订阅自己的集合事件，不碰任何控件。
    internal BookmarkController(MainWindow window)
    {
        _window = window;
        _bookmarks.CollectionChanged += (_, _) =>
        {
            _window.BookmarkEmptyHint.Visibility =
                _bookmarks.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            RefreshCurrent();
        };
    }

    private string _currentPath = string.Empty;

    /// <summary>标出指向当前目录的书签。</summary>
    internal void MarkCurrent(string path)
    {
        if (string.Equals(_currentPath, path, StringComparison.OrdinalIgnoreCase)) return;
        _currentPath = path;
        RefreshCurrent();
    }

    private void RefreshCurrent()
    {
        foreach (var bookmark in _bookmarks)
        {
            bookmark.IsCurrent = _currentPath.Length > 0
                && BreadcrumbCollapse.IsSameFolder(bookmark.Path ?? string.Empty, _currentPath);
        }
    }

    /// <summary>书签运行时集合；窗口与其它领域只读它，增删一律走这里。</summary>
    internal ObservableCollection<Bookmark> Items => _bookmarks;

    // 拖动排序期间的锚点。书签与标签的拖动互斥，各自持有自己的起点。
    private System.Windows.Point _dragStart;

    private readonly ObservableCollection<Bookmark> _bookmarks = new();
    private Bookmark? _renameTarget;
    private Bookmark? _dragBookmark;
    private bool _isDraggingBookmark;

    // ---------- bookmarks ----------

    internal void LoadBookmarks()
    {
        foreach (var b in AppStorage.LoadBookmarks()) _bookmarks.Add(b);

        if (_bookmarks.Count == 0 && Import360.Has360Data)
        {
            var imported = Import360.ImportBookmarks();
            if (imported.Count > 0)
            {
                foreach (var b in imported) _bookmarks.Add(b);
                SaveBookmarks();
            }
        }
    }

    private void SaveBookmarks()
        => AppStorage.SaveBookmarksAsync(_bookmarks.Select(b => new Bookmark
        {
            Name = b.Name,
            Path = b.Path,
            IsFolder = b.IsFolder,
        }).ToList());

    private async void AddBookmarkFromPath(string path)
    {
        var normalized = path.TrimEnd(Path.DirectorySeparatorChar);
        if (_bookmarks.Any(b =>
                string.Equals(b.Path.TrimEnd(Path.DirectorySeparatorChar), normalized,
                    StringComparison.OrdinalIgnoreCase)))
        {
            return;
        }
        var name = Path.GetFileName(normalized);
        if (string.IsNullOrEmpty(name)) name = path;
        // 先按文件夹加入，避免拖放被 Directory.Exists 卡住；类型随后台探测补上。
        var bookmark = new Bookmark { Name = name, Path = path, IsFolder = true };
        _bookmarks.Add(bookmark);
        SaveBookmarks();
        var isFolder = await BackgroundPathProbe.DirectoryExistsAsync(path);
        if (!_bookmarks.Contains(bookmark)) return;
        if (bookmark.IsFolder == isFolder) return;
        bookmark.IsFolder = isFolder;
        var index = _bookmarks.IndexOf(bookmark);
        if (index >= 0) _bookmarks[index] = bookmark;
        SaveBookmarks();
    }

    /// <summary>把标签当前所在的文件夹加入书签，返回新增数量。已存在的跳过。</summary>
    internal int AddBookmarksFor(IEnumerable<BrowserTab> tabs)
    {
        var added = 0;
        foreach (var tab in tabs)
        {
            var path = tab.CurrentPath;
            if (string.IsNullOrWhiteSpace(path)) continue;
            if (_bookmarks.Any(b => BreadcrumbCollapse.IsSameFolder(b.Path ?? string.Empty, path))) continue;
            var name = AddressOmniboxController.ShellFallbackNames.TryGetValue(path, out var known)
                ? known
                : tab.Title;
            if (string.IsNullOrWhiteSpace(name)) name = path;
            _bookmarks.Add(new Bookmark { Name = name, Path = path, IsFolder = true });
            added++;
        }
        if (added > 0) SaveBookmarks();
        return added;
    }

    /// <summary>有这个文件夹的书签就移除，没有就添加；返回操作后是否已收藏。</summary>
    internal bool ToggleBookmark(string path, string name)
    {
        var existing = _bookmarks.Where(b => BreadcrumbCollapse.IsSameFolder(b.Path ?? string.Empty, path)).ToList();
        foreach (var bookmark in existing) _bookmarks.Remove(bookmark);
        if (existing.Count == 0)
        {
            _bookmarks.Add(new Bookmark
            {
                Name = string.IsNullOrWhiteSpace(name) ? path : name,
                Path = path,
                IsFolder = true,
            });
        }
        SaveBookmarks();
        return existing.Count == 0;
    }

    internal void BookmarkBar_DragOver(object sender, DragEventArgs e)
    {
        e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop)
            ? DragDropEffects.Link
            : DragDropEffects.None;
        e.Handled = true;
    }

    internal void BookmarkBar_Drop(object sender, DragEventArgs e)
    {
        if (e.Data.GetData(DataFormats.FileDrop) is string[] files)
        {
            foreach (var f in files) AddBookmarkFromPath(f);
        }
    }

    internal void Bookmark_MouseDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: Bookmark bookmark }) return;
        if (e.ChangedButton == MouseButton.Left)
        {
            _dragBookmark = bookmark;
            _dragStart = e.GetPosition(_window);
            _isDraggingBookmark = false;
            Mouse.Capture(_window.BookmarkStrip);
        }

        if (e.ChangedButton == MouseButton.Middle || Keyboard.Modifiers == ModifierKeys.Control)
        {
            _window.TabStripController.AddTab(bookmark.Path);
            e.Handled = true;
        }
    }

    internal void BookmarkStrip_PreviewMouseMove(object sender, System.Windows.Input.MouseEventArgs e)
    {
        if (_dragBookmark is null || e.LeftButton != MouseButtonState.Pressed) return;
        var delta = e.GetPosition(_window).X - _dragStart.X;
        if (!_isDraggingBookmark)
        {
            if (Math.Abs(delta) < SystemParameters.MinimumHorizontalDragDistance) return;
            _isDraggingBookmark = true;
        }

        var from = _bookmarks.IndexOf(_dragBookmark);
        if (from < 0) return;
        var bookmarkWidth = 100d;
        if (_window.BookmarkStrip.ItemContainerGenerator.ContainerFromItem(_dragBookmark) is FrameworkElement container)
            bookmarkWidth = Math.Max(30, container.ActualWidth + 2);
        var target = from + (int)Math.Floor(delta / bookmarkWidth);
        target = Math.Max(0, Math.Min(_bookmarks.Count - 1, target));
        if (target == from) return;

        _bookmarks.Move(from, target);
        _dragStart = e.GetPosition(_window);
    }

    internal void BookmarkStrip_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (_dragBookmark is null) return;
        var wasDragging = _isDraggingBookmark;
        var bookmark = _dragBookmark;
        _dragBookmark = null;
        _isDraggingBookmark = false;
        _window.BookmarkStrip.ReleaseMouseCapture();
        if (wasDragging)
        {
            SaveBookmarks();
        }
        else
        {
            _window.AddressOmniboxController.NavigateActive(bookmark.Path);
        }
    }

    private static Bookmark? MenuBookmark(object sender)
        => (sender as FrameworkElement)?.DataContext as Bookmark;

    internal void BookmarkOpen_Click(object sender, RoutedEventArgs e)
    {
        if (MenuBookmark(sender) is { } b) _window.AddressOmniboxController.NavigateActive(b.Path);
    }

    internal void BookmarkOpenNewTab_Click(object sender, RoutedEventArgs e)
    {
        if (MenuBookmark(sender) is { } b) _window.TabStripController.AddTab(b.Path);
    }

    internal async void BookmarkOpenContaining_Click(object sender, RoutedEventArgs e)
    {
        if (MenuBookmark(sender) is not { } b) return;
        var directory = await BackgroundPathProbe.DirectoryExistsAsync(b.Path)
            ? b.Path
            : Path.GetDirectoryName(b.Path);
        if (!string.IsNullOrEmpty(directory)) _window.AddressOmniboxController.NavigateActive(directory);
    }

    /// <summary>移除一个书签，返回把它放回原位置的操作。</summary>
    internal Action RemoveBookmark(Bookmark bookmark)
    {
        var index = _bookmarks.IndexOf(bookmark);
        if (index < 0) return () => { };
        _bookmarks.RemoveAt(index);
        SaveBookmarks();
        return () =>
        {
            if (_bookmarks.Any(b => BreadcrumbCollapse.IsSameFolder(b.Path ?? string.Empty, bookmark.Path))) return;
            _bookmarks.Insert(Math.Min(index, _bookmarks.Count), bookmark);
            SaveBookmarks();
        };
    }

    internal void BookmarkRename_Click(object sender, RoutedEventArgs e)
    {
        if (MenuBookmark(sender) is { } b) BeginRename(b);
    }

    internal void BeginRename(Bookmark b)
    {
        // 书签重命名必须走书签分支；清掉可能残留的工具栏文件重命名目标，
        // 否则 CommitRename 会把书签名字当成文件名去改文件。
        _window.FileCommandCoordinator.ShellRenameTarget = null;
        _renameTarget = b;
        _window.RenameBox.Text = b.Name;
        // The toolbar file rename switches the popup to Bottom placement on
        // the button; reset so the bookmark rename still follows the mouse.
        _window.RenamePopup.PlacementTarget = null;
        _window.RenamePopup.Placement = System.Windows.Controls.Primitives.PlacementMode.Mouse;
        _window.RenamePopup.IsOpen = true;
        _window.Dispatcher.BeginInvoke(new Action(() =>
        {
            _window.RenameBox.Focus();
            _window.RenameBox.SelectAll();
        }), DispatcherPriority.Input);
    }

    internal void BookmarkDelete_Click(object sender, RoutedEventArgs e)
    {
        if (MenuBookmark(sender) is not { } b) return;
        _bookmarks.Remove(b);
        SaveBookmarks();
    }

    internal void RenameOk_Click(object sender, RoutedEventArgs e) => CommitRename();

    /// <summary>
    /// 重命名弹窗被点空白处等轻关闭（StaysOpen=False）时不会走取消/确认
    /// 处理函数；不清掉目标状态的话，下一次书签重命名会误改上次的文件。
    /// </summary>
    internal void OnRenamePopupClosed()
    {
        _renameTarget = null;
        _window.FileCommandCoordinator.ShellRenameTarget = null;
    }

    internal void RenameCancel_Click(object sender, RoutedEventArgs e)
    {
        _window.RenamePopup.IsOpen = false;
        _renameTarget = null;
        _window.FileCommandCoordinator.ShellRenameTarget = null;
    }

    internal void RenameBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) CommitRename();
        else if (e.Key == Key.Escape)
        {
            _window.RenamePopup.IsOpen = false;
            _renameTarget = null;
            _window.FileCommandCoordinator.ShellRenameTarget = null;
        }
    }

    private async void CommitRename()
    {
        var name = _window.RenameBox.Text.Trim();
        if (_window.FileCommandCoordinator.ShellRenameTarget is { } shellPath && name.Length > 0)
        {
            // 先收起输入框并清掉目标，等待期间再按回车不会重复提交。
            _window.FileCommandCoordinator.ShellRenameTarget = null;
            _renameTarget = null;
            _window.RenamePopup.IsOpen = false;
            if (!string.Equals(name, Path.GetFileName(shellPath), StringComparison.Ordinal))
            {
                await _window.FileCommandCoordinator.RunShellOperationAsync(
                    () => ShellFileOperations.RenameAsync(shellPath, name),
                    "重命名失败",
                    Path.GetDirectoryName(shellPath));
                if (_window.IsClosing) return;
                _window.FileCommandCoordinator.RefreshFocused();
            }
            _window.FileCommandCoordinator.FocusFocusedShellView();
            return;
        }
        else if (_renameTarget is { } b && name.Length > 0)
        {
            b.Name = name;
            SaveBookmarks();
            // Force the item template to re-read Name. 期间书签可能已被删除，
            // 越界会抛 ArgumentOutOfRangeException 让整个重命名崩溃。
            var index = _bookmarks.IndexOf(b);
            if (index >= 0) _bookmarks[index] = b;
        }
        var wasShellRename = _window.FileCommandCoordinator.ShellRenameTarget is not null;
        _window.RenamePopup.IsOpen = false;
        _renameTarget = null;
        _window.FileCommandCoordinator.ShellRenameTarget = null;
        if (wasShellRename) _window.FileCommandCoordinator.FocusFocusedShellView();
    }

    /// <summary>把"显示书签栏"设置套到控件上；启动套用外观时调用。</summary>
    internal void ApplyBookmarkBarVisibility(bool visible)
        => _window.ChromeLayout.SetBookmarkBarVisible(visible);

    internal void ShowBookmarkBar_Changed(object sender, RoutedEventArgs e)
    {
        if (!_window.IsLoaded || _window.IsApplyingAppearanceSettings) return;
        var visible = _window.ShowBookmarkBarMenuItem.IsChecked;
        _window.ChromeLayout.SetBookmarkBarVisible(visible);
        AppSettings.Current.ShowBookmarkBar = visible;
        AppStorage.SaveSettings(AppSettings.Current);
        // 双栏两栏都在显示时书签栏被临时隐藏；菜单勾选照常记录用户选择，
        // 是否真正显示由覆盖规则决定（退出双栏时才显示出来）。
        _window.DualPaneController.SyncWindowOverrides();
    }
}

