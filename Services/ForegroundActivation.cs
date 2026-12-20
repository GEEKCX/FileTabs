using System.Runtime.InteropServices;

namespace FileTabs;

/// <summary>
/// 把已运行的 FileTabs 主窗口带到前台并聚焦。外部软件打开文件夹时（重定向
/// 第二实例、接管原生 Explorer 窗口、集成协议 open），发起动作的软件仍持有
/// Windows 前台锁，普通的 Activate()/SetForegroundWindow() 会被系统拒绝，窗口
/// 只在任务栏闪烁而不会激活。这里按“前台权限转交 → 输入队列附加 → 解锁前台锁
/// → 任务栏入口”逐级兜底，并用 GetForegroundWindow 读回确认。
/// </summary>
internal static class ForegroundActivation
{
    // AllowSetForegroundWindow 的 ASFW_ANY：允许任意进程设置前台窗口。
    private const uint AsfwAny = 0xFFFFFFFF;
    private const byte VkMenu = 0x12;
    private const byte AltScanCode = 0x38;
    private const uint KeyEventFKeyUp = 0x0002;

    /// <summary>
    /// 被前台程序拉起的短命进程（第二实例、--api CLI）把前台权限转交给正在
    /// 运行的实例。系统规定只有前台进程或由前台进程启动的进程能调用它；失败
    /// 时主实例里的输入队列附加与 Alt 解锁仍会兜底。
    /// </summary>
    internal static void AllowRunningInstanceToTakeForeground()
        => _ = AllowSetForegroundWindow(AsfwAny);

    internal static bool IsForeground(IntPtr hwnd)
        => hwnd != IntPtr.Zero && GetForegroundWindow() == hwnd;

    internal static IntPtr GetForegroundWindowHandle() => GetForegroundWindow();

    /// <summary>
    /// 需要把当前线程挂接过去的输入队列线程，按挂接顺序：先前台窗口线程，
    /// 再目标窗口线程；跳过 0、当前线程和重复项。解挂按相反顺序进行。
    /// </summary>
    internal static uint[] PlanInputQueueAttachments(
        uint currentThread, uint foregroundThread, uint targetThread)
    {
        var threads = new List<uint>(2);
        if (foregroundThread != 0 && foregroundThread != currentThread)
        {
            threads.Add(foregroundThread);
        }
        if (targetThread != 0 && targetThread != currentThread
            && !threads.Contains(targetThread))
        {
            threads.Add(targetThread);
        }
        return threads.ToArray();
    }

    /// <summary>
    /// 强制把 hwnd 设为前台活动窗口，返回是否已读回确认。必须在拥有消息队列的
    /// GUI 线程上调用（AttachThreadInput 的前提）。
    /// </summary>
    internal static bool BringToForeground(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero) return false;
        if (IsForeground(hwnd)) return true;

        // 1) 与当前前台窗口线程共享输入队列：同一完整性级别下，系统会放行
        //    本线程的 SetForegroundWindow。
        var currentThread = GetCurrentThreadId();
        var foreground = GetForegroundWindow();
        var foregroundThread = foreground != IntPtr.Zero
            ? GetWindowThreadProcessId(foreground, out _)
            : 0u;
        var targetThread = GetWindowThreadProcessId(hwnd, out _);
        var attachments = PlanInputQueueAttachments(
            currentThread, foregroundThread, targetThread);
        var attached = new List<uint>(attachments.Length);
        foreach (var thread in attachments)
        {
            if (AttachThreadInput(currentThread, thread, true)) attached.Add(thread);
        }
        try
        {
            _ = BringWindowToTop(hwnd);
            _ = SetForegroundWindow(hwnd);
        }
        finally
        {
            for (var i = attached.Count - 1; i >= 0; i--)
            {
                _ = AttachThreadInput(currentThread, attached[i], false);
            }
        }
        if (IsForeground(hwnd)) return true;

        // 2) 前台程序是管理员进程或现代应用时第 1 步会被 UIPI 拒绝。系统规定
        //    「用户按下 Alt」后放行 SetForegroundWindow，这里补一次完整的
        //    Alt 按下 + 抬起；随即切走焦点，不会在前台程序里留下菜单状态。
        keybd_event(VkMenu, AltScanCode, 0, UIntPtr.Zero);
        keybd_event(VkMenu, AltScanCode, KeyEventFKeyUp, UIntPtr.Zero);
        _ = SetForegroundWindow(hwnd);
        if (IsForeground(hwnd)) return true;

        // 3) 任务栏切换同款系统入口兜底。
        SwitchToThisWindow(hwnd, true);
        return IsForeground(hwnd);
    }

    [DllImport("user32.dll")]
    private static extern bool AllowSetForegroundWindow(uint processId);

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint processId);

    [DllImport("user32.dll")]
    private static extern bool AttachThreadInput(uint idAttach, uint idAttachTo, bool fAttach);

    [DllImport("user32.dll")]
    private static extern bool BringWindowToTop(IntPtr hwnd);

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hwnd);

    [DllImport("user32.dll")]
    private static extern void keybd_event(byte vKey, byte scanCode, uint flags, UIntPtr extraInfo);

    [DllImport("user32.dll")]
    private static extern void SwitchToThisWindow(IntPtr hwnd, bool altTab);

    [DllImport("kernel32.dll")]
    private static extern uint GetCurrentThreadId();
}
