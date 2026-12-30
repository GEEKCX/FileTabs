using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Button = System.Windows.Controls.Button;
using CheckBox = System.Windows.Controls.CheckBox;
using ContextMenu = System.Windows.Controls.ContextMenu;
using MenuItem = System.Windows.Controls.MenuItem;
using DataFormats = System.Windows.DataFormats;
using DragDropEffects = System.Windows.DragDropEffects;
using DragEventArgs = System.Windows.DragEventArgs;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;
using MouseEventArgs = System.Windows.Input.MouseEventArgs;
using Point = System.Windows.Point;
using RadioButton = System.Windows.Controls.RadioButton;
using TextBox = System.Windows.Controls.TextBox;
using UserControl = System.Windows.Controls.UserControl;

namespace FileTabs;

/// <summary>
/// 批量重命名：左边设规则，右边看预览。读盘、计算和执行都在后台，
/// 执行后停在结果页，避免同一条规则被重复套用。
/// </summary>
public partial class BatchRenamePage : UserControl, IExtensionPage
{
    private const string DefaultTemplate = "{原名}-{序号}";

    private readonly IExtensionHost _owner;
    private readonly DispatcherTimer _debounce;
    private List<RenameRow> _rows = new();
    private RenamePreview? _preview;
    private CancellationTokenSource? _previewCancel;
    private Func<string, bool>? _lookup;
    private RenameHistory? _history;
    private RenameSort _sort;
    private TextBox? _insertTarget;
    private string? _folder;
    private int _loadVersion;
    private int _pendingLoads;
    private bool _ready;
    private bool _busy;
    private bool _closed;
    private bool _showingResult;
    private bool _previewStale;
    private bool _runWhenReady;
    private string? _statusAfterClose;

    public BatchRenamePage(IExtensionHost owner)
    {
        _owner = owner;
        _debounce = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(120) };
        _debounce.Tick += (_, _) =>
        {
            _debounce.Stop();
            _ = ComputePreviewAsync();
        };
        InitializeComponent();
        BuildChips();
        LoadOptions();
        _ready = true;
        SyncModePanels();

        _folder = owner.Context.CurrentFolder;
        ShowRows();
        _ = LoadAsync(owner.Context.SelectedPaths, replace: true);
        _ = RefreshHistoryAsync();

