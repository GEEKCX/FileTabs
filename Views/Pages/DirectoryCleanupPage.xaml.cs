using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using CheckBox = System.Windows.Controls.CheckBox;
using ContextMenu = System.Windows.Controls.ContextMenu;
using MenuItem = System.Windows.Controls.MenuItem;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;
using RadioButton = System.Windows.Controls.RadioButton;
using UserControl = System.Windows.Controls.UserControl;

namespace FileTabs;

/// <summary>
/// 目录清理：一次扫描得到大文件、长期未修改的文件和空文件夹。
/// 门槛切换只在内存里筛选，删除前逐项复核，删除后就地移除。
/// </summary>
public partial class DirectoryCleanupPage : UserControl, IExtensionPage
{
    private const string RecycleBin = "::{645FF040-5081-101B-9F08-00AA002F954E}";

    private readonly IExtensionHost _owner;
    private string? _root;
    private CleanupSelection? _selection;
    private List<CleanupRow> _rows = new();
    private CleanupCategory _category;
    private CancellationTokenSource? _scan;
    private Action? _stateAction;
    private CleanupRow? _anchor;
    private int _sizeMb;
    private int _ageDays;
    private bool _recursive;
    private bool _includeHidden;
    private bool _mayLackBin;
    private bool _confirming;
    private long _confirmShownAt;
    private bool _deleting;
    private bool _syncing;
    private bool _loaded;
    private bool _closed;

    public DirectoryCleanupPage(IExtensionHost owner)
    {
        _owner = owner;
        InitializeComponent();

        _sizeMb = Preset(owner.GetOption("sizeMb", 100, 1, 100000), CleanupSelection.SizePresetsMb, 100);
        _ageDays = Preset(owner.GetOption("ageDays", 365, 1, 36500), CleanupSelection.AgePresetsDays, 365);
        _recursive = owner.GetOption("recursive", true);
        _includeHidden = owner.GetOption("includeHidden", false);
        BuildPresets(SizePresets, "size", CleanupSelection.SizePresetsMb, CleanupSelection.SizeLabel, value => _sizeMb = value);
        BuildPresets(AgePresets, "age", CleanupSelection.AgePresetsDays, CleanupSelection.AgeLabel, value => _ageDays = value);

        _root = owner.Context.CurrentFolder;
        ShowIdle();
        Loaded += (_, _) =>
        {
            if (_loaded) return;
            _loaded = true;
            Open(_root);
        };
        owner.Closed += (_, _) =>
        {
            _closed = true;
            CancelScan();
        };
    }

    public bool EdgeToEdge => true;
    public bool CanChooseFolder => true;
    public bool IsBusy => _deleting;

    public void ApplyContext(ExtensionsContext context) => Open(context.CurrentFolder);

    public void SaveOptions()
    {
        _owner.SetOption("sizeMb", _sizeMb);
        _owner.SetOption("ageDays", _ageDays);
        _owner.SetOption("recursive", _recursive);
        _owner.SetOption("includeHidden", _includeHidden);
    }

    public void ExecutePrimary()
    {
        if (_deleting) return;
        if (_selection is null)
        {
            if (_scan is null) _stateAction?.Invoke();
        }
        else if (!_confirming) SetConfirming(true);
        // 连按两下不能直接越过确认。
        else if (Environment.TickCount64 - _confirmShownAt > 600) _ = DeleteAsync();
    }

    public bool HandleEscape()
    {
        if (!_confirming) return false;
        SetConfirming(false);
        return true;
    }

    public void ChooseFolder()
    {
        if (_deleting) return;
        using var dialog = new System.Windows.Forms.FolderBrowserDialog
        {
            ShowNewFolderButton = false,
            UseDescriptionForTitle = true,
            Description = "选择要清理的目录",
        };
        if (_root is { } current) dialog.SelectedPath = current;
        if (dialog.ShowDialog() != System.Windows.Forms.DialogResult.OK) return;
        _owner.ClearFeedback();
        Open(dialog.SelectedPath);
    }

    private void Choose_Click(object sender, RoutedEventArgs e) => ChooseFolder();

    // ---------- 扫描 ----------

    private void Open(string? root)
    {
        CancelScan();
        _owner.ClosePreview();
        _root = root;
        _selection = null;
        ShowIdle();
        if (root is not null && !ExtensionContextLogic.IsDriveRoot(root)) _ = ScanAsync();
    }

