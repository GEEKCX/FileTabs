namespace FileTabs;

/// <summary>记录正在后台进行的文件操作，供退出前判断是否需要等待。</summary>
internal sealed class FileOperationTracker
{
    private readonly object _gate = new();
    private int _active;
    private TaskCompletionSource? _idle;

    public bool IsBusy
    {
        get { lock (_gate) return _active > 0; }
    }

    public void Begin()
    {
        lock (_gate)
        {
            if (_active++ == 0)
            {
                _idle = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            }
        }
    }

    public void End()
    {
        TaskCompletionSource? idle = null;
        lock (_gate)
        {
            if (_active == 0) return;
            if (--_active == 0)
            {
                idle = _idle;
                _idle = null;
            }
        }
        idle?.TrySetResult();
    }

    public Task WhenIdleAsync()
    {
        lock (_gate) return _idle?.Task ?? Task.CompletedTask;
    }

    /// <summary>用户主动退出时才询问；缩到托盘不会中断操作，系统关机不能拦。</summary>
    public static bool ShouldConfirmExit(bool busy, bool hideToTray, bool sessionEnding)
        => busy && !hideToTray && !sessionEnding;
}
