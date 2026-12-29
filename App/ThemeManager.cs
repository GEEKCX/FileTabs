using Microsoft.Win32;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;
using Wpf.Ui.Appearance;
// WinForms (UseWindowsForms) and WPF both define Application; WPF wins here.
using Application = System.Windows.Application;

namespace FileTabs;

public enum AppTheme
{
    Light,
    Dark,
    FollowSystem,
}

/// <summary>
/// Swaps WPF UI's light and dark theme dictionaries. Every chrome color in the
/// XAML is a DynamicResource reference to a WPF UI theme key, so replacing the
/// dictionary repaints the whole app without a second palette to maintain.
/// </summary>
public static class ThemeManager
{
    // uxtheme undocumented API constants. Force* pins the process-wide mode to
    // the app theme instead of following the system: with AllowDark, Windows 10
    // keeps the shell view light whenever the system theme is light, even if
    // FileTabs itself was switched to dark.
    private const uint PreferredAppModeForceDark = 2;
    private const uint PreferredAppModeForceLight = 3;

    [DllImport("uxtheme.dll", EntryPoint = "#135", SetLastError = false)]
    private static extern int SetPreferredAppMode(uint mode);

    [DllImport("uxtheme.dll", EntryPoint = "#136")]
    private static extern void FlushMenuThemes();

    [DllImport("uxtheme.dll", EntryPoint = "#104")]
    private static extern void RefreshImmersiveColorPolicyState();

    [DllImport("uxtheme.dll", CharSet = CharSet.Unicode)]
    private static extern int SetWindowTheme(IntPtr hwnd, string? subAppName, IntPtr subIdList);