    private void ShowIdle()
    {
        _owner.SetTarget(_root);
        if (_root is null)
        {
            ShowState(LucideIconKind.FolderOpen, "选择要清理的目录",
                "当前标签不在普通目录中。", "选择目录…", ChooseFolder);
        }
        else
        {
            ShowState(LucideIconKind.BrushCleaning, $"扫描整个 {_root}？",
                "磁盘根目录的文件通常很多，扫描可能需要几分钟。扫描只读取，不会改动文件。",
                "开始扫描", () => _ = ScanAsync(), secondary: true);
        }
    }

    private void ShowState(LucideIconKind icon, string title, string detail,
        string action, Action onAction, bool secondary = false, bool scanning = false)
    {
        _confirming = false;
        _rows = new List<CleanupRow>();
        EntryList.ItemsSource = null;
        ResultView.Visibility = Visibility.Collapsed;
        StateView.Visibility = Visibility.Visible;
        StateIcon.Kind = icon;
        StateTitle.Text = title;
        StateDetail.Text = detail;
        ScanProgress.Visibility = Show(scanning);
        StateButton.Content = action;
        StateButton.Style = (Style)FindResource(scanning ? "Ext.Button" : "Ext.Primary");
        StateSecondary.Visibility = Show(secondary);
        _stateAction = onAction;
        if (!scanning) Dispatcher.BeginInvoke(DispatcherPriority.Input, () => StateButton.Focus());
    }

    private void StateButton_Click(object sender, RoutedEventArgs e) => _stateAction?.Invoke();

    private void Scan_Click(object sender, RoutedEventArgs e) => _ = ScanAsync(keepCategory: true);

    private void CancelScan()
    {
        _scan?.Cancel();
        _scan = null;
    }

    private async Task ScanAsync(bool keepCategory = false)
    {
        if (_deleting || _root is not { } root) return;
        CancelScan();
        _selection = null;
        _owner.ClearFeedback();
        _owner.SetTarget(root);
        var scan = _scan = new CancellationTokenSource();
        var includeHidden = _includeHidden;
        var options = CleanupSelection.CreateOptions(_recursive, includeHidden);

        void Rescan() => _ = ScanAsync();
        ShowState(LucideIconKind.Search, "正在扫描…", "准备中", "取消", () =>
        {
            CancelScan();
            ShowState(LucideIconKind.BrushCleaning, "已取消扫描", "", "重新扫描", Rescan, secondary: true);
        }, scanning: true);

        var progress = new Progress<int>(count =>
        {
            if (ReferenceEquals(_scan, scan)) StateDetail.Text = $"已检查 {count:N0} 项";
        });
        try
        {
            var (result, mayLackBin) = await Task.Run(() => (
                DirectoryCleanupService.Scan(root, options, scan.Token, progress),
                CleanupSelection.MayLackRecycleBin(root)), scan.Token);
            // 换了目录或已取消：丢掉旧结果。
            if (!ReferenceEquals(_scan, scan)) return;
            _scan = null;
            _mayLackBin = mayLackBin;
            _scannedWithHidden = includeHidden;
            _selection = new CleanupSelection(result);
            if (!keepCategory) _category = _selection.FirstNonEmpty(_sizeMb, _ageDays);
            _remaining = new CleanupTotal(result.FileCount, result.TotalSize);
            UpdateTarget();
            StateView.Visibility = Visibility.Collapsed;
            ResultView.Visibility = Visibility.Visible;
            Refresh();
            if (result.SkippedCount > 0)
            {
                _owner.ShowFeedback($"有 {result.SkippedCount:N0} 处无法读取，已跳过。");
            }
            _ = Dispatcher.BeginInvoke(DispatcherPriority.Input, () => FocusRow(0));
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException
            or ArgumentException or System.Security.SecurityException or NotSupportedException)
        {
            if (!ReferenceEquals(_scan, scan)) return;
            _scan = null;
            ShowState(LucideIconKind.TriangleAlert, "无法扫描这个目录", ex.Message, "重试", Rescan, secondary: true);
        }
        finally
        {
            scan.Dispose();
        }
    }

    private bool _scannedWithHidden;
    private CleanupTotal _remaining;

    private void UpdateTarget() => _owner.SetTarget(_root,
        $"{_remaining.Count:N0} 个文件 · {FolderInventoryService.FormatSize(_remaining.Size)}");

