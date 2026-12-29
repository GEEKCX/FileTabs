using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;
using UserControl = System.Windows.Controls.UserControl;

namespace FileTabs;

public partial class SplitPaneView : UserControl
{
    public SplitPaneView() => InitializeComponent();

    private MainWindow? Owner => Window.GetWindow(this) as MainWindow;

    private void SplitPaneSplitter_DragStarted(object sender, System.Windows.Controls.Primitives.DragStartedEventArgs e)
        => Owner?.SplitPaneSplitter_DragStarted(sender, e);

    private void SplitPaneSplitter_DragCompleted(object sender, System.Windows.Controls.Primitives.DragCompletedEventArgs e)
        => Owner?.SplitPaneSplitter_DragCompleted(sender, e);

    private void SecondaryBack_Click(object sender, RoutedEventArgs e)
        => Owner?.SecondaryBack_Click(sender, e);

    private void SecondaryForward_Click(object sender, RoutedEventArgs e)
        => Owner?.SecondaryForward_Click(sender, e);

    private void SecondaryUp_Click(object sender, RoutedEventArgs e)
        => Owner?.SecondaryUp_Click(sender, e);

    private void SecondaryRefresh_Click(object sender, RoutedEventArgs e)
        => Owner?.SecondaryRefresh_Click(sender, e);

    private void SecondaryPathText_Click(object sender, MouseButtonEventArgs e)
        => Owner?.SecondaryPathText_Click(sender, e);

    private void SecondaryPathBox_KeyDown(object sender, KeyEventArgs e)
        => Owner?.SecondaryPathBox_KeyDown(sender, e);

    private void SecondaryPathBox_LostFocus(object sender, RoutedEventArgs e)
        => Owner?.SecondaryPathBox_LostFocus(sender, e);
}
