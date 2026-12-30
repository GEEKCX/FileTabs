using System;
using System.Runtime.InteropServices;
using System.Threading;
// WinForms (UseWindowsForms) also defines Timer; the thread-pool one is meant.
using Timer = System.Threading.Timer;

namespace FileTabs;

/// <summary>
/// 窗口隐藏到托盘后的空闲瘦身：持续 60 秒没有重新显示才执行，重新显示
/// 立即取消计时。执行时清掉地址栏补全与文件夹大小缓存，做一次优化 GC，
/// 再调用 SetProcessWorkingSetSize(-1, -1) 把工作集还给系统。
///
/// 计时用 System.Threading.Timer（不依赖 WPF Dispatcher），测试通过注入
/// 时钟与 TryTrim 做确定性调度断言，不真的等 60 秒。
/// </summary>
public sealed class IdleMemoryTrimmer : IDisposable
{
    public static readonly TimeSpan DefaultIdleDelay = TimeSpan.FromSeconds(60);

    private readonly TimeSpan _idleDelay;
    private readonly Action _trim;
    private readonly Func<DateTime> _clock;
    private readonly Timer _timer;
    private readonly object _gate = new();

    private bool _hidden;
    private DateTime _hiddenAtUtc;
    private bool _disposed;

    public IdleMemoryTrimmer(Action trim)
        : this(trim, DefaultIdleDelay, static () => DateTime.UtcNow)
    {
    }

    internal IdleMemoryTrimmer(Action trim, TimeSpan idleDelay, Func<DateTime> clock)
    {
        _trim = trim;
        _idleDelay = idleDelay;
        _clock = clock;
        _timer = new Timer(static state => ((IdleMemoryTrimmer)state!).Tick(), this,
            Timeout.Infinite, Timeout.Infinite);
    }

    /// <summary>窗口可见性变化：显示立即取消，隐藏才重新从零计时。</summary>
    public void SetVisible(bool visible)
    {
        if (visible)
        {
            Cancel();
        }
        else
        {
            Schedule();
        }
    }

    private void Schedule()
    {
        lock (_gate)
        {
            if (_hidden || _disposed) return;
            _hidden = true;
            _hiddenAtUtc = _clock();
            _timer.Change(_idleDelay, Timeout.InfiniteTimeSpan);
        }
    }

    private void Cancel()
    {
        lock (_gate)
        {
            _hidden = false;
            _timer.Change(Timeout.Infinite, Timeout.Infinite);
        }
    }

    private void Tick()
    {
        if (_disposed) return;
        lock (_gate)
        {
            if (!_hidden || _disposed) return;
            var remaining = _idleDelay - (_clock() - _hiddenAtUtc);
            if (remaining > TimeSpan.Zero)
            {
                // 定时器可能早到几毫秒；补足剩余时间，不提前瘦身。
                _timer.Change(remaining, Timeout.InfiniteTimeSpan);
                return;
            }
            _hidden = false;
            _timer.Change(Timeout.Infinite, Timeout.Infinite);
        }
        SafeTrim();
    }

    /// <summary>测试用：只在隐藏满 60 秒后执行一次，返回是否真的执行。</summary>
    internal bool TryTrim(DateTime nowUtc)
    {
        lock (_gate)
        {
            if (_disposed || !_hidden) return false;
            if (nowUtc - _hiddenAtUtc < _idleDelay) return false;
            _hidden = false;
            _timer.Change(Timeout.Infinite, Timeout.Infinite);
        }
        SafeTrim();
        return true;
    }

    private void SafeTrim()
    {
        try
        {
            _trim();
        }
        catch (Exception)
        {
            // 瘦身是后台尽力而为；清缓存/GC/工作集失败不能影响窗口。
        }
    }

    /// <summary>
    /// 实际瘦身动作：清空两个短时缓存、执行优化 GC、再修剪工作集。
    /// 可从后台线程调用；两个缓存都是并发字典。
    /// </summary>
    public static void TrimIdleMemory()
    {
        DirectoryListingCache.Invalidate(null);
        FolderSizeCache.Invalidate(null);
        LocalSearchScanCache.Invalidate();

        GC.Collect(GC.MaxGeneration, GCCollectionMode.Optimized,
            blocking: false, compacting: true);
        GC.WaitForPendingFinalizers();
        GC.Collect(GC.MaxGeneration, GCCollectionMode.Optimized,
            blocking: false, compacting: true);

        try
        {
            SetProcessWorkingSetSize(GetCurrentProcess(), new IntPtr(-1), new IntPtr(-1));
        }
        catch (Exception ex) when (ex is EntryPointNotFoundException or DllNotFoundException)
        {
            // 某些受限环境没有这个入口；GC 已完成，工作集交给系统自然回收。
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            _hidden = false;
            _timer.Change(Timeout.Infinite, Timeout.Infinite);
        }
        _timer.Dispose();
    }

    [DllImport("kernel32.dll")]
    private static extern IntPtr GetCurrentProcess();

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetProcessWorkingSetSize(
        IntPtr process, IntPtr minimumWorkingSetSize, IntPtr maximumWorkingSetSize);
}
