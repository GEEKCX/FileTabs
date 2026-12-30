using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Button = System.Windows.Controls.Button;
using Clipboard = System.Windows.Clipboard;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;
using Point = System.Windows.Point;

namespace FileTabs;

internal enum HistoryOpenMode { Default, Here, NewTab, OtherPane }

/// <summary>历史面板需要宿主提供的能力；面板本身不碰标签和磁盘。</summary>
internal interface IHistoryHost
{
    IReadOnlyList<HistoryEntry> Entries { get; }
    IReadOnlyList<HistoryEntry> RecentlyClosed { get; }
    bool HasHistory { get; }
    bool InSecondaryPane { get; }
    bool IsOpen(string path);
    bool IsBookmarked(string path);
    bool IsMissing(string path);
    void Open(HistoryEntry entry, HistoryOpenMode mode);
    void Reopen(HistoryEntry entry);
    bool ToggleBookmark(HistoryEntry entry);
    List<RecentLocation> Remove(Func<RecentLocation, bool> match);
    void Restore(IReadOnlyList<RecentLocation> removed);
}

public sealed class HistoryRow : INotifyPropertyChanged
{
    private bool _missing;
    private bool _bookmarked;
    private bool _showPurge;
    private bool _menuOpen;

    private readonly IReadOnlyList<string> _terms;
    private IReadOnlyList<RenameSegment>? _nameSegments;
    private IReadOnlyList<RenameSegment>? _parentSegments;

    internal HistoryRow(HistoryEntry entry, string time, IReadOnlyList<string> terms, string? header)
    {
        Entry = entry;
        TimeText = time;
        Header = header;
        _terms = terms;
    }

    // 只为真正显示出来的行计算文字。
    private IReadOnlyList<string> Terms => Entry.IsFileSystem && _terms.Count > 0
        ? _terms.Select(term => term.Replace('/', '\\')).ToArray()
        : _terms;

    private IReadOnlyList<RenameSegment> BuildParent()
    {
        var terms = Terms;
        var parent = HistoryLogic.ShortenParent(Entry.Parent, Math.Max(24, 58 - Entry.Name.Length * 2));
        // 命中的部分落在省略掉的那段时，保留完整路径。
        if (terms.Any(term => Entry.Parent.Contains(term, StringComparison.OrdinalIgnoreCase)
                && !parent.Contains(term, StringComparison.OrdinalIgnoreCase)))
            parent = Entry.Parent;
        return HistoryLogic.Highlight(parent, terms);
    }

    internal HistoryEntry Entry { get; }
    public string Name => Entry.Name;
    public string FullText => Entry.FullText;
    public string TimeText { get; }
    public string? Header { get; }
    public IReadOnlyList<RenameSegment> NameSegments => _nameSegments ??= HistoryLogic.Highlight(Entry.Name, Terms);
    public IReadOnlyList<RenameSegment> ParentSegments => _parentSegments ??= BuildParent();
    public bool IsOpen { get; init; }
    public string HereLabel { get; init; } = "在当前标签打开";

    public string AccessibleName => Header is null && TimeText.Length == 0
        ? "重新打开 " + Name
        : $"{FullText}，{TimeText}" + (_missing ? "，已不存在" : IsOpen ? "，已打开" : string.Empty);

    public LucideIconKind Icon => _missing ? LucideIconKind.Folder : IconFor(Entry.Path);

    public bool IsMissing
    {
        get => _missing;
        set { if (_missing != value) { _missing = value; Changed(nameof(IsMissing), nameof(Available), nameof(Icon), nameof(AccessibleName)); } }
    }

    public bool Available => !_missing;

    public bool IsBookmarked
    {
        get => _bookmarked;
        set { if (_bookmarked != value) { _bookmarked = value; Changed(nameof(IsBookmarked), nameof(BookmarkLabel)); } }
    }

    public string BookmarkLabel => _bookmarked ? "移除书签" : "添加书签";

    public bool ShowPurge
    {
        get => _showPurge;
        set { if (_showPurge != value) { _showPurge = value; Changed(nameof(ShowPurge)); } }
    }

