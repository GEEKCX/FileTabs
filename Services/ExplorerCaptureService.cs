using System.Collections.Concurrent;
using System.IO;
using System.Runtime.InteropServices;

namespace FileTabs;

/// <summary>
/// Where a captured Explorer window should land: the folder to view, plus the
/// item (file or folder) to select once that folder is shown.
/// </summary>
internal readonly record struct ExplorerCaptureTarget(string FolderPath, string? RevealPath);

internal enum ExplorerCaptureAction
{
    /// <summary>No location yet; poll again.</summary>
    Wait,

    /// <summary>A target is known; <see cref="ExplorerCaptureDecision.GraceMs"/>
    /// says how long to keep watching for a selection before settling.</summary>
    Settle,

    /// <summary>Not a folder view (Control Panel): hand the window back.</summary>
    GiveBack,
}

/// <summary>One poll's decision for a captured window. Pure and testable.</summary>
internal readonly record struct ExplorerCaptureDecision(
    ExplorerCaptureAction Action,
    ExplorerCaptureTarget? Target,
    int GraceMs);

/// <summary>
/// Native Explorer takeover: watch for Explorer windows as they are shown and
/// divert them into FileTabs. Uses EVENT_OBJECT_SHOW rather than *_CREATE:
/// Windows does not raise a create event for the top-level CabinetWClass
/// window (only for its children), but it does raise a show event.
/// </summary>
internal sealed class ExplorerCaptureService : IDisposable
{
    private const uint EVENT_SYSTEM_FOREGROUND = 0x0003;
    private const uint EVENT_OBJECT_SHOW = 0x8002;
    // Windows 8+: a cloaked window (virtual desktop / suspended UWP) becoming
    // visible again. Explorer windows can surface through this path too.
    private const uint EVENT_OBJECT_UNCLOAKED = 0x8018;
    private const uint WINEVENT_OUTOFCONTEXT = 0x0000;
    private const uint WINEVENT_SKIPOWNPROCESS = 0x0002;
    private const int OBJID_WINDOW = 0;
    private const string ExplorerWindowClass = "CabinetWClass";

    /// <summary>How long a reveal request's selection gets to show up before
    /// the viewed folder is used. Kept short: file reveals resolve on the
    /// first poll, so this only delays ordinary folder windows.</summary>
    private const int SelectionGraceMs = 120;

    /// <summary>Total polling budget for one captured window. The native
    /// window stays hidden for at most this long before it is given back.</summary>
    private const int ResolveBudgetMs = 650;

    // Progressive backoff: cheap early polls catch the selection that lands
    // just after the window is shown, without the old fixed 80ms sleep that
    // made every ordinary window wait a full second.
    private static readonly int[] PollDelaysMs = { 15, 20, 25, 35, 50 };

    private readonly object _gate = new();
    private readonly ConcurrentDictionary<int, long> _seenHwnds = new();
    // A captured window stays hidden until its tab exists. Anything that tries
    // to show/foreground/uncloak it again is answered with another SW_HIDE.
    private readonly ConcurrentDictionary<int, byte> _pendingHwnds = new();
    private readonly BlockingCollection<int> _captureQueue = new();
    // SetWinEventHook only stores the raw function pointer; without a strong
    // managed reference the delegate is collected and Windows calls freed
    // memory (failfast "callback on a garbage collected delegate").
    private readonly WinEventDelegate _winEventProcKeepAlive;
    private IntPtr _showHook;
    private IntPtr _foregroundHook;
    private IntPtr _uncloakHook;
    private Thread? _worker;
    private CancellationTokenSource? _workerCts;
    private long _pruneCounter;
    private bool _capturing;

    public ExplorerCaptureService()
    {
        _winEventProcKeepAlive = WinEventProc;
    }

    /// <summary>
    /// Fired after the native window was hidden and closed. The target names
    /// the folder to open and, for reveal requests, the item to select.
    /// </summary>
    public event Action<int, ExplorerCaptureTarget>? NewExplorerWindow;

    public bool IsCapturing => Volatile.Read(ref _capturing);

