using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;

namespace FileTabs;

/// <summary>
/// 单选快速预览浮层。窗口本身只做展示：首帧先弹出加载态，目录/文件检查、
/// 云端占位跳过、流式读取、图片冻结解码与文本解码全部交给
/// <see cref="QuickLookLoader"/> 在后台完成。关闭窗口会取消后台读取，并在
/// 内容返回时不再往已关闭的窗口回写；任何预览异常都只显示兜底文案，
/// 绝不让 OutOfMemoryException 等冒泡到全局崩溃恢复对话框。
/// </summary>
public partial class QuickLookWindow : Window
{
    private readonly string _path;
    private readonly CancellationTokenSource _cts = new();
    private bool _closed;
    private readonly Dictionary<ShortcutAction, ShortcutBinding> _shortcuts;

    /// <summary>用空格打开的预览也用空格关闭。</summary>
    internal bool CloseOnSpace
    {
        get => _closeOnSpace;
        init
        {
            _closeOnSpace = value;
            if (value) FooterText.Text = "空格或 Esc 关闭";
        }
    }
    private readonly bool _closeOnSpace;

    public QuickLookWindow(string path, bool externalMissing = false)
    {
        InitializeComponent();
        _path = path;
        _shortcuts = AppSettings.Current.GetShortcutBindings();
        var binding = _shortcuts[ShortcutAction.QuickLook];
        var closeHint = binding.WpfKey == Key.None
            ? "Esc 关闭"
            : $"Esc 或 {ShortcutDescriber.Format(binding)} 关闭";
        FooterText.Text = externalMissing
            ? $"未检测到本机 QuickLook，当前使用内置预览 · {closeHint}"
            : closeHint;
        var workArea = SystemParameters.WorkArea;
        Width = Math.Min(960, workArea.Width * 0.9);
        Height = Math.Min(680, workArea.Height * 0.9);
        FileNameText.Text = Path.GetFileName(path);
        FileInfoText.Text = "正在读取…";

        Closing += (_, _) =>
        {
            _closed = true;
            _cts.Cancel();
        };
        Closed += (_, _) => _cts.Dispose();
        // ContentRendered 在首帧真正画完之后才触发：用户先看到加载态，
        // 后台读取随后才开始，不会卡住窗口弹出。
        ContentRendered += (_, _) => _ = LoadPreviewAsync();
    }

    private async Task LoadPreviewAsync()
    {
        try
        {
            var content = await QuickLookLoader.LoadAsync(_path, _cts.Token);
            if (_closed) return;
            ApplyContent(content);
        }
        catch (OperationCanceledException)
        {
            // 窗口已关闭，后台读取被取消：不需要任何 UI 回写。
        }
        catch (OutOfMemoryException)
        {
            if (!_closed) ShowFallback("内存不足，无法预览此文件。");
        }
        catch (Exception ex)
        {
            // 预览失败不能把主窗口一起带走；给出可读兜底即可。
            if (!_closed) ShowFallback("无法预览此文件：" + ex.Message);
        }
    }

    private void ApplyContent(QuickLookContent content)
    {
        if (_closed) return;
        LoadingPanel.Visibility = Visibility.Collapsed;
        FileNameText.Text = content.FileName;
        FileInfoText.Text = content.InfoText;

        switch (content.Kind)
        {
            case QuickLookContentKind.Image:
                PreviewText.Visibility = Visibility.Collapsed;
                FallbackPanel.Visibility = Visibility.Collapsed;
                PreviewImage.Source = content.Image;
                PreviewImage.Visibility = Visibility.Visible;
                break;
            case QuickLookContentKind.Text:
                PreviewImage.Source = null;
                PreviewImage.Visibility = Visibility.Collapsed;
                FallbackPanel.Visibility = Visibility.Collapsed;
                PreviewText.Text = content.Text ?? string.Empty;
                PreviewText.Visibility = Visibility.Visible;
                break;
            default:
                PreviewImage.Source = null;
                PreviewImage.Visibility = Visibility.Collapsed;
                PreviewText.Text = string.Empty;
                PreviewText.Visibility = Visibility.Collapsed;
                ShowFallback(content.Message ?? "无法预览此文件");
                break;
        }
    }

    private void ShowFallback(string message)
    {
        if (_closed) return;
        LoadingPanel.Visibility = Visibility.Collapsed;
        PreviewImage.Visibility = Visibility.Collapsed;
        PreviewText.Visibility = Visibility.Collapsed;
        FallbackText.Text = message;
        FallbackPanel.Visibility = Visibility.Visible;
    }

    private void Window_PreviewKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        if (e.Key == Key.Escape
            || (CloseOnSpace && e.Key == Key.Space && !e.IsRepeat)
            || (!e.IsRepeat
                && ShortcutDescriber.Resolve(_shortcuts, Keyboard.Modifiers, key) == ShortcutAction.QuickLook))
        {
            Close();
            e.Handled = true;
        }
    }

    private void CloseButton_Click(object sender, RoutedEventArgs e) => Close();
}