    public bool MenuOpen
    {
        get => _menuOpen;
        internal set { if (_menuOpen != value) { _menuOpen = value; Changed(nameof(MenuOpen)); } }
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    private void Changed(params string[] names)
    {
        foreach (var name in names) PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }

    private static LucideIconKind IconFor(string path)
    {
        if (BackgroundPathProbe.IsUncPath(path)) return LucideIconKind.Globe;
        if (!path.StartsWith("::", StringComparison.Ordinal)) return LucideIconKind.FolderFilled;
        bool Has(string guid) => path.Contains(guid, StringComparison.OrdinalIgnoreCase);
        if (Has("20D04FE0-3AEA-1069-A2D8-08002B30309D")) return LucideIconKind.Monitor;
        if (Has("F02C1A0D-BE21-4350-88B0-7367FC96EF3C")) return LucideIconKind.Globe;
        if (Has("645FF040-5081-101B-9F08-00AA002F954E")) return LucideIconKind.Trash2;
        if (Has("031E4825-7B94-4DC3-B131-E946B44C8DD5")) return LucideIconKind.Library;
        return LucideIconKind.FolderFilled;
    }
}

/// <summary>
/// 历史记录浮层。原生文件列表会盖住同一窗口里的 WPF 内容，所以用一个
/// 无边框的从属窗口浮在上面；失去焦点即关闭。
/// </summary>
public partial class HistoryWindow : Window
{
    private readonly IHistoryHost _host;
    private List<HistoryRow> _rows = new();
    private HistoryRow? _menuRow;
    private HistoryRow? _pressedRow;
    private List<RecentLocation>? _undo;
    private bool _closing;
    private bool _userMoved;

    internal Func<ModifierKeys, Key, bool>? IsToggleKey { get; set; }

    /// <summary>因点击别处而关闭时为 true。</summary>
    internal bool ClosedByDeactivation { get; private set; }

    /// <summary>关闭时还没撤销的移除，交给主窗口继续提供撤销。</summary>
    internal (string Message, List<RecentLocation> Removed)? PendingUndo
        => _undo is { Count: > 0 } ? (NoteText.Text, _undo) : null;

    internal HistoryWindow(IHistoryHost host)
    {
        _host = host;
        InitializeComponent();
        var closed = host.RecentlyClosed.Select(entry => new HistoryRow(entry, string.Empty, [], null)).ToList();
        ClosedList.ItemsSource = closed;
        Refresh();

        PreviewKeyDown += OnPreviewKeyDown;
        Loaded += (_, _) => FocusQuery();
        Closing += (_, _) => _closing = true;
        Deactivated += (_, _) =>
        {
            if (_closing) return;
            ClosedByDeactivation = true;
            Dismiss();
        };
    }

    private HistoryRow? Selected => HistoryItems.SelectedItem as HistoryRow;

    /// <summary>水平居中，贴在文件列表上沿下方。</summary>
    internal void PlaceOver(FrameworkElement anchor)
    {
        if (PresentationSource.FromVisual(anchor)?.CompositionTarget is not { } target) return;
        var origin = target.TransformFromDevice.Transform(anchor.PointToScreen(new Point(0, 0)));
        Width = Math.Max(360, Math.Min(560, anchor.ActualWidth - 24));
        Left = origin.X + (anchor.ActualWidth - Width) / 2;
        Top = origin.Y + 10;
        var chrome = ClosedList.Items.Count > 0 ? 170 : 110;
        HistoryItems.MaxHeight = Math.Clamp(anchor.ActualHeight - chrome, 100, 420);
        if (Width < 480) ExtraHints.Visibility = Visibility.Collapsed;
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        var handle = new WindowInteropHelper(this).Handle;
        var dark = ThemeManager.IsDarkActive() ? 1 : 0;
        _ = DwmSetWindowAttribute(handle, 20, ref dark, sizeof(int));
        // Windows 11 用系统圆角和边框；更早的系统保留自绘边框。
        var round = 2;
        if (DwmSetWindowAttribute(handle, 33, ref round, sizeof(int)) == 0)
        {
            Frame.BorderThickness = new Thickness(0);
            if (TryFindResource("FileTabs.FavoritesMenuBorderBrush") is SolidColorBrush { Color: var c })
            {
                var color = c.R | (c.G << 8) | (c.B << 16);
                _ = DwmSetWindowAttribute(handle, 34, ref color, sizeof(int));
            }
        }
    }

    internal void Dismiss()
    {
        if (_closing) return;
        _closing = true;
        Close();
    }

