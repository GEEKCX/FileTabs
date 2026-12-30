using System.Diagnostics;
using System.IO;

namespace FileTabs;

internal sealed record FastTransferOutcome(
    FastTransferKind Kind, string Destination, int Completed, bool Cancelled, TimeSpan Elapsed,
    IReadOnlyList<string> AffectedFolders, FastTransferUndo? Undo);

internal sealed record FastTransferUndoOutcome(int Undone, int Skipped, IReadOnlyList<string> AffectedFolders);

internal enum FastUndoClaim { None, Certain, Uncertain }

/// <summary>
/// 快速传输的调度：串行执行、失败回退系统引擎、维护撤销记录。
/// 事件可能在后台线程触发。
/// </summary>
internal sealed class FastTransferService
{
    private const int MaxHistory = 10;

    internal delegate Task ShellTransfer(
        FastTransferKind kind, IReadOnlyList<(IReadOnlyList<string> Sources, string Destination)> batches, IntPtr owner);

    internal static FastTransferService? Current { get; set; }

    private readonly FastTransferOptions _options;
    private readonly FileOperationTracker _tracker;
    private readonly ShellTransfer _shell;
    private readonly Func<IReadOnlyList<string>, IntPtr, Task> _recycle;
    private readonly Action _invalidate;
    private readonly SemaphoreSlim _queue = new(1, 1);
    private readonly object _gate = new();
    private readonly List<FastTransferJob> _jobs = [];
    private readonly List<FastTransferUndo> _undo = [];
    private readonly List<FastTransferUndo> _redo = [];
    private FastUndoClaim _claim;
    private int _mutations;

    internal FastTransferService(
        FastTransferOptions options, FileOperationTracker tracker, ShellTransfer shell,
        Func<IReadOnlyList<string>, IntPtr, Task> recycle, Action invalidate)
    {
        _options = options;
        _tracker = tracker;
        _shell = shell;
        _recycle = recycle;
        _invalidate = invalidate;
    }

    internal event Action<FastTransferJob>? Started;
    internal event Action<FastTransferJob, FastTransferOutcome?>? Finished;

    internal FastTransferJob? ActiveJob
    {
        get { lock (_gate) return _jobs.FirstOrDefault(job => job.Phase != FastTransferPhase.Queued) ?? _jobs.FirstOrDefault(); }
    }

    internal int JobCount { get { lock (_gate) return _jobs.Count; } }

    internal FastTransferUndo? LastUndo { get { lock (_gate) return _undo.LastOrDefault(); } }
    internal FastTransferUndo? LastRedo { get { lock (_gate) return _redo.LastOrDefault(); } }
    internal FastUndoClaim Claim { get { lock (_gate) return _claim; } }
    internal bool HasHistory { get { lock (_gate) return _claim != FastUndoClaim.None; } }

    /// <summary>之后发生了别的文件操作，Ctrl+Z 交还给系统。</summary>
    internal void NoteOtherMutation()
    {
        lock (_gate)
        {
            _mutations++;
            _claim = FastUndoClaim.None;
            _redo.Clear();
        }
    }

    /// <summary>右键菜单或拖放之后，无法确定系统撤销栈有没有变化。</summary>
    internal void NotePossibleMutation()
    {
        lock (_gate)
        {
            if (_claim == FastUndoClaim.Certain) _claim = FastUndoClaim.Uncertain;
        }
    }

    internal void ResumeAll()
    {
        lock (_gate) foreach (var job in _jobs) job.SetPaused(false);
    }

    /// <summary>强制退出时取消传输，给大文件一点时间清掉半成品。</summary>
    internal void CancelAllAndWait(TimeSpan limit)
    {
        lock (_gate)
        {
            if (_jobs.Count == 0) return;
            foreach (var job in _jobs) job.Cancel();
        }
        var watch = Stopwatch.StartNew();
        while (watch.Elapsed < limit)
        {
            lock (_gate)
            {
                if (_jobs.All(job => job.Phase == FastTransferPhase.Fallback)) return;
            }
            Thread.Sleep(20);
        }
    }