    private void Options_Click(object sender, RoutedEventArgs e)
    {
        var menu = new ContextMenu
        {
            PlacementTarget = OptionsButton,
            Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom,
        };
        void Add(string header, bool value, Action toggle)
        {
            var item = new MenuItem { Header = header, IsCheckable = true, IsChecked = value };
            item.Click += (_, _) =>
            {
                toggle();
                _ = ScanAsync(keepCategory: true);
            };
            menu.Items.Add(item);
        }
        Add("包含子目录", _recursive, () => _recursive = !_recursive);
        Add("包含隐藏项", _includeHidden, () => _includeHidden = !_includeHidden);
        menu.IsOpen = true;
    }

    // ---------- 分类与筛选 ----------

    private static int Preset(int value, int[] presets, int fallback)
        => presets.Contains(value) ? value : fallback;

    private void BuildPresets(System.Windows.Controls.Panel host, string group, int[] presets,
        Func<int, string> label, Action<int> apply)
    {
        var style = (Style)FindResource("SmallSegment");
        foreach (var value in presets)
        {
            var button = new RadioButton { Content = label(value), GroupName = group, Tag = value, Style = style };
            button.Checked += (_, _) =>
            {
                if (_syncing) return;
                apply(value);
                Refresh();
            };
            host.Children.Add(button);
        }
    }

    private void Category_Checked(object sender, RoutedEventArgs e)
    {
        if (_syncing) return;
        _category = ReferenceEquals(sender, StaleCard) ? CleanupCategory.Stale
            : ReferenceEquals(sender, EmptyCard) ? CleanupCategory.Empty : CleanupCategory.Large;
        Refresh();
    }

    private void Loosen_Click(object sender, RoutedEventArgs e)
    {
        if (_category == CleanupCategory.Large) _sizeMb = CleanupSelection.SizePresetsMb[0];
        else _ageDays = CleanupSelection.AgePresetsDays[0];
        Refresh();
    }

    private void Refresh()
    {
        if (_selection is not { } selection) return;
        _confirming = false;
        _anchor = null;

        _syncing = true;
        LargeCard.IsChecked = _category == CleanupCategory.Large;
        StaleCard.IsChecked = _category == CleanupCategory.Stale;
        EmptyCard.IsChecked = _category == CleanupCategory.Empty;
        foreach (RadioButton button in SizePresets.Children) button.IsChecked = (int)button.Tag == _sizeMb;
        foreach (RadioButton button in AgePresets.Children) button.IsChecked = (int)button.Tag == _ageDays;
        _syncing = false;

        CleanupTotal Total(CleanupCategory category) => selection.Total(category, _sizeMb, _ageDays);
        void Card(RadioButton card, string name, TextBlock count, TextBlock? size, CleanupTotal total)
        {
            count.Text = $"{total.Count:N0} 项";
            var sizeText = total.Size > 0 ? FolderInventoryService.FormatSize(total.Size) : "";
            if (size is not null) size.Text = sizeText;
            System.Windows.Automation.AutomationProperties.SetName(card, $"{name} {count.Text} {sizeText}".TrimEnd());
        }
        Card(LargeCard, "大文件", LargeCount, LargeSize, Total(CleanupCategory.Large));
        Card(StaleCard, "长期未修改", StaleCount, StaleSize, Total(CleanupCategory.Stale));
        Card(EmptyCard, "空文件夹", EmptyCount, null, Total(CleanupCategory.Empty));

        var entries = selection.Entries(_category, _sizeMb, _ageDays);
        var largest = _category == CleanupCategory.Large && entries.Count > 0 ? entries[0].Size : 0;
        _rows = entries.Select(entry => new CleanupRow(selection, entry, largest, OnSelectionChanged)).ToList();
        EntryList.ItemsSource = _rows;

        SizeFilter.Visibility = Show(_category == CleanupCategory.Large);
        AgeFilter.Visibility = Show(_category == CleanupCategory.Stale);
        var current = Total(_category);
        FilterNote.Margin = new Thickness(_category == CleanupCategory.Empty ? 0 : 12, 0, 0, 0);
        FilterNote.Text = _category == CleanupCategory.Empty
            ? (_recursive ? "层层嵌套的空文件夹已合并到最上层" : "只列出当前一层")
            : current.Count <= entries.Count ? ""
            : _category == CleanupCategory.Large ? $"只列出最大的 {entries.Count:N0} 项"
            : $"只列出最旧的 {entries.Count:N0} 项";

        CategoryEmpty.Visibility = Show(entries.Count == 0);
        if (entries.Count == 0) ShowCategoryEmpty(selection);
        UpdateFooter();
    }