    private void FocusQuery()
    {
        QueryBox.Focus();
        Keyboard.Focus(QueryBox);
    }

    // ---------- 列表 ----------

    /// <summary>重建列表。keepSelection 时尽量停在原来那条或原来的位置。</summary>
    internal void Refresh(bool keepSelection = false)
    {
        var previous = keepSelection ? Selected?.Entry.Path : null;
        var previousIndex = keepSelection ? HistoryItems.SelectedIndex : -1;
        var now = DateTime.Now;
        var terms = HistoryLogic.Terms(QueryBox.Text);
        var searching = terms.Length > 0;
        var matches = HistoryLogic.Search(_host.Entries, terms);
        var here = _host.InSecondaryPane ? "在当前窗格打开" : "在当前标签打开";

        var rows = new List<HistoryRow>(matches.Count);
        HistoryGroup? group = null;
        foreach (var entry in matches)
        {
            string? header = null;
            if (searching)
            {
                if (rows.Count == 0) header = $"{matches.Count} 个结果";
            }
            else
            {
                var current = HistoryLogic.GroupOf(entry.VisitedAt, now);
                if (current != group) header = HistoryLogic.GroupTitle(current);
                group = current;
            }
            rows.Add(new HistoryRow(entry, HistoryLogic.TimeText(entry.VisitedAt, now, searching), terms, header)
            {
                IsOpen = _host.IsOpen(entry.Path),
                HereLabel = here,
                IsMissing = _host.IsMissing(entry.Path),
                IsBookmarked = _host.IsBookmarked(entry.Path),
            });
        }

        _rows = rows;
        _menuRow = null;
        _pressedRow = null;
        UpdatePurge();
        HistoryItems.ItemsSource = rows;

        var index = -1;
        if (rows.Count > 0)
        {
            index = previous is null ? -1 : rows.FindIndex(row => HistoryLogic.SamePath(row.Entry.Path, previous));
            if (index < 0) index = previousIndex >= 0 ? Math.Min(previousIndex, rows.Count - 1) : DefaultIndex();
        }
        HistoryItems.SelectedIndex = index;
        if (index >= 0 && (previousIndex >= 0 || index > 0)) HistoryItems.ScrollIntoView(rows[index]);

        ClosedSection.Visibility = !searching && ClosedList.Items.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        HistoryItems.Visibility = rows.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        EmptyText.Visibility = rows.Count > 0 ? Visibility.Collapsed : Visibility.Visible;
        EmptyText.Text = searching ? $"没有找到“{QueryBox.Text.Trim()}”，换个关键词试试" : "去过的文件夹会出现在这里";
        ClearButton.Visibility = _host.HasHistory ? Visibility.Visible : Visibility.Hidden;
        if (!_host.HasHistory) ClearBar.Visibility = Visibility.Collapsed;
        UpdateEnterHint();
    }

    private int DefaultIndex() => Math.Max(0, _rows.FindIndex(row => !row.IsMissing));

    /// <summary>后台检查完成后就地更新，不打断当前操作。</summary>
    internal void RefreshMissing()
    {
        foreach (var row in _rows) row.IsMissing = _host.IsMissing(row.Entry.Path);
        if (_menuRow is { IsMissing: true }) SetMenu(null);
        UpdatePurge();
        if (!_userMoved && Selected is { IsMissing: true })
        {
            HistoryItems.SelectedIndex = DefaultIndex();
            HistoryItems.ScrollIntoView(Selected);
        }
        UpdateEnterHint();
    }

    private void UpdatePurge()
    {
        var placed = false;
        HistoryRow? header = null;
        foreach (var row in _rows)
        {
            if (row.Header is not null) header = row;
            row.ShowPurge = false;
            if (placed || !row.IsMissing || header is null) continue;
            header.ShowPurge = true;
            placed = true;
        }
    }

    private void UpdateEnterHint()
        => EnterHint.Text = Selected switch
        {
            { IsMissing: true } => "不可用",
            { IsOpen: true } => "切换",
            _ => "打开",
        };

    private void HistoryItems_SelectionChanged(object sender, SelectionChangedEventArgs e) => UpdateEnterHint();

    private void QueryBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (!IsInitialized || HistoryItems is null) return;
        _userMoved = false;
        if (_undo is null) Say(null);
        Refresh();
    }