    public void Start()
    {
        lock (_gate)
        {
            if (_capturing) return;
            _capturing = true;
            MarkExistingWindowsAsSeen();

            var cts = new CancellationTokenSource();
            _workerCts = cts;
            // Shell.Application is an STA COM server. Creating it on a dedicated
            // STA thread (and reusing it) avoids the MTA->STA proxy hop that the
            // old per-capture Task.Run paid on every single COM call.
            _worker = new Thread(() => CaptureLoop(cts.Token))
            {
                IsBackground = true,
                Name = "FileTabs.ExplorerCapture",
            };
            _worker.SetApartmentState(ApartmentState.STA);
            _worker.Start();

            _showHook = SetWinEventHook(
                EVENT_OBJECT_SHOW, EVENT_OBJECT_SHOW,
                IntPtr.Zero, _winEventProcKeepAlive,
                idProcess: 0, idThread: 0,
                dwFlags: WINEVENT_OUTOFCONTEXT | WINEVENT_SKIPOWNPROCESS);
            _foregroundHook = SetWinEventHook(
                EVENT_SYSTEM_FOREGROUND, EVENT_SYSTEM_FOREGROUND,
                IntPtr.Zero, _winEventProcKeepAlive,
                idProcess: 0, idThread: 0,
                dwFlags: WINEVENT_OUTOFCONTEXT | WINEVENT_SKIPOWNPROCESS);
            _uncloakHook = SetWinEventHook(
                EVENT_OBJECT_UNCLOAKED, EVENT_OBJECT_UNCLOAKED,
                IntPtr.Zero, _winEventProcKeepAlive,
                idProcess: 0, idThread: 0,
                dwFlags: WINEVENT_OUTOFCONTEXT | WINEVENT_SKIPOWNPROCESS);
        }
        AppStorage.Log(
            $"{nameof(ExplorerCaptureService)} started, hooks=" +
            $"{_showHook}/{_foregroundHook}/{_uncloakHook}");
    }

    public void Stop()
    {
        Thread? worker;
        lock (_gate)
        {
            UnhookAll();
            _capturing = false;
            _workerCts?.Cancel();
            worker = _worker;
        }

        // Let an in-flight resolve observe cancellation before we hand its
        // window back; bounded so a stuck shell call can never hang exit.
        if (worker is not null && worker != Thread.CurrentThread)
        {
            _ = worker.Join(TimeSpan.FromSeconds(1));
        }

        lock (_gate)
        {
            _workerCts?.Dispose();
            _workerCts = null;
            _worker = null;
        }
        while (_captureQueue.TryTake(out _)) { }

        // Never leak a hidden window: whatever is still pending goes back to
        // the user exactly as it was before capture.
        foreach (var hwnd in _pendingHwnds.Keys)
        {
            GiveBack(hwnd, "service stopped");
        }
        AppStorage.Log($"{nameof(ExplorerCaptureService)} stopped.");
    }

    private void UnhookAll()
    {
        Unhook(ref _showHook);
        Unhook(ref _foregroundHook);
        Unhook(ref _uncloakHook);
    }

    private static void Unhook(ref IntPtr hook)
    {
        if (hook == IntPtr.Zero) return;
        _ = UnhookWinEvent(hook);
        hook = IntPtr.Zero;
    }

    /// <summary>
    /// Pre-populate the seen set so restored/minimized pre-existing windows
    /// are never mistaken for newly created ones.
    /// </summary>
    private void MarkExistingWindowsAsSeen()
    {
        _ = EnumWindows((hwnd, _) =>
        {
            if (IsExplorerWindow(hwnd))
            {
                _seenHwnds[(int)hwnd] = Environment.TickCount64;
            }
            return true;
        }, IntPtr.Zero);
    }

    /// <summary>Ask a captured (already hidden) Explorer window to close.</summary>
    public static void CloseWindow(int hwnd)
    {
        const uint WM_CLOSE = 0x0010;
        _ = PostMessage(new IntPtr(hwnd), WM_CLOSE, IntPtr.Zero, IntPtr.Zero);
    }

    /// <summary>
    /// Reliably transfer foreground focus to our own window even when another
    /// app currently owns the Windows foreground lock.
    /// </summary>
    internal static void BringToForeground(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero) return;
        var fg = GetForegroundWindow();
        if (fg == hwnd) return;

