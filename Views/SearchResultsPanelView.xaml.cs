using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;
using UserControl = System.Windows.Controls.UserControl;

namespace FileTabs;

public partial class SearchResultsPanelView : UserControl
{
    public SearchResultsPanelView() => InitializeComponent();

    private MainWindow? Owner => Window.GetWindow(this) as MainWindow;

    private void SearchPanelClose_Click(object sender, RoutedEventArgs e)
        => Owner?.SearchPanelClose_Click(sender, e);

    private void SearchTypeFilter_Changed(object sender, RoutedEventArgs e)
        => Owner?.SearchTypeFilter_Changed(sender, e);

    private void SearchScopeButton_Click(object sender, RoutedEventArgs e)
        => Owner?.SearchScopeButton_Click(sender, e);

    private void SearchResults_PreviewMouseDown(object sender, MouseButtonEventArgs e)
        => Owner?.SearchResults_PreviewMouseDown(sender, e);

    private void SearchResults_PreviewKeyDown(object sender, KeyEventArgs e)
        => Owner?.SearchResults_PreviewKeyDown(sender, e);

    private void SearchResultOpen_Click(object sender, RoutedEventArgs e)
        => Owner?.SearchResultOpen_Click(sender, e);

    private void SearchResultOpenContaining_Click(object sender, RoutedEventArgs e)
        => Owner?.SearchResultOpenContaining_Click(sender, e);

    private void SearchResultCopyPath_Click(object sender, RoutedEventArgs e)
        => Owner?.SearchResultCopyPath_Click(sender, e);

    private void OpenEverything_Click(object sender, MouseButtonEventArgs e)
        => Owner?.OpenEverything_Click(sender, e);

    private void LearnEverything_Click(object sender, MouseButtonEventArgs e)
        => Owner?.LearnEverything_Click(sender, e);

    private void LocalSearchDismiss_Changed(object sender, RoutedEventArgs e)
        => Owner?.LocalSearchDismiss_Changed(sender, e);

    private void LocalSearchStop_Click(object sender, RoutedEventArgs e)
        => Owner?.LocalSearchStop_Click(sender, e);
}
