using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using Button = System.Windows.Controls.Button;
using CheckBox = System.Windows.Controls.CheckBox;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;
using ListBox = System.Windows.Controls.ListBox;
using ProgressBar = System.Windows.Controls.ProgressBar;

namespace FileTabs;

public partial class MainWindow
{
    private SplitPaneView? _splitPaneView;
    private HistoryPanelView? _historyPanelView;
    private SearchResultsPanelView? _searchResultsPanelView;

    internal bool SplitPaneCreated => _splitPaneView is not null;
    internal bool HistoryPanelCreated => _historyPanelView is not null;
    internal bool SearchPanelCreated => _searchResultsPanelView is not null;

    internal SplitPaneView EnsureSplitPane()
    {
        if (_splitPaneView is not null) return _splitPaneView;
        _splitPaneView = new SplitPaneView();
        SplitPaneHost.Children.Add(_splitPaneView);
        AppStorage.Log("deferred-ui split created");
        return _splitPaneView;
    }

    internal HistoryPanelView EnsureHistoryPanel()
    {
        if (_historyPanelView is not null) return _historyPanelView;
        _historyPanelView = new HistoryPanelView();
        HistoryPanel.Child = _historyPanelView;
        AppStorage.Log("deferred-ui history created");
        return _historyPanelView;
    }

    internal SearchResultsPanelView EnsureSearchPanel()
    {
        if (_searchResultsPanelView is not null) return _searchResultsPanelView;
        _searchResultsPanelView = new SearchResultsPanelView();
        SearchResultsPanel.Child = _searchResultsPanelView;
        AppStorage.Log("deferred-ui search created");
        return _searchResultsPanelView;
    }

    internal ColumnDefinition SplitLeftColumn => EnsureSplitPane().SplitLeftColumn;
    internal ColumnDefinition SplitSplitterColumn => EnsureSplitPane().SplitSplitterColumn;
    internal ColumnDefinition SplitRightColumn => EnsureSplitPane().SplitRightColumn;
    internal Border SplitLeftFrame => EnsureSplitPane().SplitLeftFrame;
    internal Grid SplitLeftPane => EnsureSplitPane().SplitLeftPane;
    internal GridSplitter SplitPaneSplitter => EnsureSplitPane().SplitPaneSplitter;
    internal Border SplitRightFrame => EnsureSplitPane().SplitRightFrame;
    internal Border SecondaryNavBar => EnsureSplitPane().SecondaryNavBar;
    internal Button SecondaryBackButton => EnsureSplitPane().SecondaryBackButton;
    internal Button SecondaryForwardButton => EnsureSplitPane().SecondaryForwardButton;
    internal Button SecondaryUpButton => EnsureSplitPane().SecondaryUpButton;
    internal Button SecondaryRefreshButton => EnsureSplitPane().SecondaryRefreshButton;
    internal Border SecondaryPathArea => EnsureSplitPane().SecondaryPathArea;
    internal TextBlock SecondaryPathText => EnsureSplitPane().SecondaryPathText;
    internal Wpf.Ui.Controls.TextBox SecondaryPathBox => EnsureSplitPane().SecondaryPathBox;
    internal Grid SplitRightPane => EnsureSplitPane().SplitRightPane;

    internal Wpf.Ui.Controls.TextBox HistorySearchBox => EnsureHistoryPanel().HistorySearchBox;
    internal ListBox HistoryItems => EnsureHistoryPanel().HistoryItems;
    internal TextBlock HistoryEmptyHint => EnsureHistoryPanel().HistoryEmptyHint;

    internal TextBlock SearchResultCount => EnsureSearchPanel().SearchResultCount;
    internal TextBlock OpenEverythingLink => EnsureSearchPanel().OpenEverythingLink;
    internal Border LocalSearchHint => EnsureSearchPanel().LocalSearchHint;
    internal TextBlock LocalSearchHintText => EnsureSearchPanel().LocalSearchHintText;
    internal CheckBox LocalSearchDismissCheck => EnsureSearchPanel().LocalSearchDismissCheck;
    internal Border LocalSearchProgress => EnsureSearchPanel().LocalSearchProgress;
    internal Button LocalSearchStopButton => EnsureSearchPanel().LocalSearchStopButton;
    internal TextBlock LocalSearchStatusText => EnsureSearchPanel().LocalSearchStatusText;
    internal ProgressBar LocalSearchProgressBar => EnsureSearchPanel().LocalSearchProgressBar;
    internal WrapPanel SearchTypePanel => EnsureSearchPanel().SearchTypePanel;
    internal Button SearchScopeButton => EnsureSearchPanel().SearchScopeButton;
    internal TextBlock SearchScopeText => EnsureSearchPanel().SearchScopeText;
    internal ListBox SearchResults => EnsureSearchPanel().SearchResults;