        var currentThread = GetCurrentThreadId();
        var fgThread = fg != IntPtr.Zero ? GetWindowThreadProcessId(fg, out _) : 0u;
        var attached = fgThread != 0 && fgThread != currentThread
            && AttachThreadInput(fgThread, currentThread, true);
        try
        {
            _ = BringWindowToTop(hwnd);
            _ = SetForegroundWindow(hwnd);
        }
        finally
        {
            if (attached) _ = AttachThreadInput(fgThread, currentThread, false);
        }
    }

    private void WinEventProc(
        IntPtr hook, uint evt, IntPtr hwnd, int idObject, int idChild,
        uint threadId, uint time)
    {
        // Top-level window only; child controls raise their own show events.
        if (idObject != OBJID_WINDOW || idChild != 0 || hwnd == IntPtr.Zero) return;
        if (!IsExplorerWindow(hwnd)) return;

        var captured = (int)hwnd;

        // The captured window must stay invisible until its tab exists.
        // Explorer re-shows it when the launching app tries to foreground it,
        // on a desktop/monitor change (uncloak), or on any later SHOW; hide it
        // again instead of resolving the same window twice.
        if (_pendingHwnds.ContainsKey(captured))
        {
            _ = ShowWindow(hwnd, SW_HIDE);
            AppStorage.Log($"Capture re-hide hwnd={captured} evt=0x{evt:X4}.");
            return;
        }

        // Only a fresh top-level show triggers takeover. Foreground/uncloak
        // are subscribed purely to keep an already captured window hidden.
        if (evt != EVENT_OBJECT_SHOW) return;

        // First sighting wins; later show events (restore, spotlight) reuse it.
        var now = Environment.TickCount64;
        if (!_seenHwnds.TryAdd(captured, now)) return;
        if (_pruneCounter++ % 64 == 0) PruneSeenEntries(now);

        // Ctrl+Shift is the documented escape hatch: force a real window.
        if (IsKeyDown(VK_CONTROL) && IsKeyDown(VK_SHIFT)) return;

        // Mark pending before hiding: the SW_HIDE / activation events that
        // follow are then recognised as "already being captured".
        _pendingHwnds[captured] = 0;
        _ = ShowWindow(hwnd, SW_HIDE);

        try
        {
            _captureQueue.Add(captured);
        }
        catch (Exception ex) when (ex is InvalidOperationException or ObjectDisposedException)
        {
            GiveBack(captured, "queue closed", forgetWindow: true);
        }
    }

    private void CaptureLoop(CancellationToken token)
    {
        object? shell = null;
        try
        {
            // Pre-warm Shell.Application off the UI thread so the first
            // reveal does not pay cold COM activation latency.
            try { shell = CreateShellApplication(); }
            catch (Exception) { /* retry lazily on first capture */ }

            while (!token.IsCancellationRequested)
            {
                int hwnd;
                try
                {
                    hwnd = _captureQueue.Take(token);
                }
                catch (OperationCanceledException) { break; }
                catch (InvalidOperationException) { break; }

                if (!_pendingHwnds.ContainsKey(hwnd)) continue;

                var startedAt = Environment.TickCount64;
                try
                {
                    var outcome = ResolveCapture(hwnd, token, ref shell, out var target);
                    if (outcome == CaptureOutcome.Target && target is { } resolved)
                    {
                        DispatchCapture(hwnd, resolved, startedAt);
                    }
                    else if (outcome == CaptureOutcome.GiveBack)
                    {
                        GiveBack(hwnd, "control panel");
                    }
                    else
                    {
                        GiveBack(hwnd, "no path", forgetWindow: true);
                    }
                }
                catch (Exception ex)
                {
                    AppStorage.Log($"Capture resolve failed for {hwnd}: {ex}");
                    GiveBack(hwnd, "resolve failed", forgetWindow: true);
                }
            }
        }
        finally
        {
            ReleaseShell(ref shell);
        }
    }

    private enum CaptureOutcome
    {
        Target,
        GiveBack,
        NoTarget,
    }

    /// <summary>
    /// Poll the captured window until a target is decided, the budget runs
    /// out, or the service stops. A selected item resolves on the first poll;
    /// a plain folder waits <see cref="SelectionGraceMs"/> in case the reveal
    /// selection is written just after the window appears.
    /// </summary>
    private static CaptureOutcome ResolveCapture(
        int hwnd, CancellationToken token, ref object? shell, out ExplorerCaptureTarget? target)
    {
        target = null;
        var deadline = Environment.TickCount64 + ResolveBudgetMs;
        ExplorerCaptureTarget? pending = null;
        var pendingSince = -1L;
        var step = 0;
        var pollFailureLogged = false;

        while (true)
        {
            try
            {
                shell ??= CreateShellApplication();
                if (shell is null) return CaptureOutcome.NoTarget;

                if (TryResolveOnce(
                        shell, hwnd,
                        out var location, out var selectedPath, out var selectedIsFolder))
                {
                    var decision = DecideCaptureTarget(location, selectedPath, selectedIsFolder);
                    switch (decision.Action)
                    {
                        case ExplorerCaptureAction.GiveBack:
                            return CaptureOutcome.GiveBack;
                        case ExplorerCaptureAction.Settle when decision.Target is { } candidate:
                            if (decision.GraceMs <= 0 || candidate.RevealPath is not null)
                            {
                                target = candidate;
                                return CaptureOutcome.Target;
                            }
                            pending = candidate;
                            if (pendingSince < 0) pendingSince = Environment.TickCount64;
                            if (Environment.TickCount64 - pendingSince >= decision.GraceMs)
                            {
                                target = pending;
                                return CaptureOutcome.Target;
                            }
                            break;
                    }
                }
            }
            catch (Exception ex)
            {
                if (!pollFailureLogged)
                {
                    pollFailureLogged = true;
                    AppStorage.Log(
                        $"Capture poll failed for hwnd={hwnd}: {ex.GetType().Name}: {ex.Message}");
                }
                // A dead Shell.Application (Explorer restarted mid-poll) is
                // rebuilt on the next iteration; other failures keep the
                // existing shell and just retry.
                if (ex is COMException or InvalidComObjectException)
                {
                    ReleaseShell(ref shell);
                }
            }

            var remaining = deadline - Environment.TickCount64;
            if (remaining <= 0 || token.IsCancellationRequested) break;
            var delay = PollDelaysMs[Math.Min(step, PollDelaysMs.Length - 1)];
            step++;
            var wait = (int)Math.Min(delay, remaining);
            if (token.WaitHandle.WaitOne(wait)) break;
        }

        if (pending is not null)
        {
            // A location was seen but its grace ran out (or we were stopped):
            // still open it rather than hand the user a native window.
            target = pending;
            return CaptureOutcome.Target;
        }
        return CaptureOutcome.NoTarget;
    }

    private void DispatchCapture(
        int hwnd, ExplorerCaptureTarget target, long startedAt)
    {
        var handler = NewExplorerWindow;
        if (!IsCapturing || handler is null)
        {
            GiveBack(hwnd,
                handler is null ? "no subscriber" : "service stopped");
            return;
        }
        if (!_pendingHwnds.TryRemove(hwnd, out _)) return;

        // Close before notifying: the tab still has to be created, and the
        // native window must not stay on screen for that whole round-trip.
        CloseWindow(hwnd);
        AppStorage.Log(
            $"Captured hwnd={hwnd} folder='{target.FolderPath}' " +
            $"reveal='{target.RevealPath}' resolved in " +
            $"{Environment.TickCount64 - startedAt}ms.");
        try
        {
            handler(hwnd, target);
        }
        catch (Exception ex)
        {
            // The window is already closing; a failing subscriber must not
            // kill the capture thread.
            AppStorage.Log($"Capture handler failed for hwnd={hwnd}: {ex}");
        }
    }

    private void GiveBack(int hwnd, string reason, bool forgetWindow = false)
    {
        // Whoever removes the pending entry owns the window; the loser of the
        // race must not touch it (it may already be gone).
        if (!_pendingHwnds.TryRemove(hwnd, out _)) return;
        if (forgetWindow)
        {
            _ = _seenHwnds.TryRemove(hwnd, out _);
        }
        _ = ShowWindow(new IntPtr(hwnd), SW_SHOW);
        AppStorage.Log($"Capture gave back hwnd={hwnd} ({reason}).");
    }

    private static object? CreateShellApplication()
    {
        var shellType = Type.GetTypeFromProgID("Shell.Application");
        return shellType is null ? null : Activator.CreateInstance(shellType);
    }

    private static void ReleaseShell(ref object? shell)
    {
        if (shell is null) return;
        try
        {
            _ = Marshal.FinalReleaseComObject(shell);
        }
        catch (Exception)
        {
            // Already released by COM shutdown; nothing left to do.
        }
        shell = null;
    }

    private void PruneSeenEntries(long now)
    {
        // Cheap size guard; entries are tiny so a loose cap is fine.
        foreach (var kv in _seenHwnds)
        {
            if (now - kv.Value > 300_000)
            {
                _ = _seenHwnds.TryRemove(kv.Key, out _);
            }
        }
    }

    private static bool IsKeyDown(int vk)
    {
        // High bit set = key currently down.
        return (GetAsyncKeyState(vk) & 0x8000) != 0;
    }

    /// <summary>
    /// Control Panel items resolve to composite parsing names like
    /// "::{26EE0668-...}\2\::{025A5937-...}" (root CLSID, category index,
    /// item CLSID). The root GUID belongs to the Control Panel folder.
    /// </summary>
    public static bool IsControlPanelPath(string path)
    {
        return path != null &&
               path.StartsWith("::{26EE0668-A00A-44D7-9371-BEB064C98683}",
                   StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Decide what to do with one poll's reading. Pure so the capture policy
    /// can be unit-tested without windows or COM.
    /// </summary>
    internal static ExplorerCaptureDecision DecideCaptureTarget(
        string? locationPath, string? selectedPath, bool selectedIsFolder)
    {
        if (!string.IsNullOrWhiteSpace(locationPath) && IsControlPanelPath(locationPath))
        {
            return new(ExplorerCaptureAction.GiveBack, null, 0);
        }

        if (!string.IsNullOrWhiteSpace(selectedPath))
        {
            if (selectedIsFolder)
            {
                // Opening a folder: same semantics as before, no reveal item.
                return new(ExplorerCaptureAction.Settle,
                    new ExplorerCaptureTarget(selectedPath, null), 0);
            }

            // Reveal request: the containing folder is where the tab must go.
            // The selection itself is the only place that names it, so it wins
            // over the viewed location (and resolves immediately).
            var folder = Path.GetDirectoryName(selectedPath);
            if (string.IsNullOrWhiteSpace(folder)) folder = locationPath;
            if (!string.IsNullOrWhiteSpace(folder))
            {
                return new(ExplorerCaptureAction.Settle,
                    new ExplorerCaptureTarget(folder, selectedPath), 0);
            }
        }

        if (string.IsNullOrWhiteSpace(locationPath))
        {
            return new(ExplorerCaptureAction.Wait, null, 0);
        }

        // No selection yet. Filesystem folders get a short grace while the
        // selection lands; shell namespaces (This PC, Recycle Bin) have no
        // asynchronous selection to wait for.
        return new(ExplorerCaptureAction.Settle,
            new ExplorerCaptureTarget(locationPath, null),
            IsFileSystemLocation(locationPath) ? SelectionGraceMs : 0);
    }

    private static bool IsFileSystemLocation(string path)
    {
        return Path.IsPathRooted(path);
    }

    private static bool IsExplorerWindow(IntPtr hwnd)
    {
        // Top-level windows only; Explorer's children are DirectUIHWND etc.
        if (GetParent(hwnd) != IntPtr.Zero) return false;
        Span<char> buffer = stackalloc char[32];
        var len = GetClassName(hwnd, ref MemoryMarshal.GetReference(buffer), buffer.Length);
        return len > 0 && buffer[..len].Equals(ExplorerWindowClass, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Find the Explorer window matching this hwnd through Shell.Application
    /// and read its current location and single selection. LocationURL covers
    /// filesystem folders; Document.Folder.Self.Path covers virtual folders
    /// (This PC, libraries). The caller retries because the window may still
    /// be navigating.
    ///
    /// A reveal request ("在文件夹中显示") opens the containing folder and then
    /// selects the target; that selection is the only place the intended folder
    /// is named, so the decision layer gives it precedence.
    /// </summary>
    private static bool TryResolveOnce(
        object shellObject, int hwnd,
        out string? location, out string? selectedPath, out bool selectedIsFolder)
    {
        location = null;
        selectedPath = null;
        selectedIsFolder = false;

        dynamic shell = shellObject;
        dynamic windows = shell.Windows();
        int count = (int)windows.Count;
        for (int i = 0; i < count; i++)
        {
            dynamic? window = null;
            try { window = windows.Item(i); }
            catch (COMException) { continue; }
            if (window is null) continue;
            try
            {
                if ((int)window.HWND != hwnd) continue;

                var selection = TryReadSingleSelectedItem((object)window);
                selectedPath = selection.Path;
                selectedIsFolder = selection.IsFolder;
                var url = (string?)window.LocationURL;
                if (!string.IsNullOrEmpty(url))
                {
                    location = url.StartsWith("file://", StringComparison.OrdinalIgnoreCase)
                        ? new Uri(url).LocalPath
                        : url; // shell:: / ::{GUID} and friends.
                    return true;
                }

                // Virtual folders have an empty LocationURL; fall back to
                // the shell path exposed by the folder item (e.g. "::{20D04FE0-...}").
                // Late-bound property access can throw anything (the
                // RuntimeBinderException is the usual suspect), so catch broadly here.
                string? selfPath = null;
                try { selfPath = (string?)window.Document.Folder.Self.Path; }
                catch (Exception) { /* navigation still in flight */ }
                location = string.IsNullOrEmpty(selfPath) ? null : selfPath;
                return true;
            }
            finally
            {
                _ = Marshal.FinalReleaseComObject(window);
            }
        }
        return false;
    }

    /// <summary>
    /// Read the single selected item, file or folder. The old code dropped
    /// files here, which is exactly why a reveal request lost its target.
    /// Multi-selections are still ignored: opening the viewed folder is the
    /// only sensible tab for them.
    /// </summary>
    private static (string? Path, bool IsFolder) TryReadSingleSelectedItem(dynamic window)
    {
        try
        {
            dynamic selected = window.Document.SelectedItems();
            if (selected is null || (int)selected.Count != 1) return (null, false);
            dynamic item = selected.Item(0);
            if (item is null) return (null, false);
            try
            {
                var path = (string?)item.Path;
                if (string.IsNullOrEmpty(path)) return (null, false);
                return (path, (bool)item.IsFolder);
            }
            finally
            {
                _ = Marshal.FinalReleaseComObject(item);
            }
        }
        catch (Exception)
        {
            // Late-bound shell access can throw anything while navigating.
            return (null, false);
        }
    }

    [DllImport("user32.dll")]
    private static extern IntPtr SetWinEventHook(
        uint eventMin, uint eventMax, IntPtr hModWineventModifier,
        WinEventDelegate pfnwineventproc, uint idProcess, uint idThread, uint dwFlags);

    [DllImport("user32.dll")]
    private static extern bool UnhookWinEvent(IntPtr hook);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassName(IntPtr hwnd, ref char name, int maxCount);

    [DllImport("user32.dll")]
    private static extern bool ShowWindow(IntPtr hwnd, int nCmdShow);

    [DllImport("user32.dll")]
    private static extern IntPtr GetParent(IntPtr hwnd);

    [DllImport("user32.dll")]
    private static extern bool EnumWindows(EnumWindowsProc callback, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int vKey);

    [DllImport("user32.dll")]
    private static extern bool PostMessage(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint processId);

    [DllImport("user32.dll")]
    private static extern bool AttachThreadInput(uint idAttach, uint idAttachTo, bool fAttach);

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hwnd);

    [DllImport("user32.dll")]
    private static extern bool BringWindowToTop(IntPtr hwnd);

    [DllImport("kernel32.dll")]
    private static extern uint GetCurrentThreadId();

    private const int SW_HIDE = 0;
    private const int SW_SHOW = 5;
    private const int VK_CONTROL = 0x11;
    private const int VK_SHIFT = 0x10;

    private delegate void WinEventDelegate(
        IntPtr hook, uint evt, IntPtr hwnd, int idObject, int idChild,
        uint threadId, uint time);

    private delegate bool EnumWindowsProc(IntPtr hwnd, IntPtr lParam);

    public void Dispose() => Stop();
}