    private delegate bool EnumWindowsProc(IntPtr hwnd, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern bool EnumChildWindows(IntPtr hWndParent, EnumWindowsProc lpEnumFunc, IntPtr lParam);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassName(IntPtr hWnd, System.Text.StringBuilder lpClassName, int nMaxCount);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr SendMessageTimeout(
        IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam,
        uint fuFlags, uint uTimeout, out IntPtr lpdwResult);

    [DllImport("user32.dll")]
    private static extern bool RedrawWindow(IntPtr hWnd, IntPtr lprcUpdate, IntPtr hrgnUpdate, uint flags);

    private const uint WmThemeChanged = 0x031A;
    private const uint SmtoAbortIfHung = 0x0002;
    private const uint RdwInvalidate = 0x0001;
    private const uint RdwErase = 0x0004;
    private const uint RdwAllChildren = 0x0080;
    private const uint RdwUpdateNow = 0x0100;
    private const uint RdwFrame = 0x0400;

    // 不要加入 SHELLDLL_DefView：它承载文件列表，对它的 HWND 调 SetWindowTheme
    // 会让 DirectUI 列表丢失选中项高亮（实测 Win11：仍能选中，但行底色不再绘制）。
    private static readonly HashSet<string> ThemedShellClasses = new(StringComparer.Ordinal)
    {
        "ExplorerBrowserControl",
        "DUIViewWndClassName",
        "DirectUIHWND",
        "CtrlNotifySink",
    };

    /// <summary>
    /// Raised on the UI thread after a theme switch has repainted the shared
    /// brushes. Windows that snapshot theme resources at construction time
    /// (e.g. DropPoint pads) must re-read them when this fires.
    /// </summary>
    public static event Action? ThemeApplied;

    // App.xaml 预加载了 Light 主题字典与浅色 FileTabs.* 画刷；
    // 启动时若目标本来就是浅色，直接跳过整树 DynamicResource 重算。
    private static bool _currentDark;

    // SetPreferredAppMode is process-wide and must be applied once, before
    // shell HWNDs are created. Re-applying it for every view only invalidates
    // menu themes without repainting an existing shell list.
    private static bool? _preferredAppModeDark;

    public static void Apply(AppTheme theme)
    {
        var dark = theme switch
        {
            AppTheme.Light => false,
            AppTheme.Dark => true,
            _ => IsSystemDark(),
        };

        // The shell view reads the process-wide preferred app mode when its
        // HWND tree is created. Setting it here (before any BrowserTab is
        // materialized at startup) is what makes the file list dark; later
        // per-window opt-ins cannot repaint an already-created shell list.
        if (_preferredAppModeDark != dark)
        {
            _preferredAppModeDark = dark;
            SetPreferredAppMode(dark ? PreferredAppModeForceDark : PreferredAppModeForceLight);
            FlushMenuThemes();
            RefreshImmersiveColorPolicyState();
        }

        if (dark == _currentDark)
        {
            return;
        }
        _currentDark = dark;

        // The backdrop must stay None: WPF UI implements Mica/Acrylic by
        // extending the DWM glass frame over the whole window, and the hosted
        // shell view then paints its item labels through the glass text path
        // (white text on the white list background).
        ApplicationThemeManager.Apply(
            dark ? ApplicationTheme.Dark : ApplicationTheme.Light,
            Wpf.Ui.Controls.WindowBackdropType.None);
        // 浅色主题用 360 的浅蓝灰，但深色主题保留 FileTabs 自己的暗色表面；
        // 两套主题共用同一组资源键，切换时重绘整个标题区。
        var chrome = dark
            ? new ChromePalette("#26313C", "#334252", "#3E4F61", "#26313C", "#34424F",
                "#222C36", "#303D4A", "#465567", "#1D252E", "#1D252E", "#E8EDF2", "#A9B4BF",
                "#8A96A3", "#2D3843", "#3B4856", ScrollThumb: "#5A6A7A")
            : new ChromePalette("#DFE8F1", "#D0DCE9", "#C2D0DF", "#DFE8F1", "#FFFFFF",
                "#EAF0F6", "#D9E4EF", "#C4D2E0", "#FFFFFF", "#F7FAFC", "#1F2329", "#5F6670",
                "#6E7784", "#F7F9FB", "#E3E9EF", ScrollThumb: "#A9B8C8");
        // 360 的标题区是一整块浅蓝灰，标签间隙与背景同色。
        SetBrush("FileTabs.ChromeFillBrush", chrome.Chrome);
        SetBrush("FileTabs.TitleFillBrush", chrome.Chrome);
        SetBrush("FileTabs.ChromeHoverBrush", chrome.Hover);
        SetBrush("FileTabs.ChromePressedBrush", chrome.Pressed);
        SetBrush("FileTabs.TabInactiveBrush", chrome.TabInactive);
        SetBrush("FileTabs.TabActiveBrush", chrome.TabActive);
        SetBrush("FileTabs.BookmarkFillBrush", chrome.Bookmark);
        SetBrush("FileTabs.BookmarkHoverBrush", chrome.BookmarkHover);
        SetBrush("FileTabs.DividerBrush", chrome.Divider);
        SetBrush("FileTabs.FieldFillBrush", chrome.Field);
        SetBrush("FileTabs.FieldHoverBrush", chrome.FieldHover);
        SetBrush("FileTabs.ChromeTextBrush", chrome.Text);
        SetBrush("FileTabs.ChromeMutedTextBrush", chrome.MutedText);
        SetBrush("FileTabs.BreadcrumbSeparatorBrush", chrome.BreadcrumbSeparator);
        SetBrush("FileTabs.SettingsCardBrush", chrome.SettingsCard);
        SetBrush("FileTabs.SettingsCardBorderBrush", chrome.SettingsCardBorder);
        SetBrush("FileTabs.SettingsNavBrush", dark ? "#1B222B" : "#ECF1F6");
        SetBrush("FileTabs.ScrollThumbBrush", chrome.ScrollThumb);
        SetBrush("FileTabs.FavoritesMenuSurfaceBrush", dark ? "#252E38" : "#FFFFFF");
        SetBrush("FileTabs.FavoritesMenuBorderBrush", dark ? "#3A4756" : "#DCE3EB");
        SetBrush("FileTabs.FavoritesMenuHoverBrush", dark ? "#303C49" : "#F2F6FA");
        SetBrush("FileTabs.FavoritesMenuSeparatorBrush", dark ? "#35414E" : "#E6ECF2");
        SetBrush("FileTabs.FavoritesMenuTextBrush", dark ? "#E8EDF2" : "#1F2329");
        SetBrush("FileTabs.FavoritesMenuMutedBrush", dark ? "#9AA6B2" : "#7A8490");
        SetBrush("FileTabs.FavoritesMenuIconBrush", dark ? "#B9C5D1" : "#4B5663");
        ThemeApplied?.Invoke();
    }

    private sealed record ChromePalette(
        string Chrome, string Hover, string Pressed, string TabInactive, string TabActive,
        string Bookmark, string BookmarkHover, string Divider, string Field, string FieldHover,
        string Text, string MutedText, string BreadcrumbSeparator, string SettingsCard, string SettingsCardBorder,
        string ScrollThumb);

    private static void SetBrush(string key, string color)
    {
        var brush = new SolidColorBrush((System.Windows.Media.Color)
            System.Windows.Media.ColorConverter.ConvertFromString(color));
        brush.Freeze();
        Application.Current.Resources[key] = brush;
    }

    public static bool IsSystemDark()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(
                @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            return key?.GetValue("AppsUseLightTheme") is int value && value == 0;
        }
        catch (Exception)
        {
            return false;
        }
    }

