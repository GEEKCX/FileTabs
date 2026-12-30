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
    private static extern int SetWindowTheme(IntPtr hwnd, string? subAppName, string? subIdList);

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
        // 深色值；浅色值与 App.xaml 保持一致。
        SetBrush("FileTabs.ChromeFillBrush", dark ? "#0F1012" : "#E9ECF0");
        SetBrush("FileTabs.ChromeHoverBrush", dark ? "#1F2124" : "#DCDFE4");
        SetBrush("FileTabs.ChromePressedBrush", dark ? "#2A2D31" : "#CFD3D9");
        SetBrush("FileTabs.SurfaceBrush", dark ? "#191919" : "#FFFFFF");
        SetBrush("FileTabs.SurfaceHoverBrush", dark ? "#26282B" : "#F1F3F5");
        SetBrush("FileTabs.SurfacePressedBrush", dark ? "#303337" : "#E5E8EC");
        SetBrush("FileTabs.DividerBrush", dark ? "#2C2E31" : "#E6E8EB");
        SetBrush("FileTabs.StrongDividerBrush", dark ? "#3A3D42" : "#D5D9DF");
        SetBrush("FileTabs.FieldFillBrush", dark ? "#26282B" : "#F1F3F5");
        SetBrush("FileTabs.FieldHoverBrush", dark ? "#2C2E32" : "#E9ECEF");
        SetBrush("FileTabs.FieldItemHoverBrush", dark ? "#3A3D42" : "#DCDFE4");
        SetBrush("FileTabs.ChromeTextBrush", dark ? "#ECEEF1" : "#1B1F24");
        SetBrush("FileTabs.ChromeMutedTextBrush", dark ? "#A3AAB3" : "#5C6570");
        SetBrush("FileTabs.DisabledTextBrush", dark ? "#555A61" : "#B4BAC2");
        SetBrush("FileTabs.BreadcrumbSeparatorBrush", dark ? "#7C838C" : "#8A929C");
        SetBrush("FileTabs.AccentBrush", dark ? "#6CB6FF" : "#0B62C9");
        SetBrush("FileTabs.AccentSoftBrush", dark ? "#1C2E42" : "#E6F0FB");
        SetBrush("FileTabs.AccentSoftHoverBrush", dark ? "#243B55" : "#D6E6F8");
        SetBrush("FileTabs.OnAccentBrush", dark ? "#0B1A2B" : "#FFFFFF");
        SetBrush("FileTabs.DangerBrush", dark ? "#FF8A80" : "#C42B1C");
        SetBrush("FileTabs.DangerSoftBrush", dark ? "#3D2322" : "#FDECEA");
        SetBrush("FileTabs.SuccessBrush", dark ? "#6FD39A" : "#1A7F45");
        SetBrush("FileTabs.SuccessSoftBrush", dark ? "#1B3326" : "#E7F5EC");
        SetBrush("FileTabs.ScrollThumbBrush", dark ? "#4A4E55" : "#C3C8CF");
        SetBrush("FileTabs.SettingsCardBrush", dark ? "#202124" : "#F8F9FA");
        SetBrush("FileTabs.SettingsCardBorderBrush", dark ? "#2C2E31" : "#E6E8EB");
        SetBrush("FileTabs.SettingsNavBrush", dark ? "#141517" : "#EDEFF2");
        SetBrush("FileTabs.FavoritesMenuSurfaceBrush", dark ? "#242629" : "#FFFFFF");
        SetBrush("FileTabs.FavoritesMenuBorderBrush", dark ? "#3A3D42" : "#D5D9DF");
        SetBrush("FileTabs.FavoritesMenuHoverBrush", dark ? "#303337" : "#F1F3F5");
        SetBrush("FileTabs.FavoritesMenuSeparatorBrush", dark ? "#34373C" : "#E6E8EB");
        SetBrush("FileTabs.FavoritesMenuTextBrush", dark ? "#ECEEF1" : "#1B1F24");
        SetBrush("FileTabs.FavoritesMenuMutedBrush", dark ? "#A3AAB3" : "#5C6570");
        SetBrush("FileTabs.FavoritesMenuIconBrush", dark ? "#A3AAB3" : "#5C6570");
        ThemeApplied?.Invoke();
    }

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
        var dark = IsDarkActive();
        if (shellHwnd == IntPtr.Zero) return;

        var subApp = dark ? "DarkMode_Explorer" : "Explorer";
        AllowDarkModeForWindow(shellHwnd, dark);
        SetWindowTheme(shellHwnd, subApp, null);

        var classBuf = new System.Text.StringBuilder(128);
        _ = EnumChildWindows(shellHwnd, (child, _) =>
        {
            AllowDarkModeForWindow(child, dark);
            classBuf.Clear();
            if (GetClassName(child, classBuf, classBuf.Capacity) > 0 &&
                ThemedShellClasses.Contains(classBuf.ToString()))
            {
                SetWindowTheme(child, subApp, null);
                _ = SendMessageTimeout(child, WmThemeChanged, IntPtr.Zero, IntPtr.Zero,
                    SmtoAbortIfHung, 200, out _);
            }
            return true;
        }, IntPtr.Zero);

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