    private void ShowCategoryEmpty(CleanupSelection selection)
    {
        string? loosen = null;
        switch (_category)
        {
            case CleanupCategory.Large:
                CategoryEmptyText.Text = $"没有 {CleanupSelection.SizeLabel(_sizeMb)} 以上的文件";
                var smallest = CleanupSelection.SizePresetsMb[0];
                var more = selection.Total(CleanupCategory.Large, smallest, _ageDays).Count;
                if (more > 0) loosen = $"查看 {CleanupSelection.SizeLabel(smallest)} 以上的 {more:N0} 项";
                break;
            case CleanupCategory.Stale:
                CategoryEmptyText.Text = $"没有超过 {CleanupSelection.AgeLabel(_ageDays)} 未修改的文件";
                var shortest = CleanupSelection.AgePresetsDays[0];
                var newer = selection.Total(CleanupCategory.Stale, _sizeMb, shortest).Count;
                if (newer > 0) loosen = $"查看 {CleanupSelection.AgeLabel(shortest)} 以上未修改的 {newer:N0} 项";
                break;
            default:
                CategoryEmptyText.Text = "没有空文件夹";
                break;
        }
        LoosenButton.Content = loosen;
        LoosenButton.Visibility = Show(loosen is not null);
    }

    // ---------- 勾选 ----------

    private bool _bulk;

    private void OnSelectionChanged()
    {
        if (_bulk) return;
        _confirming = false;
        UpdateFooter();
    }

    private void Bulk(Action change)
    {
        _bulk = true;
        change();
        _bulk = false;
        OnSelectionChanged();
    }

