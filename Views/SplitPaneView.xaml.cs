using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;
using UserControl = System.Windows.Controls.UserControl;

namespace FileTabs;

public partial class SplitPaneView : UserControl
{
    public SplitPaneView() => InitializeComponent();

    internal void SetPrimaryPath(string name, string parent, string fullPath)
    {
        PrimaryNameRun.Text = name;
        PrimaryParentRun.Text = parent.Length > 0 ? parent : string.Empty;
        PrimaryNavBar.ToolTip = fullPath.Length > 0 ? fullPath : null;
    }

    internal void SetSecondaryPath(string name, string parent, string fullPath)
    {
        SecondaryNameRun.Text = name;
        SecondaryParentRun.Text = parent.Length > 0 ? parent : string.Empty;
        SecondaryPathArea.ToolTip = fullPath.Length > 0 ? fullPath + "\n点击编辑路径" : "点击编辑路径";
    }

    /// <summary>焦点窗格的标题用正文色，另一侧用次要色；只换画刷。</summary>
    internal void SetFocusedPane(bool secondaryFocused)
    {
        PrimaryPathText.SetResourceReference(TextBlock.ForegroundProperty,
            secondaryFocused ? "FileTabs.ChromeMutedTextBrush" : "FileTabs.ChromeTextBrush");
        SecondaryPathText.SetResourceReference(TextBlock.ForegroundProperty,
            secondaryFocused ? "FileTabs.ChromeTextBrush" : "FileTabs.ChromeMutedTextBrush");
    }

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
