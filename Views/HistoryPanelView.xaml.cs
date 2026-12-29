using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;
using UserControl = System.Windows.Controls.UserControl;

namespace FileTabs;

public partial class HistoryPanelView : UserControl
{
    public HistoryPanelView() => InitializeComponent();

    private MainWindow? Owner => Window.GetWindow(this) as MainWindow;

    private void HistoryPageClose_Click(object sender, RoutedEventArgs e)
        => Owner?.HistoryPageClose_Click(sender, e);

    private void HistorySearchBox_TextChanged(object sender, TextChangedEventArgs e)
        => Owner?.HistorySearchBox_TextChanged(sender, e);

    private void HistorySearchBox_KeyDown(object sender, KeyEventArgs e)
        => Owner?.HistorySearchBox_KeyDown(sender, e);

    private void HistoryItems_PreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
        => Owner?.HistoryItems_PreviewMouseLeftButtonUp(sender, e);

    private void HistoryItems_PreviewKeyDown(object sender, KeyEventArgs e)
        => Owner?.HistoryItems_PreviewKeyDown(sender, e);
}