    internal Task RunAsync(FastTransferKind kind, IReadOnlyList<string> sources, string destination, IntPtr owner)
        => RunGuardedAsync(kind, sources.ToArray(), destination, owner, isRedo: false);

    /// <summary>调用方只处理常见的文件错误，其余异常转成 IOException，避免带崩界面。</summary>
    private async Task RunGuardedAsync(
        FastTransferKind kind, string[] sources, string destination, IntPtr owner, bool isRedo)
    {
        try
        {
            await RunCoreAsync(kind, sources, destination, owner, isRedo).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not (OperationCanceledException or IOException or UnauthorizedAccessException
            or System.Runtime.InteropServices.ExternalException))
        {
            throw new IOException(ex.Message, ex);
        }
    }

    private async Task RunCoreAsync(
        FastTransferKind kind, string[] sources, string destination, IntPtr owner, bool isRedo)
    {
        var job = new FastTransferJob(kind, destination);
        lock (_gate) _jobs.Add(job);
        _tracker.Begin();
        FastTransferOutcome? outcome = null;
        var entered = false;
        try
        {
            Started?.Invoke(job);
            await _queue.WaitAsync().ConfigureAwait(false);
            entered = true;
            if (job.IsCancelled) throw new OperationCanceledException();
            job.Phase = FastTransferPhase.Scanning;
            int mutationsBefore;
            lock (_gate) mutationsBefore = _mutations;

            var watch = Stopwatch.StartNew();
            var (plan, result) = await Task.Run(() =>
            {
                var planned = FastTransferEngine.TryPlan(kind, sources, destination, job, _options, out var reason);
                if (planned is null)
                {
                    LastFallbackReason = reason;
                    return ((FastTransferPlan?)null, (FastTransferResult?)null);
                }
                return (planned, FastTransferEngine.Execute(planned, job, _options));
            }).ConfigureAwait(false);

            if (plan is null || result is null || result.Aborted)
            {
                if (job.IsCancelled) throw new OperationCanceledException();
                // 系统引擎可能长时间停在确认框上，不占着队列。
                _queue.Release();
                entered = false;
                job.Phase = FastTransferPhase.Fallback;
                lock (_gate) _jobs.Remove(job);
                Finished?.Invoke(job, null);
                job.Release();
                NoteOtherMutation();
                await _shell(kind, [(sources, destination)], owner).ConfigureAwait(false);
                return;
            }

            var affected = new List<string> { plan.Destination };
            if (kind == FastTransferKind.Move)
            {
                affected.AddRange(plan.Tops.Select(top => Path.GetDirectoryName(top.Source)!)
                    .Distinct(StringComparer.OrdinalIgnoreCase));
            }

            Exception? failure = null;
            if (result.Leftovers.Count > 0)
            {
                job.Phase = FastTransferPhase.Fallback;
                try
                {
                    await _shell(kind, Group(result.Leftovers.Select(l => (l.Source, l.Destination))), owner)
                        .ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    failure = ex;
                }
            }

            var undo = await Task.Run(() =>
            {
                foreach (var folder in affected) FastTransferNative.NotifyFolderChanged(folder);
                try { return FastTransferEngine.RecordUndo(plan, result); }
                catch (Exception) { return null; }
            }).ConfigureAwait(false);
            _invalidate();

            lock (_gate)
            {
                if (!isRedo) _redo.Clear();
                if (undo is not null)
                {
                    _undo.Add(undo);
                    if (_undo.Count > MaxHistory) _undo.RemoveAt(0);
                }
                // 传输期间用户又做了别的操作，先后顺序说不准。
                _claim = undo is null ? FastUndoClaim.None
                    : mutationsBefore == _mutations ? FastUndoClaim.Certain : FastUndoClaim.Uncertain;
            }

            var cancelled = result.Cancelled || failure is OperationCanceledException;
            outcome = new FastTransferOutcome(kind, plan.Destination, result.Completed, cancelled,
                watch.Elapsed, affected, undo);
            if (failure is not null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(failure);
            if (result.Cancelled) throw new OperationCanceledException();
        }
        finally
        {
            if (entered) _queue.Release();
            bool removed;
            lock (_gate) removed = _jobs.Remove(job);
            job.Release();
            _tracker.End();
            if (removed) Finished?.Invoke(job, outcome);
        }
    }

    internal string? LastFallbackReason { get; private set; }

    private static List<(IReadOnlyList<string> Sources, string Destination)> Group(
        IEnumerable<(string Source, string Destination)> items)
        => items.GroupBy(item => item.Destination, StringComparer.OrdinalIgnoreCase)
            .Select(group => ((IReadOnlyList<string>)group.Select(item => item.Source).ToList(), group.Key))
            .ToList();

    internal Task<FastTransferUndoCheck> CheckUndoAsync(FastTransferUndo undo)
        => Task.Run(() => FastTransferEngine.CheckUndo(undo));

    internal async Task<FastTransferUndoOutcome> UndoAsync(
        FastTransferUndo undo, FastTransferUndoCheck check, IntPtr owner)
    {
        lock (_gate)
        {
            if (!_undo.Remove(undo)) throw new OperationCanceledException();
        }
        _tracker.Begin();
        var affected = new List<string> { undo.Destination };
        if (undo.Kind == FastTransferKind.Move)
        {
            affected.AddRange(undo.Entries.Select(entry => Path.GetDirectoryName(entry.Source)!)
                .Distinct(StringComparer.OrdinalIgnoreCase));
        }
        var undone = new List<FastTransferUndoEntry>();
        try
        {
            await _queue.WaitAsync().ConfigureAwait(false);
            try
            {
                // 确认框打开期间文件可能又被替换，执行前再核对一次身份。
                var ready = await Task.Run(() =>
                {
                    var ids = FastTransferEngine.IdentitiesOf(check.Ready.Select(entry => entry.Target).ToList());
                    return check.Ready.Where(entry => ids.TryGetValue(entry.Target, out var id) && id == entry.Id).ToList();
                }).ConfigureAwait(false);

                try
                {
                    if (ready.Count > 0 && undo.Kind == FastTransferKind.Copy)
                    {
                        await _recycle(ready.Select(entry => entry.Target).ToList(), owner).ConfigureAwait(false);
                    }
                    else if (ready.Count > 0)
                    {
                        var failed = await Task.Run(() => FastTransferEngine.MoveBack(ready)).ConfigureAwait(false);
                        if (failed.Count > 0)
                        {
                            await _shell(FastTransferKind.Move,
                                Group(failed.Select(entry => (entry.Target, Path.GetDirectoryName(entry.Source)!))), owner)
                                .ConfigureAwait(false);
                        }
                    }
                }
                finally
                {
                    undone = await Task.Run(() =>
                    {
                        foreach (var folder in affected) FastTransferNative.NotifyFolderChanged(folder);
                        return ready.Where(entry => FastTransferNative.IsMissing(entry.Target)
                            && (undo.Kind == FastTransferKind.Copy || !FastTransferNative.IsMissing(entry.Source))).ToList();
                    }).ConfigureAwait(false);
                    _invalidate();
                }
            }
            finally
            {
                _queue.Release();
            }
        }
        finally
        {
            lock (_gate)
            {
                if (undone.Count > 0) _redo.Add(undo with { Entries = undone });
                else if (check.Ready.Count > 0) _undo.Add(undo);
                if (_undo.Count == 0 && _redo.Count == 0) _claim = FastUndoClaim.None;
            }
            _tracker.End();
        }
        return new FastTransferUndoOutcome(undone.Count, undo.Entries.Count - undone.Count, affected);
    }

    internal Task RedoAsync(IntPtr owner)
    {
        FastTransferUndo redo;
        lock (_gate)
        {
            if (_redo.Count == 0) return Task.CompletedTask;
            redo = _redo[^1];
            _redo.RemoveAt(_redo.Count - 1);
        }
        return RunGuardedAsync(redo.Kind, redo.Entries.Select(entry => entry.Source).ToArray(), redo.Destination, owner, isRedo: true);
    }
}