    private void RowCheck_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not CleanupRow row) return;
        // 按住 Shift 连续勾选一段。
        if (Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) && _anchor is not null && _anchor != row)
        {
            int a = _rows.IndexOf(_anchor), b = _rows.IndexOf(row);
            var value = row.IsChecked;
            if (a >= 0 && b >= 0)
            {
                Bulk(() =>
                {
                    for (var i = Math.Min(a, b); i <= Math.Max(a, b); i++) _rows[i].IsChecked = value;
                });
            }
        }
        _anchor = row;
        EntryList.SelectedItem = row;
        (EntryList.ItemContainerGenerator.ContainerFromItem(row) as ListBoxItem)?.Focus();
    }

    private void AllCheck_Click(object sender, RoutedEventArgs e) => ToggleAll();

    private void ToggleAll()
    {
        var value = !_rows.All(row => row.IsChecked);
        Bulk(() => _rows.ForEach(row => row.IsChecked = value));
    }

    private void Clear_Click(object sender, RoutedEventArgs e)
        => Bulk(() =>
        {
            _selection?.ClearSelection();
            _rows.ForEach(row => row.NotifyChecked());
        });

    // ---------- 预览与定位 ----------

    private static CleanupRow? RowOf(object sender) => (sender as FrameworkElement)?.DataContext as CleanupRow;

    private void Preview_Click(object sender, RoutedEventArgs e)
    {
        if (RowOf(sender) is { } row) _owner.RequestPreview(row.FullPath);
    }

    private void Reveal_Click(object sender, RoutedEventArgs e)
    {
        if (RowOf(sender) is { } row) _owner.RequestReveal(row.FullPath);
    }

    private void List_DoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left) return;
        for (var node = e.OriginalSource as DependencyObject; node is not null;
             node = node is Visual ? VisualTreeHelper.GetParent(node) : LogicalTreeHelper.GetParent(node))
        {
            if (node is System.Windows.Controls.Primitives.ButtonBase) return;
            if (node is ListBoxItem { DataContext: CleanupRow row })
            {
                _owner.RequestReveal(row.FullPath);
                e.Handled = true;
                return;
            }
        }
    }

    private void Page_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.F5 || _deleting || _root is null || _scan is not null) return;
        e.Handled = true;
        _ = ScanAsync(keepCategory: _selection is not null);
    }

    private void List_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.A && Keyboard.Modifiers == ModifierKeys.Control)
        {
            ToggleAll();
            e.Handled = true;
            return;
        }
        if (EntryList.SelectedItem is not CleanupRow row) return;
        if (e.Key == Key.Space && Keyboard.Modifiers == ModifierKeys.Control)
        {
            row.IsChecked = !row.IsChecked;
            e.Handled = true;
        }
        else if (Keyboard.Modifiers != ModifierKeys.None) return;
        else if (e.Key == Key.Space)
        {
            e.Handled = true;
            if (!e.IsRepeat && row.IsFile) _owner.RequestPreview(row.FullPath);
        }
        else if (e.Key == Key.Enter)
        {
            e.Handled = true;
            _owner.RequestReveal(row.FullPath);
        }
    }

    private void FocusRow(int index)
    {
        if (_closed || _rows.Count == 0) return;
        EntryList.SelectedIndex = Math.Clamp(index, 0, _rows.Count - 1);
        EntryList.ScrollIntoView(EntryList.SelectedItem);
        EntryList.UpdateLayout();
        (EntryList.ItemContainerGenerator.ContainerFromIndex(EntryList.SelectedIndex) as ListBoxItem)?.Focus();
    }

    // ---------- 删除 ----------

    private void UpdateFooter()
    {
        if (_selection is not { } selection) return;
        var total = selection.SelectedTotal;
        var hidden = selection.HiddenSelectedCount(_rows.Select(row => row.Entry));
        var inList = _rows.Count(row => row.IsChecked);
        AllCheck.IsEnabled = _rows.Count > 0;
        AllCheck.IsChecked = inList == 0 ? false : inList == _rows.Count ? true : null;

        ClearButton.Visibility = Show(!_confirming && !_deleting && total.Count > 0);
        DeleteButton.Visibility = Show(!_confirming);
        DeleteButton.IsEnabled = !_deleting && total.Count > 0;
        DeleteButton.Content = _deleting ? "正在移走…" : "移到回收站";
        CancelConfirmButton.Visibility = ConfirmButton.Visibility = Show(_confirming);

        if (_confirming)
        {
            var size = total.Size > 0 ? $"（{FolderInventoryService.FormatSize(total.Size)}）" : "";
            var outside = hidden > 0 ? $"\n其中 {hidden:N0} 项不在当前列表。" : "";
            SummaryText.Text = $"确认把这 {total.Count:N0} 项{size}移到回收站？{outside}"
                + (_mayLackBin ? "\n这个位置可能没有回收站，文件会被永久删除。" : "");
            Footer.SetResourceReference(Border.BackgroundProperty, "FileTabs.DangerSoftBrush");
        }
        else
        {
            SummaryText.Text = _deleting ? "正在核对并移到回收站…" : CleanupSelection.Summary(total, hidden);
            Footer.ClearValue(Border.BackgroundProperty);
        }
        SummaryText.SetResourceReference(TextBlock.ForegroundProperty,
            total.Count > 0 || _deleting ? "FileTabs.ChromeTextBrush" : "FileTabs.ChromeMutedTextBrush");
    }

    private void SetConfirming(bool confirming)
    {
        if (confirming && (_deleting || _selection is not { Selected.Count: > 0 })) return;
        _confirming = confirming;
        if (confirming)
        {
            _confirmShownAt = Environment.TickCount64;
            _owner.ClearFeedback();
        }
        UpdateFooter();
        // 焦点落在「取消」上，误按回车不会删除。
        if (confirming) CancelConfirmButton.Focus();
        else DeleteButton.Focus();
    }

    private void Delete_Click(object sender, RoutedEventArgs e) => SetConfirming(true);

    private void CancelConfirm_Click(object sender, RoutedEventArgs e) => SetConfirming(false);

    private void Confirm_Click(object sender, RoutedEventArgs e) => _ = DeleteAsync();

    private void SetDeleting(bool deleting)
    {
        _deleting = deleting;
        _confirming = false;
        Cards.IsEnabled = FilterBar.IsEnabled = EntryList.IsEnabled = CategoryEmpty.IsEnabled = !deleting;
        UpdateFooter();
    }

    private async Task DeleteAsync()
    {
        if (_deleting || _selection is not { Selected.Count: > 0 } selection) return;
        var chosen = selection.Selected.Select(entry => (Entry: entry, Folder: selection.IsFolder(entry))).ToList();
        var includeHidden = _scannedWithHidden;
        var handle = _owner.OwnerWindow is { } window ? new WindowInteropHelper(window).Handle : IntPtr.Zero;
        var index = Math.Max(0, EntryList.SelectedIndex);
        _owner.ClosePreview();
        SetDeleting(true);

        var ready = await Task.Run(() => chosen
            .Where(item => DirectoryCleanupService.IsUnchanged(item.Entry, item.Folder, includeHidden))
            .Select(item => item.Entry).ToList());
        var readyPaths = ready.Select(entry => entry.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var changed = chosen.Select(item => item.Entry).Where(entry => !readyPaths.Contains(entry.Path)).ToList();

        var cancelled = false;
        string? error = null;
        if (ready.Count > 0)
        {
            try
            {
                await ShellFileOperations.DeleteToRecycleBinInBackgroundAsync(readyPaths.ToList(), handle);
            }
            catch (OperationCanceledException)
            {
                cancelled = true;
            }
            catch (Exception ex)
            {
                AppStorage.Log($"Cleanup delete failed: {ex}");
                error = ex.Message;
            }
            if (cancelled || error is not null) ShellFileOperations.InvalidateReadCaches();
        }

        // 中途取消或出错时可能已移走一部分，以磁盘上的实际状态为准。
        var removed = ready.Count == 0 ? ready
            : await Task.Run(() => ready.Where(entry => !Path.Exists(entry.Path)).ToList());

        foreach (var entry in removed)
        {
            if (!selection.IsFolder(entry)) _remaining = _remaining.Minus(entry.Size);
        }
        selection.Remove(removed.Concat(changed));
        SetDeleting(false);
        if (removed.Count > 0) _owner.RequestRefresh(ExtensionContextLogic.ParentsOf(removed.Select(e => e.Path)));
        if (_closed) return;
        UpdateTarget();
        Refresh();
        FocusRow(index);

        var failed = ready.Count - removed.Count;
        var message = CleanupSelection.Outcome(
            new CleanupTotal(removed.Count, removed.Sum(entry => entry.Size)), changed.Count, failed, cancelled);
        if (error is not null && failed > 0) message += $"：{error}";
        var kind = failed > 0 && !cancelled ? ExtensionFeedbackKind.Error
            : removed.Count > 0 && failed == 0 && changed.Count == 0 ? ExtensionFeedbackKind.Success
            : ExtensionFeedbackKind.Info;
        if (removed.Count > 0 && !_mayLackBin)
            _owner.ShowFeedback(message, kind, "打开回收站", () => _owner.RequestOpenPath(RecycleBin));
        else if (changed.Count > 0)
            _owner.ShowFeedback(message, kind, "重新扫描", () => _ = ScanAsync(keepCategory: true));
        else
            _owner.ShowFeedback(message, kind);
    }

    private static Visibility Show(bool visible) => visible ? Visibility.Visible : Visibility.Collapsed;

    private sealed class CleanupRow : INotifyPropertyChanged
    {
        private static readonly PropertyChangedEventArgs CheckedArgs = new(nameof(IsChecked));
        private readonly CleanupSelection _selection;
        private readonly Action _changed;

        public CleanupRow(CleanupSelection selection, CleanupEntry entry, long largest, Action changed)
        {
            _selection = selection;
            _changed = changed;
            Entry = entry;
            IsFile = !selection.IsFolder(entry);
            Name = Path.GetFileName(entry.Path);
            Location = CleanupSelection.Location(entry);
            SizeText = IsFile ? FolderInventoryService.FormatSize(entry.Size) : "";
            DateText = entry.ModifiedAt == DateTime.MinValue ? "" : entry.ModifiedAt.ToString("yyyy-MM-dd");
            ShowMeter = largest > 0;
            MeterWidth = largest > 0 ? Math.Max(3, 72.0 * entry.Size / largest) : 0;
        }

        public CleanupEntry Entry { get; }
        public string FullPath => Entry.Path;
        public string Name { get; }
        public string Location { get; }
        public string SizeText { get; }
        public string DateText { get; }
        public bool IsFile { get; }
        public bool ShowMeter { get; }
        public double MeterWidth { get; }
        public LucideIconKind Icon => IsFile ? LucideIconKind.File : LucideIconKind.FolderFilled;

        public bool IsChecked
        {
            get => _selection.IsSelected(Entry);
            set
            {
                if (value == IsChecked) return;
                _selection.SetSelected(Entry, value);
                NotifyChecked();
                _changed();
            }
        }

        public void NotifyChecked() => PropertyChanged?.Invoke(this, CheckedArgs);

        public event PropertyChangedEventHandler? PropertyChanged;
    }
}
