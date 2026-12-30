using System.Windows;

namespace FileTabs;

/// <summary>
/// 导航/打开失败时的中文对话框：正文带路径，可重试或打开此电脑，
/// 系统原文放在可展开的详细信息里。
/// </summary>
public partial class FailureDialog : Window
{
    public NavigateFailureAction Action { get; private set; } = NavigateFailureAction.Close;

    public FailureDialog(
        string title,
        string body,
        string? details,
        bool showRetry,
        bool showThisPc)
    {
        InitializeComponent();
        Title = title;
        BodyText.Text = body;
        if (!string.IsNullOrWhiteSpace(details))
        {
            DetailsExpander.Visibility = Visibility.Visible;
            DetailsText.Text = details;
        }

        RetryButton.Visibility = showRetry ? Visibility.Visible : Visibility.Collapsed;
        ThisPcButton.Visibility = showThisPc ? Visibility.Visible : Visibility.Collapsed;
        if (!showRetry)
        {
            CloseButton.IsDefault = true;
        }
    }

    internal static NavigateFailureAction ShowNavigate(
        Window owner, string path, string? details, bool offerThisPc)
    {
        var dialog = new FailureDialog(
            UserFacingErrors.NavigateFailedTitle,
            UserFacingErrors.NavigateFailedBody(path),
            details,
            showRetry: true,
            showThisPc: offerThisPc)
        {
            Owner = owner,
        };
        dialog.ShowDialog();
        return dialog.Action;
    }

    /// <summary>书签或历史记录指向的位置打不开时，可以直接移除这一项。</summary>
    internal static NavigateFailureAction ShowNavigateRemovable(
        Window owner, string path, string? details, string removeLabel)
    {
        var dialog = new FailureDialog(
            UserFacingErrors.NavigateFailedTitle,
            UserFacingErrors.NavigateFailedBody(path),
            details,
            showRetry: true,
            showThisPc: true)
        {
            Owner = owner,
            _removable = true,
        };
        dialog.ThisPcButton.Content = removeLabel;
        dialog.ShowDialog();
        return dialog.Action;
    }

    private bool _removable;

    internal static bool ShowOpenSearchResultRetry(Window owner, string path, string? details)
    {
        var dialog = new FailureDialog(
            UserFacingErrors.OpenSearchResultFailedTitle,
            UserFacingErrors.OpenSearchResultFailedBody(path),
            details,
            showRetry: true,
            showThisPc: false)
        {
            Owner = owner,
        };
        dialog.ShowDialog();
        return dialog.Action == NavigateFailureAction.Retry;
    }

    private void Retry_Click(object sender, RoutedEventArgs e)
    {
        Action = NavigateFailureAction.Retry;
        DialogResult = true;
    }

    private void ThisPc_Click(object sender, RoutedEventArgs e)
    {
        Action = _removable ? NavigateFailureAction.Remove : NavigateFailureAction.OpenThisPc;
        DialogResult = true;
    }

    private void Close_Click(object sender, RoutedEventArgs e)
    {
        Action = NavigateFailureAction.Close;
        DialogResult = false;
    }
}