        Loaded += (_, _) => FocusFirstField();
        owner.Closed += (_, _) =>
        {
            _closed = true;
            _debounce.Stop();
            _previewCancel?.Cancel();
        };
    }

    public bool EdgeToEdge => true;
    public bool FollowsSelection => true;
    public bool IsBusy => _busy;

    public void ApplyContext(ExtensionsContext context)
    {
        _folder = context.CurrentFolder;
        LeaveResult();
        _ = LoadAsync(context.SelectedPaths, replace: true);
    }

    public void ExecutePrimary()
    {
        if (_busy) return;
        if (_showingResult) Done_Click(this, new RoutedEventArgs());
        else _ = RenameAsync();
    }

    public bool HandleEscape()
    {
        if (_dragging)
        {
            EndDrag();
            return true;
        }
        if (ConflictFilter.IsChecked == true)
        {
            ConflictFilter.IsChecked = false;
            ShowRows();
            return true;
        }
        return false;
    }

    // ---------- 选项 ----------

    private RenameMode Mode => AffixMode.IsChecked == true ? RenameMode.Affix
        : FormatMode.IsChecked == true ? RenameMode.Format : RenameMode.Replace;

    private void LoadOptions()
    {
        var mode = Enum.TryParse<RenameMode>(_owner.GetOption("mode", ""), out var m) ? m : RenameMode.Replace;
        (mode switch { RenameMode.Affix => AffixMode, RenameMode.Format => FormatMode, _ => ReplaceMode }).IsChecked = true;
        // 查找替换和前后缀的内容通常只对这一批有效，不带到下一次。
        MatchCaseCheck.IsChecked = _owner.GetOption("matchCase", false);
        RegexCheck.IsChecked = _owner.GetOption("regex", false);
        TemplateBox.Text = _owner.GetOption("template", DefaultTemplate);
        StartBox.Text = _owner.GetOption("start", 1, 0, 999999).ToString();
        DigitsBox.Text = _owner.GetOption("digits", 3, 1, 6).ToString();
        PreserveCheck.IsChecked = _owner.GetOption("preserveExtension", true);
        _sort = _owner.GetOption("sort", "") == nameof(RenameSort.Modified) ? RenameSort.Modified : RenameSort.Name;
        (_sort == RenameSort.Modified ? SortModified : SortName).IsChecked = true;
    }

    public void SaveOptions()
    {
        _owner.SetOption("mode", Mode);
        _owner.SetOption("matchCase", MatchCaseCheck.IsChecked == true);
        _owner.SetOption("regex", RegexCheck.IsChecked == true);
        if (!string.IsNullOrWhiteSpace(TemplateBox.Text)) _owner.SetOption("template", TemplateBox.Text);
        if (TryReadInt(StartBox.Text, 0, 999999, out var start)) _owner.SetOption("start", start);
        if (TryReadInt(DigitsBox.Text, 1, 6, out var digits)) _owner.SetOption("digits", digits);
        _owner.SetOption("preserveExtension", PreserveCheck.IsChecked != false);
        if (_sort != RenameSort.Manual) _owner.SetOption("sort", _sort);
    }

    private static bool TryReadInt(string text, int min, int max, out int value)
        => int.TryParse(text.Trim(), out value) && value >= min && value <= max;

    // ---------- 规则 ----------

    private void BuildChips()
    {
        var tips = new Dictionary<string, string>
        {
            ["原名"] = "原名称，不含扩展名",
            ["序号"] = "按列表顺序编号",
            ["日期"] = $"今天的日期，如 {DateTime.Now:yyyyMMdd}",
            ["扩展名"] = "扩展名，不含点",
            ["原文件名"] = "原名称，含扩展名",
        };
        var style = (Style)FindResource("Ext.Chip");
        foreach (var name in BatchRenameRules.Variables)
        {
            var chip = new Button { Content = name, Style = style, ToolTip = tips[name] };
            chip.Click += (_, _) => InsertVariable("{" + name + "}");
            VariableChips.Children.Add(chip);
        }
    }

    private void InsertVariable(string token)
    {
        var box = _insertTarget ?? ReplaceBox;
        var start = box.SelectionStart;
        box.SelectedText = token;
        box.Focus();
        box.Select(start + token.Length, 0);
    }

    private void InsertTarget_Focused(object sender, KeyboardFocusChangedEventArgs e) => _insertTarget = (TextBox)sender;

    private void FocusFirstField()
    {
        if (_showingResult) return;
        var box = Mode switch { RenameMode.Affix => PrefixBox, RenameMode.Format => TemplateBox, _ => FindBox };
        box.Focus();
        box.CaretIndex = box.Text.Length;
    }

    private void Mode_Checked(object sender, RoutedEventArgs e)
    {
        if (!_ready) return;
        SyncModePanels();
        FocusFirstField();
        SchedulePreview(immediate: true);
    }

    private void SyncModePanels()
    {
        var mode = Mode;
        ReplacePanel.Visibility = Show(mode == RenameMode.Replace);
        AffixPanel.Visibility = Show(mode == RenameMode.Affix);
        FormatPanel.Visibility = Show(mode == RenameMode.Format);
        PreserveCheck.Visibility = Show(mode == RenameMode.Format);
        IncludeExtensionCheck.Visibility = Show(mode != RenameMode.Format);
        _insertTarget = mode switch { RenameMode.Affix => PrefixBox, RenameMode.Format => TemplateBox, _ => ReplaceBox };
    }

    private static Visibility Show(bool visible) => visible ? Visibility.Visible : Visibility.Collapsed;

    private void Input_Changed(object sender, RoutedEventArgs e)
    {
        if (_ready) SchedulePreview();
    }

    private RenameRule ReadRule(out string? error)
    {
        error = null;
        var rule = new RenameRule
        {
            Mode = Mode,
            Find = FindBox.Text,
            ReplaceWith = ReplaceBox.Text,
            MatchCase = MatchCaseCheck.IsChecked == true,
            UseRegex = RegexCheck.IsChecked == true,
            Prefix = PrefixBox.Text,
            Suffix = SuffixBox.Text,
            Template = TemplateBox.Text,
            PreserveExtension = PreserveCheck.IsChecked != false,
            IncludeExtension = IncludeExtensionCheck.IsChecked == true,
        };
        RegexHint.Visibility = Show(rule.UseRegex);
        SequencePanel.Visibility = Show(rule.UsesSequence);
        if (!rule.UsesSequence) return rule;
        if (!TryReadInt(StartBox.Text, 0, 999999, out var start)) error = "起始序号要填 0 或正整数";
        if (!TryReadInt(DigitsBox.Text, 1, 6, out var digits)) error ??= "位数要在 1 到 6 之间";
        return rule with { StartNumber = start, Digits = digits };
    }

    // ---------- 预览 ----------

    private List<RenameSource> IncludedSources()
        => _rows.Where(row => row.IsIncluded).Select(row => row.Source).ToList();

    private void SchedulePreview(bool immediate = false)
    {
        _previewStale = true;
        _previewCancel?.Cancel();
        _debounce.Stop();
        if (immediate) _ = ComputePreviewAsync();
        else _debounce.Start();
    }

    private async Task ComputePreviewAsync()
    {
        _previewCancel?.Cancel();
        var cancel = _previewCancel = new CancellationTokenSource();
        var rule = ReadRule(out var error);
        var sources = IncludedSources();
        var lookup = _lookup ??= BatchRenameRules.SnapshotLookup();
        RenamePreview preview;
        if (error is not null) preview = new RenamePreview([], error);
        else
        {
            try
            {
                preview = await Task.Run(() =>
                {
                    // 同一份目录快照可能被前后两轮计算共用。
                    lock (lookup) return BatchRenameRules.Build(sources, rule, DateTime.Now, lookup, cancel.Token);
                }, cancel.Token);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
        if (_closed || cancel.IsCancellationRequested) return;

        _preview = preview;
        _previewStale = false;
        RuleErrorText.Text = preview.RuleError ?? "";
        RuleErrorText.Visibility = Show(preview.RuleError is not null);

        var byPath = preview.Rows.ToDictionary(row => row.Item.SourcePath, StringComparer.OrdinalIgnoreCase);
        foreach (var row in _rows)
        {
            row.Apply(byPath.GetValueOrDefault(row.SourcePath));
        }
        if (ConflictFilter.IsChecked == true)
        {
            if (preview.ErrorCount == 0) ConflictFilter.IsChecked = false;
            ShowRows();
        }
        UpdateSummary();

        if (_runWhenReady)
        {
            _runWhenReady = false;
            _ = RenameAsync();
        }
    }

    private void UpdateSummary()
    {
        var errors = _preview?.ErrorCount ?? 0;
        var count = _preview?.RenameCount ?? 0;
        ConflictBar.Visibility = Show(errors > 0);
        ConflictText.Text = $"{errors} 项有冲突";
        SummaryText.Visibility = Show(errors == 0);
        var included = _rows.Count(row => row.IsIncluded);
        SummaryText.Text = _busy ? "正在重命名…"
            : _rows.Count == 0 || _preview?.RuleError is not null ? ""
            : included == 0 ? "请至少勾选一项"
            : count == 0 ? "名称没有变化"
            : included > count ? $"{included - count} 项不变"
            : "";
        RenameButton.Content = count > 0 && errors == 0 ? $"重命名 {count} 项" : "重命名";
        RenameButton.IsEnabled = !_busy && errors == 0 && count > 0;
        AllCheck.IsChecked = included == 0 ? false : included == _rows.Count ? true : null;
    }

    private void ShowRows()
    {
        var selected = PreviewList.SelectedItem;
        PreviewList.ItemsSource = ConflictFilter.IsChecked == true
            ? _rows.Where(row => row.HasError).ToList()
            : _rows.ToList();
        if (selected is not null) PreviewList.SelectedItem = selected;

        var empty = _rows.Count == 0 && _pendingLoads == 0;
        EmptyState.Visibility = Show(empty);
        ListHeader.Visibility = Show(_rows.Count > 0);
        AddButton.Visibility = Show(!empty);
        EmptyAddAllButton.Visibility = Show(_folder is not null);
        UpdateTarget();
    }

    private void UpdateTarget()
    {
        var parents = ExtensionContextLogic.ParentsOf(_rows.Select(row => row.SourcePath));
        var folder = parents.Count == 1 ? parents[0] : _folder ?? parents.FirstOrDefault();
        var detail = _rows.Count == 0 ? null
            : parents.Count > 1 ? $"{_rows.Count} 项，来自 {parents.Count} 个目录"
            : $"{_rows.Count} 项";
        _owner.SetTarget(folder, detail);
    }

    // ---------- 增删项目 ----------

    private async Task LoadAsync(IReadOnlyList<string> paths, bool replace)
    {
        var version = replace ? ++_loadVersion : _loadVersion;
        if (replace)
        {
            _rows = new List<RenameRow>();
            _preview = null;
            ConflictFilter.IsChecked = false;
        }
        if (paths.Count > 0)
        {
            _pendingLoads++;
            ShowRows();
            var sources = await Task.Run(() => paths.Select(RenameSource.Read).ToList());
            _pendingLoads--;
            if (_closed) return;
            if (version == _loadVersion)
            {
                var known = _rows.Select(row => row.SourcePath).ToHashSet(StringComparer.OrdinalIgnoreCase);
                foreach (var source in sources)
                {
                    if (known.Add(source.Path)) _rows.Add(new RenameRow(source, OnRowToggled));
                }
                _rows = BatchRenameRules.Sort(_rows, row => row.Source, _sort);
            }
        }
        _lookup = null;
        ShowRows();
        UpdateSummary();
        SchedulePreview(immediate: true);
    }

    private void OnRowToggled()
    {
        if (_bulkToggle) return;
        SchedulePreview(immediate: true);
    }

    private bool _bulkToggle;

    private void SetIncluded(Func<RenameRow, bool> included)
    {
        _bulkToggle = true;
        foreach (var row in _rows) row.IsIncluded = included(row);
        _bulkToggle = false;
        SchedulePreview(immediate: true);
    }

    private void AllCheck_Click(object sender, RoutedEventArgs e)
    {
        var visible = (PreviewList.ItemsSource as List<RenameRow> ?? _rows).ToHashSet();
        var include = !visible.All(row => row.IsIncluded);
        SetIncluded(row => visible.Contains(row) ? include : row.IsIncluded);
    }

    private void AddMenu_Click(object sender, RoutedEventArgs e)
    {
        var menu = new ContextMenu
        {
            PlacementTarget = AddButton,
            Placement = System.Windows.Controls.Primitives.PlacementMode.Top,
        };
        var all = new MenuItem { Header = "当前目录的全部文件", IsEnabled = _folder is not null };
        all.Click += AddAll_Click;
        var pick = new MenuItem { Header = "选择文件…" };
        pick.Click += AddFiles_Click;
        var clear = new MenuItem { Header = "移除未勾选的项", IsEnabled = _rows.Any(row => !row.IsIncluded) };
        clear.Click += (_, _) =>
        {
            _rows = _rows.Where(row => row.IsIncluded).ToList();
            ShowRows();
            UpdateSummary();
        };
        menu.Items.Add(all);
        menu.Items.Add(pick);
        menu.Items.Add(new Separator());
        menu.Items.Add(clear);
        menu.IsOpen = true;
    }

    private void AddFiles_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Title = "添加要重命名的文件",
            Multiselect = true,
            CheckFileExists = true,
            Filter = "所有文件 (*.*)|*.*",
        };
        if (_folder is { } folder) dialog.InitialDirectory = folder;
        if (dialog.ShowDialog(_owner.OwnerWindow) == true) _ = LoadAsync(dialog.FileNames, replace: false);
    }

    private async void AddAll_Click(object sender, RoutedEventArgs e)
    {
        if (_folder is not { } folder) return;
        var version = _loadVersion;
        try
        {
            var files = await Task.Run(() => Directory.GetFiles(folder, "*", new EnumerationOptions
            {
                IgnoreInaccessible = true,
                AttributesToSkip = FileAttributes.Hidden | FileAttributes.System,
            }));
            if (_closed || version != _loadVersion) return;
            if (files.Length == 0) _owner.ShowFeedback("这个目录里没有文件。");
            else await LoadAsync(files, replace: false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            _owner.ShowFeedback($"无法读取目录：{ex.Message}", ExtensionFeedbackKind.Error);
        }
    }

    // ---------- 拖入文件 ----------

    private bool CanAcceptDrop(DragEventArgs e)
        => !_busy && !_showingResult && e.Data.GetDataPresent(DataFormats.FileDrop);

    private void Page_DragOver(object sender, DragEventArgs e)
    {
        var accept = CanAcceptDrop(e);
        // 用 Link/Copy，避免来源把文件当成被移走。
        e.Effects = !accept ? DragDropEffects.None
            : e.AllowedEffects.HasFlag(DragDropEffects.Link) ? DragDropEffects.Link
            : e.AllowedEffects & DragDropEffects.Copy;
        DropOverlay.Visibility = Show(accept);
        e.Handled = true;
    }

    private void Page_DragLeave(object sender, DragEventArgs e)
    {
        var point = e.GetPosition(this);
        if (point.X <= 0 || point.Y <= 0 || point.X >= ActualWidth || point.Y >= ActualHeight)
            DropOverlay.Visibility = Visibility.Collapsed;
    }

    private void Page_Drop(object sender, DragEventArgs e)
    {
        DropOverlay.Visibility = Visibility.Collapsed;
        if (!CanAcceptDrop(e) || e.Data.GetData(DataFormats.FileDrop) is not string[] paths) return;
        e.Effects = e.AllowedEffects.HasFlag(DragDropEffects.Link) ? DragDropEffects.Link
            : e.AllowedEffects & DragDropEffects.Copy;
        e.Handled = true;
        _ = LoadAsync(paths, replace: false);
    }

    // ---------- 排序 ----------

    private void Page_SizeChanged(object sender, SizeChangedEventArgs e)
        => RuleColumn.Width = new GridLength(e.NewSize.Width < 800 ? 240 : 272);

    /// <summary>窗口窄时排序控件横跨表头，列名合成一个。</summary>
    private void ListHeader_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        var narrow = e.NewSize.Width < 500;
        Grid.SetColumn(SortDock, narrow ? 1 : 3);
        Grid.SetColumnSpan(SortDock, narrow ? 3 : 1);
        NewNameHeader.Visibility = Show(!narrow);
        OldNameHeader.Text = narrow ? "原名称 → 新名称" : "原名称";
    }

    private void Sort_Checked(object sender, RoutedEventArgs e)
    {
        if (!_ready) return;
        _sort = ReferenceEquals(sender, SortModified) ? RenameSort.Modified
            : ReferenceEquals(sender, SortManual) ? RenameSort.Manual : RenameSort.Name;
        if (_sort == RenameSort.Manual) return;
        _rows = BatchRenameRules.Sort(_rows, row => row.Source, _sort);
        ShowRows();
        SchedulePreview(immediate: true);
    }

    private void MoveRow(RenameRow row, int insertBefore)
    {
        var from = _rows.IndexOf(row);
        if (from < 0 || insertBefore == from || insertBefore == from + 1) return;
        BatchRenameRules.Move(_rows, from, insertBefore);
        _sort = RenameSort.Manual;
        SortManual.IsChecked = true;
        ShowRows();
        PreviewList.SelectedItem = row;
        PreviewList.ScrollIntoView(row);
        SchedulePreview(immediate: true);
    }

    private RenameRow? _dragRow;
    private RenameRow? _dropRow;
    private Point _dragStart;
    private bool _dragging;
    private int _dropIndex;

    private static T? Ancestor<T>(object source) where T : DependencyObject
    {
        for (var node = source as DependencyObject; node is not null;
             node = node is Visual ? VisualTreeHelper.GetParent(node) : LogicalTreeHelper.GetParent(node))
        {
            if (node is T match) return match;
        }
        return null;
    }

    private void List_MouseDown(object sender, MouseButtonEventArgs e)
    {
        _dragRow = null;
        if (_busy || ConflictFilter.IsChecked == true || Ancestor<CheckBox>(e.OriginalSource) is not null) return;
        _dragRow = Ancestor<ListBoxItem>(e.OriginalSource)?.DataContext as RenameRow;
        _dragStart = e.GetPosition(PreviewList);
    }

    private void List_MouseMove(object sender, MouseEventArgs e)
    {
        if (_dragRow is null || e.LeftButton != MouseButtonState.Pressed) return;
        var point = e.GetPosition(PreviewList);
        if (!_dragging)
        {
            if (Math.Abs(point.Y - _dragStart.Y) < 6) return;
            _dragging = true;
            _dropIndex = _rows.IndexOf(_dragRow);
            PreviewList.CaptureMouse();
        }
        e.Handled = true;

        var scroll = FindScroll(PreviewList);
        if (point.Y < 16) scroll?.LineUp();
        else if (point.Y > PreviewList.ActualHeight - 16) scroll?.LineDown();

        var probe = new Point(Math.Clamp(point.X, 20, Math.Max(20, PreviewList.ActualWidth - 30)),
            Math.Clamp(point.Y, 2, Math.Max(2, PreviewList.ActualHeight - 2)));
        var container = PreviewList.InputHitTest(probe) is { } hit ? Ancestor<ListBoxItem>(hit) : null;
        if (container?.DataContext is not RenameRow target) return;
        var below = e.GetPosition(container).Y > container.ActualHeight / 2;
        ClearDropMark();
        _dropRow = target;
        _dropIndex = _rows.IndexOf(target) + (below ? 1 : 0);
        if (below) target.DropBelow = true;
        else target.DropAbove = true;
    }

    private void List_MouseUp(object sender, MouseButtonEventArgs e)
    {
        var row = _dragging ? _dragRow : null;
        var index = _dropIndex;
        EndDrag();
        if (row is null) return;
        e.Handled = true;
        MoveRow(row, index);
    }

    private void List_LostCapture(object sender, MouseEventArgs e)
    {
        if (_dragging && ReferenceEquals(e.OriginalSource, PreviewList)) EndDrag();
    }

    private void ClearDropMark()
    {
        if (_dropRow is null) return;
        _dropRow.DropAbove = _dropRow.DropBelow = false;
        _dropRow = null;
    }

    private void EndDrag()
    {
        var wasDragging = _dragging;
        _dragging = false;
        _dragRow = null;
        ClearDropMark();
        if (wasDragging && PreviewList.IsMouseCaptured) PreviewList.ReleaseMouseCapture();
    }

    private static ScrollViewer? FindScroll(DependencyObject parent)
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if ((child as ScrollViewer ?? FindScroll(child)) is { } found) return found;
        }
        return null;
    }

    private void List_KeyDown(object sender, KeyEventArgs e)
    {
        if (_busy || PreviewList.SelectedItem is not RenameRow row) return;
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        if (key == Key.Space && Keyboard.Modifiers == ModifierKeys.None)
        {
            row.IsIncluded = !row.IsIncluded;
            e.Handled = true;
        }
        else if (Keyboard.Modifiers == ModifierKeys.Alt && key is Key.Up or Key.Down
                 && ConflictFilter.IsChecked != true)
        {
            var index = _rows.IndexOf(row);
            MoveRow(row, key == Key.Up ? Math.Max(0, index - 1) : Math.Min(_rows.Count, index + 2));
            PreviewList.UpdateLayout();
            (PreviewList.ItemContainerGenerator.ContainerFromItem(row) as ListBoxItem)?.Focus();
            e.Handled = true;
        }
        else if (key == Key.Delete && Keyboard.Modifiers == ModifierKeys.None)
        {
            var index = PreviewList.SelectedIndex;
            _rows = _rows.Where(other => other != row).ToList();
            ShowRows();
            if (PreviewList.Items.Count > 0)
            {
                PreviewList.SelectedIndex = Math.Min(index, PreviewList.Items.Count - 1);
                PreviewList.UpdateLayout();
                (PreviewList.ItemContainerGenerator.ContainerFromIndex(PreviewList.SelectedIndex) as ListBoxItem)?.Focus();
            }
            SchedulePreview(immediate: true);
            e.Handled = true;
        }
    }

    // ---------- 冲突 ----------

    private void ConflictFilter_Click(object sender, RoutedEventArgs e) => ShowRows();

    private async void SkipConflicts_Click(object sender, RoutedEventArgs e)
    {
        var rule = ReadRule(out var error);
        if (error is not null) return;
        var sources = IncludedSources();
        var lookup = _lookup ??= BatchRenameRules.SnapshotLookup();
        SkipConflictsButton.IsEnabled = false;
        var skips = await Task.Run(() =>
        {
            lock (lookup) return BatchRenameRules.FindSkips(sources, rule, DateTime.Now, lookup);
        });
        SkipConflictsButton.IsEnabled = true;
        if (_closed) return;
        ConflictFilter.IsChecked = false;
        SetIncluded(row => row.IsIncluded && !skips.Contains(row.SourcePath));
        ShowRows();
        _owner.ShowFeedback($"已跳过 {skips.Count} 项", ExtensionFeedbackKind.Info, "恢复", () =>
        {
            _owner.ClearFeedback();
            SetIncluded(row => row.IsIncluded || skips.Contains(row.SourcePath));
        });
    }

    // ---------- 执行 ----------

    private void Rename_Click(object sender, RoutedEventArgs e) => _ = RenameAsync();

    private void SetBusy(bool busy)
    {
        _busy = busy;
        RulePane.IsEnabled = AddButton.IsEnabled = PreviewList.IsEnabled = ListHeader.IsEnabled = !busy;
        ConflictBar.IsEnabled = ContinueButton.IsEnabled = UndoButton.IsEnabled = DoneButton.IsEnabled = !busy;
        UndoText.Text = busy && _showingResult ? "正在撤销…" : "撤销";
        UpdateSummary();
    }

    private async Task RenameAsync()
    {
        if (_busy || _showingResult) return;
        if (_previewStale)
        {
            // 刚输完就按 Ctrl+Enter：等这一轮预览算完再执行。
            _runWhenReady = true;
            if (_debounce.IsEnabled) SchedulePreview(immediate: true);
            return;
        }
        if (_preview is not { RuleError: null, ErrorCount: 0, RenameCount: > 0 } preview) return;

        var items = preview.Rows.Select(row => row.Item).Where(item => item.Changed).ToList();
        var ordered = BatchRenameRules.ExecutionOrder(items);
        _owner.ClearFeedback();
        SetBusy(true);
        Exception?[] outcomes;
        try
        {
            outcomes = await BatchRenameRunner.RenameAsync(ordered);
        }
        catch (Exception ex)
        {
            AppStorage.Log($"Batch rename failed: {ex}");
            SetBusy(false);
            _owner.ShowFeedback($"重命名失败：{ex.Message}", ExtensionFeedbackKind.Error);
            return;
        }

        var failures = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var moved = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < ordered.Count; i++)
        {
            if (outcomes[i] is { } failure) failures[ordered[i].SourcePath] = BatchRenameRunner.Describe(failure);
            else moved[ordered[i].SourcePath] = BatchRenameRunner.TargetOf(ordered[i]);
        }

        // 子项先改、父目录后改，按执行顺序逐个套用。
        foreach (var item in ordered)
        {
            if (moved.TryGetValue(item.SourcePath, out var target)) Repath(item.SourcePath, target);
        }
        var results = items.Select(item => new ResultRow(item.OldName, item.NewName,
            failures.GetValueOrDefault(item.SourcePath))).OrderByDescending(row => row.Failed).ToList();

        if (moved.Count > 0) _owner.RequestRefresh(ExtensionContextLogic.ParentsOf(moved.Keys));
        await RefreshHistoryAsync();
        SetBusy(false);
        _statusAfterClose = moved.Count > 0 ? $"已重命名 {moved.Count} 项" : null;
        ShowResult(failures.Count == 0 ? $"已重命名 {moved.Count} 项"
                : moved.Count == 0 ? $"{failures.Count} 项未能重命名"
                : $"已重命名 {moved.Count} 项，{failures.Count} 项失败",
            results, undo: false, canUndo: moved.Count > 0);
    }

    private void Repath(string from, string to)
    {
        foreach (var row in _rows)
        {
            var path = row.SourcePath;
            if (string.Equals(path, from, StringComparison.OrdinalIgnoreCase)) row.MoveTo(to);
            else if (path.StartsWith(from + "\\", StringComparison.OrdinalIgnoreCase)) row.MoveTo(to + path[from.Length..]);
        }
    }

    private async Task RefreshHistoryAsync()
    {
        _history = await Task.Run(AppStorage.LoadRenameHistory);
        var available = _history is { Items.Count: > 0 };
        UndoLastButton.Visibility = Show(available);
        if (!available) return;
        UndoLastText.Text = $"撤销上次重命名（{_history!.Items.Count} 项）";
        UndoLastButton.ToolTip = $"{_history.At:yyyy-MM-dd HH:mm} 执行";
    }

    private void UndoLast_Click(object sender, RoutedEventArgs e) => _ = UndoAsync();

    private void Undo_Click(object sender, RoutedEventArgs e) => _ = UndoAsync();

    private async Task UndoAsync()
    {
        if (_busy || _history is not { Items.Count: > 0 } history) return;
        var fromResult = _showingResult;
        _owner.ClearFeedback();
        SetBusy(true);
        RenameUndoResult result;
        try
        {
            result = await BatchRenameRunner.UndoAsync(history);
        }
        catch (Exception ex)
        {
            AppStorage.Log($"Batch rename undo failed: {ex}");
            SetBusy(false);
            _owner.ShowFeedback($"撤销失败：{ex.Message}", ExtensionFeedbackKind.Error);
            return;
        }

        foreach (var item in Enumerable.Reverse(history.Items))
        {
            if (result.Restored.TryGetValue(item.NewPath, out var old)) Repath(item.NewPath, old);
        }
        if (result.Restored.Count > 0)
        {
            _owner.RequestRefresh(ExtensionContextLogic.ParentsOf(
                result.Restored.Values.Concat(result.Restored.Keys)));
        }
        await RefreshHistoryAsync();
        SetBusy(false);
        _statusAfterClose = null;

        if (result.Failures.Count == 0)
        {
            // 全部还原后回到编辑，方便改规则再来一次。
            LeaveResult();
            await ReloadRowsAsync();
            _owner.ShowFeedback($"已撤销 {result.Restored.Count} 项，名称已还原", ExtensionFeedbackKind.Success);
            return;
        }

        var rows = result.Failures
            .Select(f => new ResultRow(Path.GetFileName(f.Item.NewPath), Path.GetFileName(f.Item.OldPath), f.Reason))
            .Concat(result.Restored.Select(pair =>
                new ResultRow(Path.GetFileName(pair.Key), Path.GetFileName(pair.Value), null)))
            .ToList();
        ShowResult($"已撤销 {result.Restored.Count} 项，{result.Failures.Count} 项未能撤销", rows, undo: true, canUndo: true);
        if (!fromResult) _lookup = null;
    }

    private void ShowResult(string title, List<ResultRow> rows, bool undo, bool canUndo)
    {
        _debounce.Stop();
        _previewCancel?.Cancel();
        _runWhenReady = false;
        _showingResult = true;
        var failed = rows.Any(row => row.Failed);
        ResultIcon.Kind = failed ? LucideIconKind.TriangleAlert : LucideIconKind.Check;
        ResultIcon.SetResourceReference(LucideIcon.ForegroundProperty,
            failed ? "FileTabs.DangerBrush" : "FileTabs.SuccessBrush");
        ResultTitle.Text = title;
        ResultOldHeader.Text = undo ? "当前名称" : "原名称";
        ResultNewHeader.Text = undo ? "还原为" : "新名称";
        ResultList.ItemsSource = rows;
        UndoButton.Visibility = Show(canUndo);
        UndoText.Text = undo ? "重试" : "撤销";
        EditView.Visibility = Visibility.Collapsed;
        ResultView.Visibility = Visibility.Visible;
        UpdateTarget();
        Dispatcher.BeginInvoke(DispatcherPriority.Input, () => DoneButton.Focus());
    }

    private void LeaveResult()
    {
        _showingResult = false;
        _statusAfterClose = null;
        ResultList.ItemsSource = null;
        ResultView.Visibility = Visibility.Collapsed;
        EditView.Visibility = Visibility.Visible;
    }

    private async void Continue_Click(object sender, RoutedEventArgs e)
    {
        LeaveResult();
        // 清掉刚用过的替换和前后缀，免得同一批文件被顺手套第二遍。
        _ready = false;
        FindBox.Text = ReplaceBox.Text = PrefixBox.Text = SuffixBox.Text = "";
        _ready = true;
        await ReloadRowsAsync();
        FocusFirstField();
    }

    private async Task ReloadRowsAsync()
    {
        var version = ++_loadVersion;
        var rows = _rows.ToList();
        var sources = await Task.Run(() => rows.Select(row => RenameSource.Read(row.SourcePath)).ToList());
        if (_closed || version != _loadVersion) return;
        for (var i = 0; i < rows.Count; i++) rows[i].Source = sources[i];
        _rows = BatchRenameRules.Sort(rows, row => row.Source, _sort);
        _lookup = null;
        ShowRows();
        SchedulePreview(immediate: true);
    }

    private void Done_Click(object sender, RoutedEventArgs e)
    {
        if (_statusAfterClose is { } message && _history is { Items.Count: > 0 } history)
        {
            var owner = _owner;
            owner.ShowStatus(message, "撤销", async () =>
            {
                try
                {
                    var current = await Task.Run(AppStorage.LoadRenameHistory);
                    if (current is null || current.At != history.At)
                    {
                        owner.ShowStatus("这次重命名已经无法撤销");
                        return;
                    }
                    var result = await BatchRenameRunner.UndoAsync(current);
                    owner.RequestRefresh(ExtensionContextLogic.ParentsOf(result.Restored.Values));
                    owner.ShowStatus(result.Failures.Count == 0
                        ? $"已撤销 {result.Restored.Count} 项重命名"
                        : $"已撤销 {result.Restored.Count} 项，{result.Failures.Count} 项未能撤销：{result.Failures[0].Reason}");
                }
                catch (Exception ex)
                {
                    owner.ShowStatus($"撤销失败：{ex.Message}");
                }
            });
        }
        _owner.CloseHost();
    }

    // ---------- 行模型 ----------

    private sealed record ResultRow(string OldName, string NewName, string? Error)
    {
        public bool Failed => Error is not null;
        public override string ToString() => $"{OldName} → {NewName} {Error}";
    }

    private sealed class RenameRow : INotifyPropertyChanged
    {
        private readonly Action _toggled;
        private RenameSource _source;
        private bool _included = true;
        private bool _dropAbove, _dropBelow;
        private RenamePreviewRow? _preview;

        public RenameRow(RenameSource source, Action toggled)
        {
            _source = source;
            _toggled = toggled;
        }

        public RenameSource Source
        {
            get => _source;
            set { _source = value; Notify(null); }
        }

        public void MoveTo(string path) => Source = _source with { Path = path, Name = Path.GetFileName(path) };

        public string SourcePath => _source.Path;
        public string OldName => _source.Name;
        public string NewName => _preview?.Item.NewName ?? "";
        public bool HasNewName => NewName.Length > 0;
        public string? Error => _included ? _preview?.Item.Error : null;
        public bool HasError => Error is not null;
        public bool IsMuted => !_included || _preview is null || (!_preview.Item.Changed && !HasError);

        public IReadOnlyList<RenameSegment> Segments => !_included ? [new RenameSegment("跳过", false)]
            : _preview is null ? [new RenameSegment(OldName, false)]
            : _preview.Segments;

        public bool IsIncluded
        {
            get => _included;
            set
            {
                if (_included == value) return;
                _included = value;
                Notify(null);
                _toggled();
            }
        }

        public bool DropAbove { get => _dropAbove; set => Set(ref _dropAbove, value); }
        public bool DropBelow { get => _dropBelow; set => Set(ref _dropBelow, value); }

        public void Apply(RenamePreviewRow? preview)
        {
            _preview = preview;
            Notify(null);
        }

        public event PropertyChangedEventHandler? PropertyChanged;

        private void Set(ref bool field, bool value, [CallerMemberName] string? name = null)
        {
            if (field == value) return;
            field = value;
            Notify(name);
        }

        private void Notify(string? name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }
}
