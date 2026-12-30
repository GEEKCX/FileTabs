using System.Collections.Generic;
using System.Windows;
using System.Windows.Input;
// WinForms (UseWindowsForms) and WPF both define these; WPF wins here.
using KeyEventArgs = System.Windows.Input.KeyEventArgs;

namespace FileTabs;

/// <summary>
/// 统一命令面板：一个输入框聚合窗口命令、扩展功能、命名工作区、已开标签
/// 与最近访问。窗口只负责筛选与选中，执行动作由宿主 MainWindow 注入
/// （面板不直接操作标签或 shell 视图，执行路径与快捷键完全共用）。
/// </summary>
public partial class CommandPaletteWindow : Window
{
    private readonly IReadOnlyList<CommandPaletteItem> _items;
    private readonly Action<CommandPaletteItem> _activate;
    private readonly bool _keepOrder;
    private readonly int _initialIndex;

    /// <summary>再按一次打开面板的快捷键时关闭面板。</summary>
    internal Func<ModifierKeys, Key, bool>? IsToggleKey { get; set; }

    public CommandPaletteWindow(
        IReadOnlyList<CommandPaletteItem> items, Action<CommandPaletteItem> activate,
        string? initialQuery = null, string? scopeTitle = null, int initialIndex = 0)
    {
        _items = items;
        _activate = activate;
        _keepOrder = scopeTitle is not null;
        _initialIndex = initialIndex;
        InitializeComponent();
        if (scopeTitle is not null)
        {
            Title = scopeTitle;
            System.Windows.Automation.AutomationProperties.SetName(QueryBox, scopeTitle);
        }
        PreviewKeyDown += (_, e) =>
        {
            var key = e.Key == Key.System ? e.SystemKey : e.Key;
            if (e.IsRepeat || IsToggleKey?.Invoke(e.KeyboardDevice.Modifiers, key) != true) return;
            e.Handled = true;
            Close();
        };
        if (!string.IsNullOrEmpty(initialQuery)) QueryBox.Text = initialQuery;
        RefreshResults();
        Loaded += (_, _) =>
        {
            QueryBox.Focus();
            if (ResultList.SelectedItem is { } selected) ResultList.ScrollIntoView(selected);
        };
    }

    private void RefreshResults()
    {
        var filtered = CommandPaletteLogic.Filter(_items, QueryBox.Text, _keepOrder);
        ResultList.ItemsSource = filtered;
        ResultList.SelectedIndex = filtered.Count == 0 ? -1
            : string.IsNullOrEmpty(QueryBox.Text) ? Math.Clamp(_initialIndex, 0, filtered.Count - 1)
            : 0;
        var prefix = _keepOrder ? Title + " · " : string.Empty;
        HintText.Text = prefix + (filtered.Count == 0
            ? "没有匹配项。Esc 关闭。"
            : $"共 {filtered.Count} 项 · Enter 执行 · ↑↓ 选择 · Esc 关闭");
    }

    private void QueryBox_TextChanged(
        object sender, System.Windows.Controls.TextChangedEventArgs e)
        => RefreshResults();

    private void QueryBox_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Escape:
                Close();
                e.Handled = true;
                break;
            case Key.Enter:
                Execute(ResultList.SelectedItem as CommandPaletteItem);
                e.Handled = true;
                break;
            case Key.Down:
                MoveSelection(1);
                e.Handled = true;
                break;
            case Key.Up:
                MoveSelection(-1);
                e.Handled = true;
                break;
            case Key.PageDown:
                MoveSelection(6);
                e.Handled = true;
                break;
            case Key.PageUp:
                MoveSelection(-6);
                e.Handled = true;
                break;
        }
    }

    /// <summary>
    /// 鼠标点过结果项后焦点会落到列表上，QueryBox 的 PreviewKeyDown 不再
    /// 触发；这里补上 Enter / Esc，键盘用户在"点一下再回车"时不会失效。
    /// </summary>
    private void ResultList_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            Execute(ResultList.SelectedItem as CommandPaletteItem);
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            Close();
            e.Handled = true;
        }
    }

    private void MoveSelection(int delta)
    {
        if (ResultList.Items.Count == 0) return;
        var index = ResultList.SelectedIndex < 0 ? 0 : ResultList.SelectedIndex + delta;
        ResultList.SelectedIndex = Math.Clamp(index, 0, ResultList.Items.Count - 1);
        ResultList.ScrollIntoView(ResultList.SelectedItem);
    }

    private void ResultList_MouseDoubleClick(object sender, MouseButtonEventArgs e)
        => Execute(ResultList.SelectedItem as CommandPaletteItem);

    private void Execute(CommandPaletteItem? item)
    {
        if (item is null) return;
        // 执行时先关面板：被执行的命令可能打开对话框或导航并激活主窗口，
        // 面板若还开着会挡住主窗口。
        Close();
        _activate(item);
    }
}
