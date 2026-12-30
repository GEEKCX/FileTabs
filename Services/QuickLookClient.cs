using System.IO;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;

namespace FileTabs;

internal enum QuickLookHandoff
{
    /// <summary>已交给本机 QuickLook。</summary>
    Sent,
    /// <summary>QuickLook 没在运行或通信失败，改用内置预览。</summary>
    Unavailable,
    /// <summary>QuickLook 在线，但这一项留给内置预览（云端占位、压缩包内条目等）。</summary>
    UseBuiltIn,
}

/// <summary>
/// 通过命名管道调用本机运行中的 QuickLook（QL-Win/QuickLook）。
/// 协议是单行文本 "QuickLook.App.PipeMessages.&lt;命令&gt;|路径|"。
/// </summary>
internal static class QuickLookClient
{
    internal const string Toggle = "Toggle";
    internal const string Switch = "Switch";
    internal const string Close = "Close";

    internal const int VkReturn = 0x0D;
    internal const int VkEscape = 0x1B;
    internal const int VkSpace = 0x20;

    private const int ConnectTimeoutMs = 500;
    private const int ErrorSemTimeout = 121;
    // QuickLook 会丢弃尚未执行的上一条命令；Toggle 之后紧跟 Switch 可能让预览打不开。
    private const int SettleAfterToggleMs = 200;

    private static readonly string DefaultPipeName = BuildPipeName();

    private static readonly object Gate = new();
    private static Task _tail = Task.CompletedTask;
    private static long _lastToggleAt = long.MinValue / 2;
    private static int _switchVersion;

    private static string BuildPipeName()
    {
        using var identity = WindowsIdentity.GetCurrent();
        return "QuickLook.App.Pipe." + identity.User?.Value;
    }

    internal static bool IsAvailable() => IsAvailable(DefaultPipeName);

    /// <summary>
    /// 只查询管道是否存在，不建立连接：QuickLook 的服务端收到空连接会
    /// 抛异常并停止监听，所以探测绝不能连上再断开。
    /// </summary>
    internal static bool IsAvailable(string pipeName)
        => WaitNamedPipe(@"\\.\pipe\" + pipeName, 1)
           || Marshal.GetLastWin32Error() == ErrorSemTimeout;

    internal static string FormatMessage(string command, string? path)
        => $"QuickLook.App.PipeMessages.{command}|{path}|\r\n";

    /// <summary>尝试把预览交给 QuickLook；所有阻塞操作都在后台线程。</summary>
    internal static Task<QuickLookHandoff> ToggleAsync(string path)
    {
        Interlocked.Increment(ref _switchVersion);
        return Enqueue(() =>
        {
            var result = TryHandOff(DefaultPipeName, Toggle, path);
            if (result == QuickLookHandoff.Sent) _lastToggleAt = Environment.TickCount64;
            return result;
        });
    }

    /// <summary>预览开着时跟随选中项；连续切换只发最后一项。</summary>
    internal static void SwitchTo(string path)
    {
        var version = Interlocked.Increment(ref _switchVersion);
        _ = Enqueue(() =>
        {
            WaitForToggleToSettle();
            if (version == Volatile.Read(ref _switchVersion)) TryHandOff(DefaultPipeName, Switch, path);
            return true;
        });
    }

    internal static void ClosePreview()
    {
        Interlocked.Increment(ref _switchVersion);
        _ = Enqueue(() =>
        {
            WaitForToggleToSettle();
            return TrySend(DefaultPipeName, Close, null);
        });
    }

    private static void WaitForToggleToSettle()
    {
        var remaining = SettleAfterToggleMs - (Environment.TickCount64 - _lastToggleAt);
        if (remaining > 0) Thread.Sleep((int)remaining);
    }

    internal static QuickLookHandoff TryHandOff(string pipeName, string command, string path)
    {
        if (!IsAvailable(pipeName)) return QuickLookHandoff.Unavailable;
        try
        {
            // QuickLook 会直接读取内容，云端占位文件留给内置预览，避免触发下载。
            if (CloudFileGuard.IsCloudPlaceholder(File.GetAttributes(path))) return QuickLookHandoff.UseBuiltIn;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException
            or ArgumentException or NotSupportedException)
        {
            // QuickLook 对不存在的路径（如压缩包内条目）没有任何反应。
            return QuickLookHandoff.UseBuiltIn;
        }
        if (!IsSendablePath(path)) return QuickLookHandoff.UseBuiltIn;
        return TrySend(pipeName, command, path) ? QuickLookHandoff.Sent : QuickLookHandoff.Unavailable;
    }

    // 分隔符或换行会破坏单行协议。
    private static bool IsSendablePath(string path)
        => path.AsSpan().IndexOfAny('|', '\r', '\n') < 0;

    internal static bool TrySend(string pipeName, string command, string? path)
    {
        if (path is not null && !IsSendablePath(path)) return false;
        if (!IsAvailable(pipeName)) return false;
        try
        {
            using var pipe = new NamedPipeClientStream(".", pipeName, PipeDirection.Out);
            pipe.Connect(ConnectTimeoutMs);
            pipe.Write(Encoding.UTF8.GetBytes(FormatMessage(command, path)));
            pipe.Flush();
            return true;
        }
        catch (Exception ex) when (ex is IOException or TimeoutException
            or UnauthorizedAccessException or InvalidOperationException)
        {
            AppStorage.Log($"QuickLook pipe {command} failed: {ex.GetType().Name}: {ex.Message}");
            return false;
        }
    }

    /// <summary>按发出顺序串行执行。</summary>
    private static Task<T> Enqueue<T>(Func<T> work)
    {
        lock (Gate)
        {
            var next = _tail.ContinueWith(_ => work(), CancellationToken.None,
                TaskContinuationOptions.None, TaskScheduler.Default);
            _tail = next;
            return next;
        }
    }

    /// <summary>
    /// 空格是否当作预览键。与 QuickLook 自身一致：刚敲过其它键的 1 秒内，
    /// 空格属于按文件名定位的输入，留给列表处理。
    /// </summary>
    internal static bool IsPreviewSpace(long nowMs, long lastTypingMs)
        => nowMs - lastTypingMs >= 1000;

    /// <summary>会参与按文件名定位的按键：数字、字母、小键盘和符号键。</summary>
    internal static bool IsTypingKey(int vk)
        => vk is >= 0x30 and <= 0x5A or >= 0x60 and <= 0x6F or >= 0xBA and <= 0xE2;

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool WaitNamedPipe(string name, uint timeout);
}
