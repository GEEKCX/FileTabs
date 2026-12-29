using System;
using System.IO;

namespace FileTabs;

/// <summary>
/// Entry point. The registry switches are handled before any WPF object
/// exists: App.xaml declares StartupUri, so constructing the Application and
/// calling Shutdown() during startup still creates the main window, which then
/// overwrites the saved session with an empty tab list.
/// </summary>
internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        StartupTiming.Mark("process-main");
        // WPF's default adorner selection paints over the glyphs, so
        // SelectionTextBrush is ignored and an opaque highlight hides the text.
        AppContext.SetSwitch(
            "Switch.System.Windows.Controls.Text.UseAdornerForTextboxSelectionRendering",
            false);

        if (args.Length > 0)
        {
            // Registry-redirected Directory/Drive opens arrive here before any
            // WPF object exists: a transient IShellWindows handshake may need
            // to run, and a hot start should return without constructing App.
            if (ShellOpenBroker.TryGetShellOpenPath(args, out var shellOpenPath))
            {
                var outcome = ShellOpenBroker.Handle(shellOpenPath);
                if (!outcome.StartApplication) return 0;
                App.PendingShellOpen = outcome.Target;
            }
            else
            {
                // The redirect verbs accept --dry-run to preview without writing;
                // detect it before the switch so verb and flag can appear in
                // either order (Program.cs has no WPF object yet, so printing to
                // the console here is safe).
                bool redirectDryRun =
                    args.Contains("--dry-run", StringComparer.Ordinal);
                switch (args[0])
                {
                    case "--install-redirect":
                        if (redirectDryRun)
                        {
                            EnsureConsole();
                            NativeRedirect.PreviewInstall();
                        }
                        else
                        {
                            NativeRedirect.Install();
                        }
                        return 0;
                    case "--uninstall-redirect":
                        if (redirectDryRun)
                        {
                            EnsureConsole();
                            NativeRedirect.PreviewUninstall();
                        }
                        else
                        {
                            NativeRedirect.Uninstall();
                        }
                        return 0;
                    // 外部工具集成协议（只读 + 导航）：输出一行 JSON，不创建
                    // 窗口。有运行中的实例时经管道转发，否则 state / commands
                    // 读数据目录快照。
                    case "--api":
                        EnsureConsole();
                        return IntegrationApiCli.Run(args);
                    // 只读 MCP 服务（JSON-RPC 2.0 over stdio）：stdout 只输出
                    // NDJSON，不能调用 EnsureConsole，也不能打印非协议内容。
                    case "--mcp-stdio":
                        return McpStdioServer.Run();
                    // 主进程自己下发壳层主题时，深色分割条不会重绘。这个开关
                    // 在独立进程里补一次，不创建窗口，也不抢单实例。
                    case ShellThemeHelper.Argument:
                        return ShellThemeHelper.Run(args);
                    // Benchmarks the filesystem paths that make the UI stall. It
                    // runs before WPF exists and returns without a message loop.
                    case "--bench":
                        return BenchCommand.Run(args);
                }
            }
        }

        var app = new App();
        app.InitializeComponent();
        return app.Run();
    }

    // A WinExe has no console of its own. Attach to the launching shell so
    // the --* --dry-run previews can print to stdout (mirrors the approach
    // BenchCommand.EnsureConsole uses for --bench); with output redirected to
    // a file it still lands there because the process inherits that handle.
    private const uint AttachParentProcess = 0xFFFFFFFF;

    [System.Runtime.InteropServices.DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool AttachConsole(uint dwProcessId);

    [System.Runtime.InteropServices.DllImport("kernel32.dll")]
    private static extern IntPtr GetConsoleWindow();

    private static void EnsureConsole()
    {
        try
        {
            if (GetConsoleWindow() == IntPtr.Zero)
            {
                if (!AttachConsole(AttachParentProcess)) { /* no console; fine */ }
            }
            Console.OutputEncoding = new System.Text.UTF8Encoding(false);
        }
        catch (IOException)
        {
            // No usable console; output is simply unavailable.
        }
    }
}
