using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;

namespace FileTabs;

/// <summary>宿主向主窗口发起的请求，由 ExtensionToolbarCoordinator 接上。</summary>
internal sealed class ExtensionHostServices
{
    public Action<IEnumerable<string>> Refresh { get; init; } = _ => { };
    public Action<string> Reveal { get; init; } = _ => { };
    public Action<string, Window> Preview { get; init; } = (_, _) => { };
    public Action<Window> ClosePreview { get; init; } = _ => { };
    public Action<string, string?, Action?> Status { get; init; } = (_, _, _) => { };
    public Func<ExtensionsContext> LiveContext { get; init; } = () => new ExtensionsContext();
    public Action Persist { get; init; } = () => { };
}

/// <summary>
/// 通用独立插件窗口：一个 Window 形态的扩展一个实例（按 FeatureId 复用），非模态。
/// 统一提供目标栏、结果提示、Esc / Ctrl+Enter、尺寸与选项记忆。
/// </summary>
public partial class ExtensionHostWindow : Window, IExtensionHost
{
    private readonly IExtensionPage? _page;
    private readonly double _openedWidth;
    private readonly double _openedHeight;
    private string? _target;
    private Action? _feedbackAction;
    private bool _optionsChanged;
    private bool _forceClose;

    public ExtensionFeature Feature { get; }

    public ExtensionsContext Context { get; private set; }

    public string? InitialFolder => Context.CurrentFolder;

    public Window? OwnerWindow => this;

    public event EventHandler<string>? OpenPathRequested;

    internal ExtensionHostServices Services { get; set; } = new();

    internal bool FollowsSelection => _page?.FollowsSelection == true;

    private static ExtensionSettings Settings => AppSettings.Current.Extensions;

    public ExtensionHostWindow(ExtensionFeature feature, ExtensionsContext context)
    {
        Feature = feature;
        Context = context;
        InitializeComponent();

        Title = feature.Title;
        MinWidth = feature.MinWidth;
        MinHeight = feature.MinHeight;
        var work = SystemParameters.WorkArea;
        (Width, Height) = ExtensionSettingsLogic.ResolveWindowSize(Settings, feature, work.Width, work.Height);
        _openedWidth = Width;
        _openedHeight = Height;
        SetTarget(context.CurrentFolder);

        if (feature.CreateContent?.Invoke(this) is { } content)
        {
            _page = content as IExtensionPage;
            if (_page?.EdgeToEdge != true) FeatureHost.Margin = new Thickness(16);
            if (_page?.CanChooseFolder == true) ChooseButton.Visibility = Visibility.Visible;
            FeatureHost.Content = content;
        }

        PreviewKeyDown += OnHostPreviewKeyDown;
        KeyDown += OnHostKeyDown;
        SourceInitialized += (_, _) => ApplyTitleBarTheme();
        Activated += (_, _) => OfferContext(Services.LiveContext());
        ThemeManager.ThemeApplied += ApplyTitleBarTheme;
        Closing += OnHostClosing;
        Closed += (_, _) => ThemeManager.ThemeApplied -= ApplyTitleBarTheme;
    }

    /// <summary>需要并排看文件列表的扩展靠主窗口一侧打开。</summary>
    internal void PlaceBeside(Window owner)
    {
        if (!Feature.DockToSide || !owner.IsVisible) return;
        var handle = new WindowInteropHelper(owner).Handle;
        if (handle == IntPtr.Zero || !GetWindowRect(handle, out var rect)) return;
        var dpi = System.Windows.Media.VisualTreeHelper.GetDpi(owner);
        var area = System.Windows.Forms.Screen.FromHandle(handle).WorkingArea;
        (double, double, double, double) Dip(double x, double y, double w, double h)
            => (x / dpi.DpiScaleX, y / dpi.DpiScaleY, w / dpi.DpiScaleX, h / dpi.DpiScaleY);

        WindowStartupLocation = WindowStartupLocation.Manual;
        (Left, Top) = ExtensionContextLogic.DockBeside(
            Dip(rect.Left, rect.Top, rect.Right - rect.Left, rect.Bottom - rect.Top),
            Dip(area.X, area.Y, area.Width, area.Height), Width, Height);
    }

    // ---------- 目标 ----------

