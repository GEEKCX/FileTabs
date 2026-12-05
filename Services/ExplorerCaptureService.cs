using System.Collections.Concurrent;
using System.Runtime.InteropServices;

namespace FileTabs;

/// <summary>
/// Native Explorer takeover: watch for Explorer windows as they are shown and
/// divert them into FileTabs. Uses EVENT_OBJECT_SHOW rather than *_CREATE:
/// Windows does not raise a create event for the top-level CabinetWClass
/// window (only for its children), but it does raise a show event.
/// </summary>
public sealed class ExplorerCaptureService : IDisposable
{
    private const uint EVENT_OBJECT_SHOW = 0x8002;
    private const uint WINEVENT_OUTOFCONTEXT = 0x0000;
    private const uint WINEVENT_SKIPOWNPROCESS = 0x0002;
    private const int OBJID_WINDOW = 0;
    private const string ExplorerWindowClass = "CabinetWClass";

    private readonly object _gate = new();
    private readonly ConcurrentDictionary<int, long> _seenHwnds = new();
    // SetWinEventHook only stores the raw function pointer; without a strong
    // managed reference the delegate is collected and Windows calls freed
    // memory (failfast "callback on a garbage collected delegate").
    private readonly WinEventDelegate _winEventProcKeepAlive;
    private IntPtr _hook;
    private bool _capturing;

    public ExplorerCaptureService()
    {
        _winEventProcKeepAlive = WinEventProc;
    }

    /// <summary>
    /// Fired after a new Explorer window was hidden but before it is closed.
    /// The argument is a filesystem path or a shell parsing name.
    /// </summary>
    public event Action<int, string>? NewExplorerWindow;

    public bool IsCapturing => Volatile.Read(ref _capturing);

    public void Start()
    {
        lock (_gate)
        {
            if (_capturing) return;
            _capturing = true;
            MarkExistingWindowsAsSeen();
            _hook = SetWinEventHook(
                EVENT_OBJECT_SHOW, EVENT_OBJECT_SHOW,
                IntPtr.Zero,
                _winEventProcKeepAlive,
                idProcess: 0, idThread: 0,
                dwFlags: WINEVENT_OUTOFCONTEXT | WINEVENT_SKIPOWNPROCESS);
        }
        AppStorage.Log($"{nameof(ExplorerCaptureService)} started, hook={_hook}");
    }

