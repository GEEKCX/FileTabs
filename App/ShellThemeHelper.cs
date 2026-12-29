using System.Diagnostics;
using System.Runtime.InteropServices;

namespace FileTabs;

/// <summary>
/// 独立进程里给已经显示的文件列表补壳层主题。主进程自己调用
/// SetWindowTheme 时，导航树和列表之间的分割条会停在白色。
/// </summary>
internal static class ShellThemeHelper
{
    internal const string Argument = "--apply-shell-theme";

    [DllImport("user32.dll")]
    private static extern bool IsWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint processId);

    internal static int Run(string[] args)
    {
        if (args.Length < 3) return 1;
        if (!long.TryParse(args[1], out var raw) || raw == 0) return 1;
        var hwnd = new IntPtr(raw);
        if (!IsWindow(hwnd)) return 1;

        _ = GetWindowThreadProcessId(hwnd, out var processId);
        try
        {
            using var process = Process.GetProcessById((int)processId);
            if (!string.Equals(process.ProcessName, "FileTabs", StringComparison.OrdinalIgnoreCase))
            {
                return 1;
            }
        }
        catch (ArgumentException)
        {
            return 1;
        }

        var dark = string.Equals(args[2], "dark", StringComparison.OrdinalIgnoreCase);
        ThemeManager.ApplyShellThemeToWindow(hwnd, dark, redraw: false);
        return 0;
    }
}