    public void SetTarget(string? folder, string? detail = null)
    {
        _target = string.IsNullOrWhiteSpace(folder) ? null : folder;
        TargetText.Text = _target ?? "尚未选择目录";
        TargetText.ToolTip = _target;
        TargetText.SetResourceReference(System.Windows.Controls.TextBlock.ForegroundProperty,
            _target is null ? "FileTabs.ChromeMutedTextBrush" : "FileTabs.ChromeTextBrush");
        TargetIcon.Opacity = _target is null ? 0.4 : 1;
        TargetDetail.Text = detail ?? "";
        TargetDetail.Visibility = string.IsNullOrEmpty(detail) ? Visibility.Collapsed : Visibility.Visible;
        // 用户在窗口里改到了主窗口所在目录，就不必再提示切换。
        if (SwitchButton.Visibility == Visibility.Visible && !FollowsSelection
            && ExtensionContextLogic.SamePath(_target, SwitchButton.Tag as string))
        {
            SwitchButton.Visibility = Visibility.Collapsed;
        }
    }

    /// <summary>主窗口的目标变了就露出切换按钮，是否跟过去由用户决定。</summary>
    internal void OfferContext(ExtensionsContext live)
    {
        if (_page is null) return;
        var label = ExtensionContextLogic.SwitchLabel(FollowsSelection, _target, Context, live);
        // 由本窗口的「定位」带过去的子目录，不算用户换了目标。
        if (_revealedFolder is not null && !FollowsSelection)
        {
            if (ExtensionContextLogic.SamePath(_revealedFolder, live.CurrentFolder)) label = null;
            else if (Environment.TickCount64 - _revealedAt < 3000) return;
            else _revealedFolder = null;
        }
        SwitchButton.Visibility = label is null ? Visibility.Collapsed : Visibility.Visible;
        if (label is null) return;
        SwitchButton.Content = label;
        SwitchButton.Tag = live.CurrentFolder;
        SwitchButton.ToolTip = FollowsSelection
            ? $"主窗口已选中 {live.SelectedPaths.Count} 项" + (live.CurrentFolder is { } f ? $"（{f}）" : "")
            : live.CurrentFolder;
    }

    /// <summary>明确指定目标的入口（标签右键菜单、多选后点重命名）直接切换。</summary>
    internal void ApplyContext(ExtensionsContext context)
    {
        if (_page is null) return;
        if (_page.IsBusy)
        {
            ShowFeedback("当前操作还没完成，请稍后再切换。");
            return;
        }
        Context = context;
        _revealedFolder = null;
        SwitchButton.Visibility = Visibility.Collapsed;
        ClearFeedback();
        _page.ApplyContext(context);
    }

    private void Switch_Click(object sender, RoutedEventArgs e)
    {
        var live = Services.LiveContext();
        if (ExtensionContextLogic.SwitchLabel(FollowsSelection, _target, Context, live) is null)
        {
            SwitchButton.Visibility = Visibility.Collapsed;
            return;
        }
        ApplyContext(live);
    }

    private void Choose_Click(object sender, RoutedEventArgs e)
    {
        if (_page is { IsBusy: false }) _page.ChooseFolder();
    }

    // ---------- 反馈 ----------

    public void ShowFeedback(string message, ExtensionFeedbackKind kind = ExtensionFeedbackKind.Info,
        string? actionLabel = null, Action? action = null)
    {
        var (icon, fill, ink) = kind switch
        {
            ExtensionFeedbackKind.Success => (LucideIconKind.Check, "FileTabs.SuccessSoftBrush", "FileTabs.SuccessBrush"),
            ExtensionFeedbackKind.Error => (LucideIconKind.TriangleAlert, "FileTabs.DangerSoftBrush", "FileTabs.DangerBrush"),
            _ => (LucideIconKind.Info, "FileTabs.FieldFillBrush", "FileTabs.ChromeMutedTextBrush"),
        };
        FeedbackBar.SetResourceReference(System.Windows.Controls.Border.BackgroundProperty, fill);
        FeedbackIcon.Kind = icon;
        FeedbackIcon.SetResourceReference(LucideIcon.ForegroundProperty, ink);
        FeedbackText.Text = message;
        FeedbackText.ToolTip = message.Length > 80 ? message : null;
        _feedbackAction = action;
        FeedbackAction.Content = actionLabel;
        FeedbackAction.Visibility = action is null || actionLabel is null ? Visibility.Collapsed : Visibility.Visible;
        FeedbackBar.Visibility = Visibility.Visible;
    }

