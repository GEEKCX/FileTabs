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
/// 持久化的导航状态：session.json（标签集、激活序号、最近关闭）、
/// 关闭/崩溃前的落盘时序，以及命名工作区的保存、打开与整批套用。
/// 会话与工作区都只描述标签集合，所以和标签条一样按 TabStripController
/// 的运行时集合来构建，自己不持有标签。
/// </summary>
internal sealed class SessionCoordinator
{
    private readonly MainWindow _window;

    // 只读别名：标签集合由标签条持有；这里只读它来构建快照，或在套用
    // 工作区时整批移除（移除的是同一个集合实例）。
    private BrowserTab? _active => _window.TabStripController.Active;
    private ObservableCollection<BrowserTab> _tabs => _window.TabStripController.Tabs;

    internal SessionCoordinator(MainWindow window)
    {
        _window = window;
        // Coalesce rapid save triggers (navigation, tab switch, drag, close).
        _sessionSaveTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(300) };
        _sessionSaveTimer.Tick += (_, _) => SaveCurrentSession();
    }

    /// <summary>最近关闭的标签路径（新的在前）；工具栏菜单据此启用"撤销关闭"。</summary>
    internal List<string> RecentlyClosed => _recentlyClosed;

    // Keeps session.json small; only the most recent entries are reopenable.
    private const int RecentlyClosedLimit = 50;
    private List<string> _recentlyClosed = new();
    private DispatcherTimer? _sessionSaveTimer;

    // ---------- session ----------

    internal void RestoreSession()
    {
        var session = AppStorage.LoadSession();
        _recentlyClosed.Clear();
        if (session is { } loadedSession)
        {
            // The file is newest-first; keep that order so ReopenClosedTab
            // takes the most recently closed one after a restart.
            _recentlyClosed.AddRange(loadedSession.RecentlyClosed
                .Where(p => !string.IsNullOrWhiteSpace(p))
                .Take(RecentlyClosedLimit));
        }

        var paths = session?.Tabs ?? new List<string>();
        // First run: take the tab set from 360 Folder if it has one.
        if (paths.Count == 0) paths = Import360.ImportSessionPaths();

        if (paths.Count == 0)
        {
            _window.TabStripController.AddTab(AppSettings.Current.NewTabPath);
            return;
        }

        // Tabs stay metadata-only until first activation, so the window can
        // render without building shell HWNDs for every restored tab.
        // Titles and pinned flags are parallel to paths; older session files
        // have neither, and empty/missing entries fall back to the path name.
        var titles = session?.Titles;
        var pinnedFlags = session?.Pinned;
        var created = new List<BrowserTab>(paths.Count);
        for (var i = 0; i < paths.Count; i++)
        {
            if (string.IsNullOrWhiteSpace(paths[i])) continue;
            var title = titles is not null && i < titles.Count ? titles[i] : null;
            var tab = _window.TabStripController.CreateTab(paths[i], title);
            if (pinnedFlags is not null && i < pinnedFlags.Count) tab.IsPinned = pinnedFlags[i];
            created.Add(tab);
        }

        if (created.Count == 0)
        {
            _window.TabStripController.AddTab(AppSettings.Current.NewTabPath);
            return;
        }

        var savedActive = session?.ActiveIndex ?? -1;
        var active = savedActive >= 0 && savedActive < created.Count ? created[savedActive] : created[0];
        _window.TabStripController.ActivateTab(active);
    }

    private SessionData BuildSessionData()
    {
        var paths = new List<string>();
        var titles = new List<string>();
        var pinned = new List<bool>();
        var activeIndex = 0;
        for (var i = 0; i < _tabs.Count; i++)
        {
            var path = _tabs[i].SessionPath;
            if (string.IsNullOrEmpty(path)) continue;
            if (ReferenceEquals(_tabs[i], _active)) activeIndex = paths.Count;
            paths.Add(path);
            titles.Add(_tabs[i].SessionTitle);
            pinned.Add(_tabs[i].IsPinned);
        }

        return new SessionData
        {
            Tabs = paths,
            ActiveIndex = activeIndex,
            Pinned = pinned,
            Titles = titles,
        };
    }

    internal void RememberClosedPath(string path)
    {
        _recentlyClosed.RemoveAll(p =>
            string.Equals(p, path, StringComparison.OrdinalIgnoreCase));
        _recentlyClosed.Insert(0, path);
        if (_recentlyClosed.Count > RecentlyClosedLimit)
        {
            _recentlyClosed.RemoveRange(
                RecentlyClosedLimit, _recentlyClosed.Count - RecentlyClosedLimit);
        }
        MarkSessionDirty();
    }

    internal void MarkSessionDirty() => _sessionSaveTimer?.Start();

    private void StopSessionSaveTimer() => _sessionSaveTimer?.Stop();

    internal void SaveCurrentSession(bool synchronous = false)
    {
        StopSessionSaveTimer();
        var data = BuildSessionData();
        data.RecentlyClosed = new List<string>(_recentlyClosed);
        if (synchronous)
        {
            // A queued write may still be in flight; let it land first so the
            // final payload is the newest one on disk.
            AppStorage.WaitForPendingWrites(TimeSpan.FromSeconds(2));
            AppStorage.SaveSession(data);
        }
        else
        {
            AppStorage.SaveSessionAsync(data);
        }
    }

    internal void FlushSessionBeforeClose()
    {
        if (_window.SkipDataSaveOnExit) return;
        SaveSessionBeforeExit();
    }

    private void SaveSessionBeforeExit()
    {
        StopSessionSaveTimer();
        // SaveCurrentSession waits for every queued write, including the
        // throttled history write, so the last navigation still lands before
        // the process exits.
        _window.NavigationHistory.FlushHistoryIfPending();
        _window.FlushFolderViewSave();
        SaveCurrentSession(synchronous: true);
    }

    /// <summary>
    /// Called from the global UI-exception handler before the recovery dialog.
    /// A crash may leave the tab collection half-updated, so failures here are
    /// logged and never allowed to replace the original exception.
    /// </summary>
    public void FlushSessionForCrash()
    {
        if (_window.SkipDataSaveOnExit) return;
        _window.SkipDataSaveOnExit = true;
        try
        {
            SaveSessionBeforeExit();
        }
        catch (Exception ex)
        {
            AppStorage.LogCrash("Failed to flush session before crash", ex);
        }
    }

    /// <summary>
    /// Called after restored data has been written and before the app restarts.
    /// The normal close path would otherwise overwrite session.json and
    /// settings.json with the pre-restore in-memory state.
    /// </summary>
    public void PrepareForDataRestore()
    {
        _window.SkipDataSaveOnExit = true;
        // 文件夹视图定时器、启动更新检查等设置写入者也在嵌套消息循环
        // 期间运行；不一起暂停的话会把刚恢复的 settings.json 覆盖回去。
        _window.StopFolderViewSaveTimer();
        AppStorage.SuspendSettingsWrites(true);
        StopSessionSaveTimer();
        _window.NavigationHistory.StopHistorySaveTimer();
        AppStorage.WaitForPendingWrites(TimeSpan.FromSeconds(2));
    }

    /// <summary>The user cancelled or the restore failed; resume normal saves.</summary>
    public void ResumeDataSavingAfterRestoreCancel()
    {
        AppStorage.SuspendSettingsWrites(false);
        _window.SkipDataSaveOnExit = false;
        MarkSessionDirty();
    }

    internal void ReopenClosedTab()
    {
        if (_recentlyClosed.Count == 0) return;

        var path = _recentlyClosed[0];
        _recentlyClosed.RemoveAt(0);
        _window.TabStripController.AddTab(path);
        MarkSessionDirty();
    }

    internal void ReopenClosedTab_Click(object sender, RoutedEventArgs e) => ReopenClosedTab();

    // ---------- workspaces ----------

    internal void SaveWorkspace_Click(object sender, RoutedEventArgs e)
    {
        var popup = new Window
        {
            Title = "保存工作区",
            Owner = _window,
            Width = 320,
            Height = 150,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            ShowInTaskbar = false,
            ResizeMode = ResizeMode.NoResize,
        };
        var input = new System.Windows.Controls.TextBox
        {
            Margin = new Thickness(12),
            VerticalContentAlignment = VerticalAlignment.Center,
        };
        var ok = new Button { Content = "保存", Width = 72, Height = 28, IsDefault = true };
        var cancel = new Button { Content = "取消", Width = 72, Height = 28, IsCancel = true, Margin = new Thickness(6, 0, 0, 0) };
        ok.Click += (_, _) =>
        {
            if (string.IsNullOrWhiteSpace(input.Text))
            {
                MessageBox.Show(popup, "请输入工作区名称。", "FileTabs",
                    MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            popup.DialogResult = true;
        };
        var buttons = new StackPanel
        {
            Orientation = System.Windows.Controls.Orientation.Horizontal,
            HorizontalAlignment = System.Windows.HorizontalAlignment.Right,
            Children = { ok, cancel },
        };
        popup.Content = new StackPanel { Children = { input, buttons } };
        input.Focus();

        if (popup.ShowDialog() != true) return;
        var name = input.Text.Trim();

        var session = BuildSessionData();
        if (session.Tabs.Count == 0)
        {
            MessageBox.Show(_window, "当前没有可保存的标签页。", "FileTabs",
                MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        var workspaces = AppStorage.LoadWorkspaces();
        var existing = workspaces.FirstOrDefault(w => string.Equals(w.Name, name, StringComparison.Ordinal));
        if (existing != null)
        {
            var overwrite = MessageBox.Show(_window, $"工作区「{name}」已存在，覆盖？", "FileTabs",
                MessageBoxButton.YesNo, MessageBoxImage.Question);
            if (overwrite != MessageBoxResult.Yes) return;
            existing.Tabs = session.Tabs;
            existing.ActiveIndex = session.ActiveIndex;
            existing.LastUsedAt = DateTime.Now;
        }
        else
        {
            workspaces.Add(new Workspace
            {
                Name = name,
                Tabs = session.Tabs,
                ActiveIndex = session.ActiveIndex,
                LastUsedAt = DateTime.Now,
            });
        }

        AppStorage.SaveWorkspaces(workspaces);
    }

    internal void OpenWorkspace_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new WorkspaceWindow(_window);
        if (dialog.ShowDialog() != true) return;

        var match = AppStorage.LoadWorkspaces()
            .FirstOrDefault(w => string.Equals(w.Name, dialog.SelectedWorkspaceName, StringComparison.Ordinal));
        if (match is null)
        {
            MessageBox.Show(_window, "工作区不存在，可能已被删除。", "FileTabs",
                MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        ApplyWorkspace(match);
    }

    /// <summary>命令面板按名称切换工作区；工作区已被删除时静默忽略。</summary>
    internal void OpenNamedWorkspace(string name)
    {
        var match = AppStorage.LoadWorkspaces()
            .FirstOrDefault(w => string.Equals(w.Name, name, StringComparison.Ordinal));
        if (match is not null) ApplyWorkspace(match);
    }

    /// <summary>
    /// 把当前打开的标签整体替换成工作区的标签组。对话框入口与命令面板
    /// 入口共用这一份实现，避免两套"切换工作区"行为逐渐漂移。
    /// </summary>
    private void ApplyWorkspace(Workspace match)
    {
        // Close all current tabs manually instead of via CloseTab: the last
        // CloseTab call would close the window, and we must not push closed
        // paths into "recently closed" during a workspace switch.
        _recentlyClosed.Clear();
        _window.TabStripController.ResetLoadingOverlay();
        foreach (var tab in _tabs.Reverse())
        {
            _tabs.Remove(tab);
            _window.DualPaneController.DetachTabHost(tab);
            tab.Dispose();
        }

        foreach (var path in match.Tabs.Where(p => !string.IsNullOrWhiteSpace(p)))
        {
            _window.TabStripController.CreateTab(path);
        }
        if (_tabs.Count == 0)
        {
            _window.TabStripController.AddTab(AppSettings.Current.NewTabPath);
        }
        else
        {
            var active = Math.Min(Math.Max(match.ActiveIndex, 0), _tabs.Count - 1);
            _window.TabStripController.ActivateTab(_tabs[active]);
        }
        match.LastUsedAt = DateTime.Now;
        var workspaces = AppStorage.LoadWorkspaces();
        var stored = workspaces.FirstOrDefault(w => string.Equals(w.Name, match.Name, StringComparison.Ordinal));
        if (stored != null) stored.LastUsedAt = DateTime.Now;
        AppStorage.SaveWorkspaces(workspaces);
        // 标签组已经整体换掉；不标记的话 300ms 节流定时器不会启动，
        // 新标签组要等下一次导航或关闭才落盘。
        MarkSessionDirty();
    }
}