    public static bool IsDarkActive()
        => ApplicationThemeManager.GetAppTheme() == ApplicationTheme.Dark;

    /// <summary>
    /// Undocumented uxtheme ordinal 133. Marks a native window so its visual
    /// style (including DirectUI shell views) may choose dark resources.
    /// </summary>
    [DllImport("uxtheme.dll", EntryPoint = "#133")]
    private static extern bool AllowDarkModeForWindow(IntPtr hwnd, bool allow);

    /// <summary>
    /// Toggle the embedded shell view (Explorer file list and frame-painted
    /// status bar) between light and dark. DirectUI child windows—including
    /// the outer frame DirectUIHWND that paints the bottom status bar—can keep
    /// stale theme state after a runtime mode switch unless opted in and
    /// notified with WM_THEMECHANGED + redraw.
    /// </summary>
    public static void ApplyShellTheme(IntPtr shellHwnd)
    {
        if (shellHwnd == IntPtr.Zero) return;
        ApplyShellThemeToWindow(shellHwnd, IsDarkActive(), redraw: true);
    }

    /// <summary>
    /// 给指定窗口树下发壳层主题。辅助进程从窗口外调用时，文件列表左侧那条
    /// 分割条才会改成深色；主进程自己调用时，同样的 SetWindowTheme 改不动它。
    /// </summary>
    public static void ApplyShellThemeToWindow(IntPtr shellHwnd, bool dark, bool redraw)
    {
        if (shellHwnd == IntPtr.Zero) return;

        var subApp = dark ? "DarkMode_Explorer" : "Explorer";
        if (redraw)
        {
            AllowDarkModeForWindow(shellHwnd, dark);
            SetWindowTheme(shellHwnd, subApp, IntPtr.Zero);
        }

        var classBuf = new System.Text.StringBuilder(128);
        _ = EnumChildWindows(shellHwnd, (child, _) =>
        {
            if (redraw) AllowDarkModeForWindow(child, dark);
            classBuf.Clear();
            if (GetClassName(child, classBuf, classBuf.Capacity) > 0 &&
                ThemedShellClasses.Contains(classBuf.ToString()))
            {
                SetWindowTheme(child, subApp, IntPtr.Zero);
                if (redraw)
                {
                    _ = SendMessageTimeout(child, WmThemeChanged, IntPtr.Zero, IntPtr.Zero,
                        SmtoAbortIfHung, 200, out _);
                }
            }
            return true;
        }, IntPtr.Zero);

        if (!redraw) return;

        _ = SendMessageTimeout(shellHwnd, WmThemeChanged, IntPtr.Zero, IntPtr.Zero,
            SmtoAbortIfHung, 200, out _);

        var redrawFlags = RdwInvalidate | RdwErase | RdwFrame | RdwAllChildren;
        if (PerformanceSettingsLogic.ShouldUseImmediateRedraw(AppSettings.Current.ShellRedrawMode))
        {
            redrawFlags |= RdwUpdateNow;
        }
        _ = RedrawWindow(shellHwnd, IntPtr.Zero, IntPtr.Zero, redrawFlags);
    }

    /// <summary>
    /// Make WinForms content (the ExplorerBrowser control host) blend into the
    /// themed chrome while shell paints its own file list background.
    /// </summary>
    public static System.Drawing.Color ShellHostBackColor
        => Application.Current.Resources["SolidBackgroundFillColorBaseBrush"] is SolidColorBrush brush
            ? System.Drawing.Color.FromArgb(brush.Color.A, brush.Color.R, brush.Color.G, brush.Color.B)
            : System.Drawing.Color.White;
}
