using System.IO;

namespace FileTabs;

/// <summary>
/// 跟踪一个标签的文件列表是否可以显示，并决定加载遮罩最多等多久。
/// 纯状态，不依赖窗口，便于单测。
/// </summary>
internal sealed class ViewReadiness
{
    /// <summary>超大目录（WinSxS 实测约 3.4 秒）留足余量。</summary>
    public static readonly TimeSpan FolderWaitLimit = TimeSpan.FromSeconds(10);

    /// <summary>控制面板等虚拟位置可能从不报告枚举完成，等待要短。</summary>
    public static readonly TimeSpan ShellLocationWaitLimit = TimeSpan.FromSeconds(3);

    private bool _navigationPending;
    private bool _enumeratedWhilePending;
    private long _completedAt;
    private TimeSpan _waitLimit = FolderWaitLimit;

    public bool IsReady { get; private set; }

    /// <summary>
    /// 导航开始时旧列表仍在屏幕上，保持原状态。导航失败或一直没有结果时，
    /// 切回这个标签不会重新进入加载状态。
    /// </summary>
    public void BeginNavigation()
    {
        _navigationPending = true;
        _enumeratedWhilePending = false;
    }

    public void CompleteNavigation(string? path, long nowMilliseconds)
    {
        IsReady = _navigationPending && _enumeratedWhilePending;
        _navigationPending = false;
        _enumeratedWhilePending = false;
        _completedAt = nowMilliseconds;
        _waitLimit = WaitLimitFor(path);
    }

    public void FailNavigation()
    {
        _navigationPending = false;
        _enumeratedWhilePending = false;
    }

    public void MarkEnumerated()
    {
        IsReady = true;
        if (_navigationPending) _enumeratedWhilePending = true;
    }

    /// <summary>等待超时：放行显示，之后切回也不再等待。</summary>
    public void GiveUpWaiting() => IsReady = true;

    /// <summary>导航完成后还能再等多久；为零表示应当立即显示。</summary>
    public TimeSpan RemainingWait(long nowMilliseconds)
    {
        if (IsReady) return TimeSpan.Zero;
        var remaining = _waitLimit - TimeSpan.FromMilliseconds(Math.Max(0, nowMilliseconds - _completedAt));
        return remaining > TimeSpan.Zero ? remaining : TimeSpan.Zero;
    }

    public void Reset()
    {
        IsReady = false;
        _navigationPending = false;
        _enumeratedWhilePending = false;
        _completedAt = 0;
        _waitLimit = FolderWaitLimit;
    }

    public static TimeSpan WaitLimitFor(string? path)
        => !string.IsNullOrWhiteSpace(path) && Path.IsPathFullyQualified(path)
            ? FolderWaitLimit
            : ShellLocationWaitLimit;
}