    internal void SplitPaneSplitter_DragStarted(object sender, DragStartedEventArgs e)
        => DualPaneController.SplitPaneSplitter_DragStarted(sender, e);
    internal void SplitPaneSplitter_DragCompleted(object sender, DragCompletedEventArgs e)
        => DualPaneController.SplitPaneSplitter_DragCompleted(sender, e);
    internal void SecondaryBack_Click(object sender, RoutedEventArgs e)
        => DualPaneController.SecondaryBack_Click(sender, e);
    internal void SecondaryForward_Click(object sender, RoutedEventArgs e)
        => DualPaneController.SecondaryForward_Click(sender, e);
    internal void SecondaryUp_Click(object sender, RoutedEventArgs e)
        => DualPaneController.SecondaryUp_Click(sender, e);
    internal void SecondaryRefresh_Click(object sender, RoutedEventArgs e)
        => DualPaneController.SecondaryRefresh_Click(sender, e);
    internal void SecondaryPathText_Click(object sender, MouseButtonEventArgs e)
        => DualPaneController.SecondaryPathText_Click(sender, e);
    internal void SecondaryPathBox_KeyDown(object sender, KeyEventArgs e)
        => DualPaneController.SecondaryPathBox_KeyDown(sender, e);
    internal void SecondaryPathBox_LostFocus(object sender, RoutedEventArgs e)
        => DualPaneController.SecondaryPathBox_LostFocus(sender, e);

    internal void HistoryPageClose_Click(object sender, RoutedEventArgs e)
        => NavigationHistory.HistoryPageClose_Click(sender, e);
    internal void HistorySearchBox_TextChanged(object sender, TextChangedEventArgs e)
        => NavigationHistory.HistorySearchBox_TextChanged(sender, e);
    internal void HistorySearchBox_KeyDown(object sender, KeyEventArgs e)
        => NavigationHistory.HistorySearchBox_KeyDown(sender, e);
    internal void HistoryItems_PreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
        => NavigationHistory.HistoryItems_PreviewMouseLeftButtonUp(sender, e);
    internal void HistoryItems_PreviewKeyDown(object sender, KeyEventArgs e)
        => NavigationHistory.HistoryItems_PreviewKeyDown(sender, e);

    internal void SearchPanelClose_Click(object sender, RoutedEventArgs e)
        => OmniboxSearchCoordinator.SearchPanelClose_Click(sender, e);
    internal void SearchTypeFilter_Changed(object sender, RoutedEventArgs e)
        => OmniboxSearchCoordinator.SearchTypeFilter_Changed(sender, e);
    internal void SearchScopeButton_Click(object sender, RoutedEventArgs e)
        => OmniboxSearchCoordinator.SearchScopeButton_Click(sender, e);
    internal void SearchResults_PreviewMouseDown(object sender, MouseButtonEventArgs e)
        => OmniboxSearchCoordinator.SearchResults_PreviewMouseDown(sender, e);
    internal void SearchResults_PreviewKeyDown(object sender, KeyEventArgs e)
        => OmniboxSearchCoordinator.SearchResults_PreviewKeyDown(sender, e);
    internal void SearchResultOpen_Click(object sender, RoutedEventArgs e)
        => OmniboxSearchCoordinator.SearchResultOpen_Click(sender, e);
    internal void SearchResultOpenContaining_Click(object sender, RoutedEventArgs e)
        => OmniboxSearchCoordinator.SearchResultOpenContaining_Click(sender, e);
    internal void SearchResultCopyPath_Click(object sender, RoutedEventArgs e)
        => OmniboxSearchCoordinator.SearchResultCopyPath_Click(sender, e);
    internal void OpenEverything_Click(object sender, MouseButtonEventArgs e)
        => OmniboxSearchCoordinator.OpenEverything_Click(sender, e);
    internal void LearnEverything_Click(object sender, MouseButtonEventArgs e)
        => OmniboxSearchCoordinator.LearnEverything_Click(sender, e);
    internal void LocalSearchDismiss_Changed(object sender, RoutedEventArgs e)
        => OmniboxSearchCoordinator.LocalSearchDismiss_Changed(sender, e);
    internal void LocalSearchStop_Click(object sender, RoutedEventArgs e)
        => OmniboxSearchCoordinator.LocalSearchStop_Click(sender, e);
}