    private void MoveSelection(int delta, bool wrap)
    {
        if (_rows.Count == 0) return;
        _userMoved = true;
        SetMenu(null);
        var index = HistoryItems.SelectedIndex + delta;
        index = wrap ? (index + _rows.Count) % _rows.Count : Math.Clamp(index, 0, _rows.Count - 1);
        HistoryItems.SelectedIndex = index;
        HistoryItems.ScrollIntoView(_rows[index]);
    }

    // ---------- 键盘 ----------

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        // 输入法组字时按键是 ImeProcessed，交给输入法。
        if (e.Key == Key.ImeProcessed) return;
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        var modifiers = e.KeyboardDevice.Modifiers;
        if (IsToggleKey?.Invoke(modifiers, key) == true)
        {
            e.Handled = true;
            if (!e.IsRepeat) Dismiss();
            return;
        }
        e.Handled = HandleKey(key, modifiers);
    }

    internal bool HandleKey(Key key, ModifierKeys modifiers)
    {
        var onButton = Keyboard.FocusedElement is Button;
        switch (key)
        {
            case Key.Escape:
                if (_menuRow is not null || ClearBar.Visibility == Visibility.Visible)
                {
                    SetMenu(null);
                    ClearBar.Visibility = Visibility.Collapsed;
                    FocusQuery();
                }
                else if (QueryBox.Text.Length > 0)
                {
                    QueryBox.Clear();
                    FocusQuery();
                }
                else Dismiss();
                return true;
            case Key.Enter when !onButton:
                Open(Selected, modifiers.HasFlag(ModifierKeys.Control) ? HistoryOpenMode.NewTab : HistoryOpenMode.Default);
                return true;
            case Key.Down:
                MoveSelection(1, wrap: true);
                return true;
            case Key.Up:
                MoveSelection(-1, wrap: true);
                return true;
            case Key.PageDown:
                MoveSelection(8, wrap: false);
                return true;
            case Key.PageUp:
                MoveSelection(-8, wrap: false);
                return true;
            case Key.Delete when modifiers == ModifierKeys.Shift:
                RemoveRow(Selected);
                return true;
            case Key.Z when modifiers == ModifierKeys.Control && _undo is not null:
                Undo();
                return true;
            case Key.Apps:
            case Key.F10 when modifiers == ModifierKeys.Shift:
                ToggleMenu(Selected);
                return true;
            default:
                return false;
        }
    }

    // ---------- 鼠标 ----------

    private static HistoryRow? RowOf(object sender) => (sender as FrameworkElement)?.DataContext as HistoryRow;

    private void Row_MouseDown(object sender, MouseButtonEventArgs e)
    {
        _pressedRow = RowOf(sender);
        e.Handled = true;
    }

    private void Row_MouseUp(object sender, MouseButtonEventArgs e)
    {
        var row = RowOf(sender);
        var pressed = _pressedRow;
        _pressedRow = null;
        if (row is null || !ReferenceEquals(row, pressed)) return;
        e.Handled = true;
        switch (e.ChangedButton)
        {
            case MouseButton.Left:
                Open(row, Keyboard.Modifiers.HasFlag(ModifierKeys.Control) ? HistoryOpenMode.NewTab : HistoryOpenMode.Default);
                break;
            case MouseButton.Middle:
                Open(row, HistoryOpenMode.NewTab);
                break;
            case MouseButton.Right:
                Select(row);
                if (!row.IsMissing) SetMenu(row);
                break;
        }
    }

    private void Select(HistoryRow row)
    {
        _userMoved = true;
        HistoryItems.SelectedItem = row;
    }

    // ---------- 操作 ----------

    private void Open(HistoryRow? row, HistoryOpenMode mode)
    {
        if (row is null) return;
        if (row.IsMissing)
        {
            Select(row);
            Say("这个文件夹已不存在，可以移除这条记录");
            return;
        }
        // 先关面板，导航和焦点转移都发生在主窗口上。
        Dismiss();
        _host.Open(row.Entry, mode);
    }

    private void Close_Click(object sender, RoutedEventArgs e) => Dismiss();
    private void NewTab_Click(object sender, RoutedEventArgs e) => Open(RowOf(sender), HistoryOpenMode.NewTab);
    private void Here_Click(object sender, RoutedEventArgs e) => Open(RowOf(sender), HistoryOpenMode.Here);
    private void Side_Click(object sender, RoutedEventArgs e) => Open(RowOf(sender), HistoryOpenMode.OtherPane);
    private void More_Click(object sender, RoutedEventArgs e) => ToggleMenu(RowOf(sender));
    private void Remove_Click(object sender, RoutedEventArgs e) => RemoveRow(RowOf(sender));

    private void Reopen_Click(object sender, RoutedEventArgs e)
    {
        if (RowOf(sender) is not { } row) return;
        Dismiss();
        _host.Reopen(row.Entry);
    }

    private void Bookmark_Click(object sender, RoutedEventArgs e)
    {
        if (RowOf(sender) is not { } row) return;
        row.IsBookmarked = _host.ToggleBookmark(row.Entry);
        Say(row.IsBookmarked ? $"已把“{row.Name}”加入书签" : $"已移除书签“{row.Name}”");
    }

    private void Copy_Click(object sender, RoutedEventArgs e)
    {
        if (RowOf(sender) is not { } row) return;
        SetMenu(null);
        try
        {
            Clipboard.SetText(row.Entry.Path);
            Say("已复制：" + row.Entry.Path);
        }
        catch (ExternalException)
        {
            Say("剪贴板正被其他程序占用，请再试一次");
        }
    }

    private void ToggleMenu(HistoryRow? row)
    {
        if (row is null || row.IsMissing) return;
        Select(row);
        SetMenu(ReferenceEquals(_menuRow, row) ? null : row);
    }

    private void SetMenu(HistoryRow? row)
    {
        if (_menuRow is not null) _menuRow.MenuOpen = false;
        _menuRow = row;
        if (row is null) return;
        row.MenuOpen = true;
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
        {
            if (HistoryItems.ItemContainerGenerator.ContainerFromItem(row) is FrameworkElement container)
                container.BringIntoView();
        }));
    }

    private void RemoveRow(HistoryRow? row)
    {
        if (row is null) return;
        Select(row);
        RemoveWhere(item => HistoryLogic.SamePath(item.Path, row.Entry.Path), _ => $"已移除“{row.Name}”");
    }

    private void Purge_Click(object sender, RoutedEventArgs e)
        => RemoveWhere(item => _host.IsMissing(item.Path), count => $"已清理 {count} 条失效记录");

    private void ClearMenu_Click(object sender, RoutedEventArgs e)
    {
        ClearBar.Visibility = ClearBar.Visibility == Visibility.Visible ? Visibility.Collapsed : Visibility.Visible;
        FocusQuery();
    }

    private void Clear_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string tag } || !Enum.TryParse<HistoryClearRange>(tag, out var range)) return;
        ClearBar.Visibility = Visibility.Collapsed;
        FocusQuery();
        var now = DateTime.Now;
        RemoveWhere(item => HistoryLogic.InRange(item.VisitedAt, range, now), count => $"已清除 {count} 条记录");
    }

    private void RemoveWhere(Func<RecentLocation, bool> match, Func<int, string> message)
    {
        var removed = _host.Remove(match);
        if (removed.Count == 0)
        {
            Say("这段时间没有记录");
            return;
        }
        // 连续移除时一次撤销全部。
        _undo ??= new List<RecentLocation>();
        _undo.AddRange(removed);
        Say(_undo.Count > removed.Count ? $"已移除 {_undo.Count} 条记录" : message(removed.Count), keepUndo: true);
        Refresh(keepSelection: true);
    }

    private void Undo_Click(object sender, RoutedEventArgs e) => Undo();

    private void Undo()
    {
        if (_undo is not { } removed) return;
        _host.Restore(removed);
        Say(null);
        FocusQuery();
        Refresh(keepSelection: true);
        var restored = new HashSet<string>(removed.Select(item => HistoryLogic.Key(item.Path)), StringComparer.OrdinalIgnoreCase);
        if (_rows.FirstOrDefault(row => restored.Contains(HistoryLogic.Key(row.Entry.Path))) is { } first)
        {
            Select(first);
            HistoryItems.ScrollIntoView(first);
        }
    }

    private void Say(string? message, bool keepUndo = false)
    {
        if (!keepUndo) _undo = null;
        NoteText.Text = message ?? string.Empty;
        NoteBar.Visibility = message is null ? Visibility.Collapsed : Visibility.Visible;
        UndoButton.Visibility = _undo is null ? Visibility.Collapsed : Visibility.Visible;
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);
}
