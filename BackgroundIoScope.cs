using System;
using System.Runtime.InteropServices;

namespace FileTabs;

/// <summary>可替换的后台 IO 线程模式后端，单测用它验证 Begin/End 配对。</summary>
internal interface IBackgroundIoNative
{
    bool Begin();

    void End();
}

/// <summary>
/// 后台扫描期间把当前线程降到 THREAD_MODE_BACKGROUND_BEGIN（低 CPU/IO
/// 优先级），结束再回到 THREAD_MODE_BACKGROUND_END。必须用 using 配对：
/// 线程池线程会被复用，漏掉 End 会让后续无关任务一直跑在后台模式。
///
/// 注意：Begin/End 都必须在同一个线程上调用。不要在 Begin 和 Dispose
/// 之间 await（线程池可能换线程，End 落在别的线程上，原线程永远留在
/// 后台模式）。FolderSizeCache 因此把 scope 放在 await 之后、纯同步的
/// ComputeSize 外面。
/// </summary>
public sealed class BackgroundIoScope : IDisposable
{
    private const int ThreadModeBackgroundBegin = 0x00010000;
    private const int ThreadModeBackgroundEnd = 0x00020000;

    private static readonly IBackgroundIoNative Os = new OsBackgroundIoNative();

    private readonly IBackgroundIoNative _native;
    private readonly bool _entered;
    private bool _disposed;

    private BackgroundIoScope(IBackgroundIoNative native, bool entered)
    {
        _native = native;
        _entered = entered;
    }

    /// <summary>进入背景 IO 模式；失败时也返回可 Dispose 的 scope（不会调 End）。</summary>
    public static BackgroundIoScope Enter()
        => new(Os, Os.Begin());

    internal static BackgroundIoScope Enter(IBackgroundIoNative native)
        => new(native, native.Begin());

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (_entered) _native.End();
    }

    private sealed class OsBackgroundIoNative : IBackgroundIoNative
    {
        public bool Begin()
            => SetThreadPriority(GetCurrentThread(), ThreadModeBackgroundBegin);

        public void End()
            => SetThreadPriority(GetCurrentThread(), ThreadModeBackgroundEnd);
    }

    [DllImport("kernel32.dll")]
    private static extern IntPtr GetCurrentThread();

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetThreadPriority(IntPtr thread, int priority);
}