    public void ClearFeedback()
    {
        _feedbackAction = null;
        FeedbackBar.Visibility = Visibility.Collapsed;
    }

    private void FeedbackAction_Click(object sender, RoutedEventArgs e) => _feedbackAction?.Invoke();

    private void FeedbackClose_Click(object sender, RoutedEventArgs e) => ClearFeedback();

    public void ShowStatus(string message, string? actionLabel = null, Action? action = null)
        => Services.Status(message, actionLabel, action);

    // ---------- 主窗口 ----------

    public void RequestOpenPath(string path) => OpenPathRequested?.Invoke(this, path);

    public void RequestRefresh()
    {
        if ((_target ?? Context.CurrentFolder) is { } folder) Services.Refresh([folder]);
    }

    public void RequestRefresh(IEnumerable<string> folders) => Services.Refresh(folders);

    private string? _revealedFolder;
    private long _revealedAt;

    public void RequestReveal(string path)
    {
        _revealedFolder = System.IO.Path.GetDirectoryName(path.TrimEnd('\\', '/'));
        _revealedAt = Environment.TickCount64;
        Services.Reveal(path);
    }

    public void RequestPreview(string path) => Services.Preview(path, this);

    public void ClosePreview() => Services.ClosePreview(this);

    // ---------- 选项 ----------

    private string Key(string key) => Feature.Id + "." + key;

    public string GetOption(string key, string fallback) => ExtensionSettingsLogic.GetOption(Settings, Key(key), fallback);

    public bool GetOption(string key, bool fallback) => ExtensionSettingsLogic.GetOption(Settings, Key(key), fallback);

    public int GetOption(string key, int fallback, int min, int max)
        => ExtensionSettingsLogic.GetOption(Settings, Key(key), fallback, min, max);

    public void SetOption(string key, object value)
    {
        var full = Key(key);
        Settings.Options.TryGetValue(full, out var before);
        ExtensionSettingsLogic.SetOption(Settings, full, value);
        if (before != Settings.Options[full]) _optionsChanged = true;
    }

    // ---------- 键盘与关闭 ----------

    private void OnHostPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != System.Windows.Input.Key.Enter || Keyboard.Modifiers != ModifierKeys.Control) return;
        e.Handled = true;
        if (!e.IsRepeat) _page?.ExecutePrimary();
    }

    // 用冒泡的 KeyDown：下拉框展开时 Esc 先收起下拉框。
    private void OnHostKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != System.Windows.Input.Key.Escape || Keyboard.Modifiers != ModifierKeys.None) return;
        e.Handled = true;
        if (_page?.HandleEscape() == true) return;
        Close();
    }

    public void CloseHost()
    {
        _forceClose = true;
        Close();
    }

    private void OnHostClosing(object? sender, CancelEventArgs e)
    {
        if (!_forceClose && _page?.IsBusy == true)
        {
            e.Cancel = true;
            ShowFeedback("操作还在进行，完成后再关闭。");
            return;
        }
        _page?.SaveOptions();
        var bounds = RestoreBounds;
        var resized = !bounds.IsEmpty && ExtensionSettingsLogic.RememberWindowSize(
            Settings, Feature.Id, bounds.Width, bounds.Height, _openedWidth, _openedHeight);
        if (resized || _optionsChanged) Services.Persist();
    }

    // ---------- 标题栏 ----------

    private void ApplyTitleBarTheme()
    {
        var handle = new WindowInteropHelper(this).Handle;
        if (handle == IntPtr.Zero) return;
        var dark = ThemeManager.IsDarkActive() ? 1 : 0;
        _ = DwmSetWindowAttribute(handle, 20, ref dark, sizeof(int));
        // Windows 11 起标题栏可以和内容同色；更早的系统会忽略。
        var caption = dark == 1 ? 0x191919 : 0xFFFFFF;
        _ = DwmSetWindowAttribute(handle, 35, ref caption, sizeof(int));
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect
    {
        public int Left, Top, Right, Bottom;
    }

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(IntPtr hwnd, out NativeRect rect);

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);
}