    public void Stop()
    {
        lock (_gate)
        {
            if (_hook != IntPtr.Zero)
            {
                _ = UnhookWinEvent(_hook);
                _hook = IntPtr.Zero;
            }
            _capturing = false;
        }
        AppStorage.Log($"{nameof(ExplorerCaptureService)} stopped.");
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

    private void WinEventProc(
        IntPtr hook, uint evt, IntPtr hwnd, int idObject, int idChild,
        uint threadId, uint time)
    {
        // Top-level window only; child controls raise their own show events.
        if (idObject != OBJID_WINDOW || idChild != 0 || hwnd == IntPtr.Zero) return;
        if (!IsExplorerWindow(hwnd)) return;

        // First sighting wins; later show events (restore, spotlight) reuse it.
        var now = Environment.TickCount64;
        if (!_seenHwnds.TryAdd((int)hwnd, now)) return;
        if (_pruneCounter++ % 64 == 0) PruneSeenEntries(now);

        // Ctrl+Shift is the documented escape hatch: force a real window.
        if (IsKeyDown(VK_CONTROL) && IsKeyDown(VK_SHIFT)) return;

        // Hide immediately to avoid a visible flash while we resolve the path.
        _ = ShowWindow(hwnd, SW_HIDE);

        int captured = (int)hwnd;
        _ = Task.Run(() =>
        {
            string? path = null;
            try
            {
                path = ResolveExplorerPath(captured);
            }
            catch (Exception ex)
            {
                AppStorage.Log($"Capture resolve failed for {captured}: {ex}");
            }
            if (string.IsNullOrEmpty(path))
            {
                // Never leave a window hidden: hand it back on any failure.
                AppStorage.Log($"Capture gave back hwnd={captured} (no path).");
                _ = ShowWindow(new IntPtr(captured), SW_SHOW);
                _seenHwnds.TryRemove(captured, out _);
                return;
            }

            // Control Panel pages (Power Options and every other CPL) share
            // CabinetWClass with Explorer but are not folder views: the tab
            // built from their composite path shows a raw GUID instead of the
            // page, so from the user's side the settings window "never
            // opens". Give the window back instead of tabbing it. The seen
            // entry stays on purpose: SW_SHOW below raises another SHOW
            // event, and the entry is what stops that event from
            // re-capturing the window in a hide/show loop.
            if (IsControlPanelPath(path))
            {
                AppStorage.Log($"Capture gave back hwnd={captured} (control panel).");
                _ = ShowWindow(new IntPtr(captured), SW_SHOW);
                return;
            }

            AppStorage.Log($"Captured hwnd={captured} path='{path}'.");
            NewExplorerWindow?.Invoke(captured, path);
        });
    }

    private long _pruneCounter;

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
    /// and read its current location. LocationURL covers filesystem folders;
    /// Document.Folder.Self.Path covers virtual folders (This PC, libraries).
    /// Retries briefly because the window may still be navigating.
    ///
    /// A reveal request ("在文件夹中显示") opens the containing folder and then
    /// selects the target; that selection is the only place the intended folder
    /// is named, so it wins over the viewed location when present.
    /// </summary>
    private static string? ResolveExplorerPath(int hwnd, int attempts = 12)
    {
        var shellType = Type.GetTypeFromProgID("Shell.Application");
        if (shellType is null) return null;
        // One shell instance per capture: creating it is the expensive part of
        // a retry, and shell.Windows() already returns a fresh live collection.
        object shell = Activator.CreateInstance(shellType)!;
        try
        {
            string? location = null;
            long locationSeenAt = 0;
            for (int i = 0; i < attempts; i++)
            {
                var (current, selectedFolder) = TryResolveOnce(shell, hwnd);
                if (!string.IsNullOrEmpty(selectedFolder)) return selectedFolder;
                if (!string.IsNullOrEmpty(current))
                {
                    if (location is null)
                    {
                        location = current;
                        locationSeenAt = Environment.TickCount64;
                    }
                    // The selection lands just after the window is shown. Give
                    // it this long to appear before settling for the folder.
                    if (Environment.TickCount64 - locationSeenAt >= SelectionGraceMs)
                    {
                        return location;
                    }
                }
                if (i + 1 < attempts) Thread.Sleep(80);
            }
            return location;
        }
        finally
        {
            _ = Marshal.FinalReleaseComObject(shell);
        }
    }

    /// <summary>How long a reveal request's selection gets to show up before
    /// the viewed folder is used. Keeps ordinary windows from waiting long.</summary>
    private const int SelectionGraceMs = 240;

    private static (string? Location, string? SelectedFolder) TryResolveOnce(
        object shellObject, int hwnd)
    {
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

                var selectedFolder = TryReadSingleSelectedFolder(window);
                var url = (string?)window.LocationURL;
                if (!string.IsNullOrEmpty(url))
                {
                    if (url.StartsWith("file://", StringComparison.OrdinalIgnoreCase))
                    {
                        return (new Uri(url).LocalPath, selectedFolder);
                    }
                    return (url, selectedFolder); // shell:: / ::{GUID} and friends.
                }

                // Virtual folders have an empty LocationURL; fall back to
                // the shell path exposed by the folder item (e.g. "::{20D04FE0-...}").
                // Late-bound property access can throw anything (the
                // RuntimeBinderException is the usual suspect), so catch broadly here.
                string? selfPath = null;
                try { selfPath = (string?)window.Document.Folder.Self.Path; }
                catch (Exception) { /* navigation still in flight */ }
                return (string.IsNullOrEmpty(selfPath) ? null : selfPath, selectedFolder);
            }
            finally
            {
                _ = Marshal.FinalReleaseComObject(window);
            }
        }
        return (null, null);
    }

    /// <summary>
    /// Read the single selected folder, if any. Files and multi-selections are
    /// left alone: the caller then opens the viewed folder, which is what a
    /// reveal of a file should do.
    /// </summary>
    private static string? TryReadSingleSelectedFolder(dynamic window)
    {
        try
        {
            dynamic selected = window.Document.SelectedItems();
            if (selected is null || (int)selected.Count != 1) return null;
            dynamic item = selected.Item(0);
            if (item is null) return null;
            try
            {
                if (!(bool)item.IsFolder) return null;
                var path = (string?)item.Path;
                return string.IsNullOrEmpty(path) ? null : path;
            }
            finally
            {
                _ = Marshal.FinalReleaseComObject(item);
            }
        }
        catch (Exception)
        {
            // Late-bound shell access can throw anything while navigating.
            return null;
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
