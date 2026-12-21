using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Threading;

namespace FileTabs;

/// <summary>Folder (and optional selected item) a cold-started app should open.</summary>
internal readonly record struct ShellOpenTarget(string FolderPath, string? SelectedItemPath);

/// <summary>
/// Result of handling one --shell-open invocation. When <see cref="StartApplication"/>
/// is true, Program starts WPF and App.OnStartup opens <see cref="Target"/>;
/// otherwise this process has already handed the request to the running
/// instance (or dropped it) and should exit with 0.
/// </summary>
internal readonly record struct ShellOpenOutcome(bool StartApplication, ShellOpenTarget Target)
{
    internal static ShellOpenOutcome Exit { get; } = new(false, default);

    internal static ShellOpenOutcome Start(string folderPath, string? selectedItemPath)
        => new(true, new ShellOpenTarget(folderPath, selectedItemPath));
}

/// <summary>
/// Handles the redirected Directory/Drive open verbs ("--shell-open &lt;path&gt;").
///
/// Desktop double-click reaches us through HKCU\Software\Classes\Directory\shell
/// (default = "open") -> open\command -> FileTabs.exe --shell-open "%1".
/// Nothing native is launched, so there is no window to flash. External apps'
/// "show in folder" (SHOpenFolderAndSelectItems) also resolves through that
/// verb and then expects the launched process to register a transient
/// IShellWindows browser and receive IShellView::SelectItem with the item to
/// reveal. We register exactly such a browser for ~45ms, then either hand the
/// selected item to the running instance or start WPF with the target.
///
/// Runs before any WPF object exists (Program.Main), so COM + a plain Win32
/// message pump are safe on the [STAThread] entry thread.
/// </summary>
internal static class ShellOpenBroker
{
    internal const string ShellOpenArgument = "--shell-open";

    /// <summary>How long a normal open waits for SHOpenFolderAndSelectItems to
    /// deliver a selection before opening the folder immediately.</summary>
    internal const int PhaseOneWaitMs = 45;

    /// <summary>Extra wait on a cold start before launching WPF, to catch a
    /// reveal callback that lands just after the fast window.</summary>
    internal const int ColdStartExtraWaitMs = 150;

    /// <summary>Hot-start fallback window: the tab is already open, but keep
    /// the IShellWindows registration alive briefly in case a late SelectItem
    /// arrives for the same folder.</summary>
    internal const int PhaseTwoWaitMs = 1200;

    /// <summary>
    /// Normalize a path received from the command line. Registry verbs use the
    /// "exe" "%1" shape; for a drive root ("C:\") CommandLineToArgvW treats the
    /// closing \" as an escaped quote and yields C:" (the backslash is
    /// consumed). Restore the trailing backslash so Directory.Exists accepts it.
    /// </summary>
    internal static string NormalizeShellPath(string raw)
    {
        var path = raw.Trim();
        if (path.Length >= 2 && path[^1] == '"')
        {
            path = path[..^1] + '\\';
        }
        return path;
    }

    /// <summary>Recognizes the --shell-open &lt;path&gt; command line.</summary>
    internal static bool TryGetShellOpenPath(IReadOnlyList<string> args, out string path)
    {
        path = string.Empty;
        if (args.Count < 2) return false;
        if (!string.Equals(args[0], ShellOpenArgument, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }
        var candidate = NormalizeShellPath(args[1]);
        if (candidate.Length == 0) return false;
        path = candidate;
        return true;
    }

    /// <summary>
    /// Full handling of one redirected open. Returns either Exit (already
    /// delivered / nothing to do) or Start (cold-start WPF with Target).
    /// </summary>
    internal static ShellOpenOutcome Handle(string rawPath)
    {
        var path = NormalizeShellPath(rawPath);
        if (path.Length == 0) return ShellOpenOutcome.Exit;

        bool running = IsMainInstanceRunning();

        // The Explorer view hosted inside FileTabs activates a folder through
        // the shell, which lands here with FileTabs.exe as our parent. The user
        // is browsing inside a tab, so navigate in place without any handshake.
        if (running && IsLaunchedByOwnShellView())
        {
            NotifyRunningInstance(InstanceMessage.ForInPlaceNavigation(path));
            return ShellOpenOutcome.Exit;
        }

        if (!TryParseFolderPidl(path, out var folderPidl))
        {
            if (!Directory.Exists(path)) return ShellOpenOutcome.Exit;
            return Dispatch(path, null, running);
        }

        try
        {
            string? selectedItemPath;
            bool selectedInPhaseOne;
            using (var handshake = ShellOpenHandshake.TryCreate(folderPidl))
            {
                if (handshake is null)
                {
                    // COM registration failed; still open the folder normally.
                    return Dispatch(path, null, running);
                }

                // Phase 1: wait briefly for SHOpenFolderAndSelectItems to call
                // SelectItem. Ordinary desktop double-clicks have no selection
                // and hit this timeout; 45ms is imperceptible.
                handshake.Pump(PhaseOneWaitMs);
                selectedItemPath = handshake.SelectedItemPath;
                selectedInPhaseOne = selectedItemPath is not null;

                if (!selectedInPhaseOne)
                {
                    if (running)
                    {
                        // Hot start: open the tab immediately. Keep the
                        // IShellWindows registration alive briefly so a late
                        // reveal callback still reaches the already-open tab.
                        NotifyRunningInstance(InstanceMessage.ForNewTab(path));
                        handshake.Pump(PhaseTwoWaitMs);
                        selectedItemPath = handshake.SelectedItemPath;
                    }
                    else
                    {
                        // Cold start: give a reveal callback a little longer,
                        // then hand the folder (and optional item) to WPF.
                        handshake.Pump(ColdStartExtraWaitMs);
                        selectedItemPath = handshake.SelectedItemPath;
                    }
                }
            }
            // Dispose already revoked the IShellWindows registration and
            // destroyed the hidden window before any follow-up delivery.

            if (selectedInPhaseOne)
            {
                return Dispatch(path, selectedItemPath, running);
            }
            if (running)
            {
                if (selectedItemPath is not null)
                {
                    _ = SendPipeMessage(
                        InstanceMessage.ForSelect(path, selectedItemPath));
                }
                return ShellOpenOutcome.Exit;
            }
            return ShellOpenOutcome.Start(path, selectedItemPath);
        }
        finally
        {
            ShellOpenNative.CoTaskMemFree(folderPidl);
        }
    }

    private static ShellOpenOutcome Dispatch(string path, string? selectedItemPath, bool running)
    {
        if (!running) return ShellOpenOutcome.Start(path, selectedItemPath);
        NotifyRunningInstance(selectedItemPath is null
            ? InstanceMessage.ForNewTab(path)
            : InstanceMessage.ForSelect(path, selectedItemPath));
        return ShellOpenOutcome.Exit;
    }

    private static bool TryParseFolderPidl(string path, out IntPtr folderPidl)
    {
        folderPidl = IntPtr.Zero;
        try
        {
            int hr = ShellOpenNative.SHParseDisplayName(
                path, IntPtr.Zero, out folderPidl, 0, out _);
            if (hr >= 0 && folderPidl != IntPtr.Zero) return true;
            if (folderPidl != IntPtr.Zero)
            {
                ShellOpenNative.CoTaskMemFree(folderPidl);
                folderPidl = IntPtr.Zero;
            }
            return false;
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
            return false;
        }
    }

    /// <summary>
    /// True when another process currently holds the single-instance mutex.
    /// A mutex object can linger unowned for a moment after the owner exits,
    /// so actually try to acquire it once; acquiring means nobody is running.
    /// </summary>
    internal static bool IsMainInstanceRunning()
    {
        try
        {
            using var mutex = Mutex.OpenExisting(InstanceMessage.SingleInstanceMutexName);
            bool acquired;
            try
            {
                acquired = mutex.WaitOne(0);
            }
            catch (AbandonedMutexException)
            {
                // Previous owner died without releasing; nobody is running.
                acquired = true;
            }
            if (acquired)
            {
                try { mutex.ReleaseMutex(); }
                catch (ApplicationException) { }
                return false;
            }
            return true;
        }
        catch (WaitHandleCannotBeOpenedException)
        {
            return false;
        }
        catch (UnauthorizedAccessException)
        {
            // The object exists but its ACL denies us (owner is exiting or
            // sandboxed); treating it as running avoids spawning a duplicate.
            return true;
        }
    }

    /// <summary>
    /// Ask the running instance to come to the front, signal its restore
    /// event and send one pipe message.
    /// </summary>
    internal static void NotifyRunningInstance(string message)
    {
        // This process was launched by the foreground app (explorer or an
        // external tool), so Windows allows handing foreground rights to the
        // running instance; without it SetForegroundWindow can be refused.
        ForegroundActivation.AllowRunningInstanceToTakeForeground();
        SignalRestoreEvent();
        _ = SendPipeMessage(message);
    }

    internal static void SignalRestoreEvent()
    {
        try
        {
            using var restore = EventWaitHandle.OpenExisting(InstanceMessage.RestoreEventName);
            restore.Set();
        }
        catch (Exception ex)
            when (ex is WaitHandleCannotBeOpenedException
                or UnauthorizedAccessException
                or ObjectDisposedException)
        {
            // The running instance may be closing; the pipe attempt still runs.
        }
    }

    internal static bool SendPipeMessage(string message)
    {
        try
        {
            using var client = new NamedPipeClientStream(
                ".", InstanceMessage.PipeName, PipeDirection.Out);
            client.Connect(timeout: 1500);
            using var writer = new StreamWriter(client) { AutoFlush = true };
            writer.WriteLine(message);
            return true;
        }
        catch (Exception ex)
            when (ex is TimeoutException
                or IOException
                or UnauthorizedAccessException
                or ObjectDisposedException
                or InvalidOperationException)
        {
            // Best-effort: if the pipe is not up, is closing, or access is
            // denied, exiting quietly is correct for a short-lived helper.
            return false;
        }
    }

    /// <summary>
    /// The Explorer view hosted inside FileTabs activates a folder through the
    /// shell, and the registry redirect turns that into a new FileTabs process.
    /// When that happens the parent process is FileTabs itself: the user is
    /// browsing inside a tab, not asking for another one, so the request must
    /// navigate in place.
    /// </summary>
    internal static bool IsLaunchedByOwnShellView()
    {
        int parentId = GetParentProcessId();
        if (parentId <= 0) return false;
        try
        {
            using var parent = Process.GetProcessById(parentId);
            using var self = Process.GetCurrentProcess();
            return string.Equals(
                parent.ProcessName, self.ProcessName, StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex)
            when (ex is ArgumentException or InvalidOperationException
                or System.ComponentModel.Win32Exception)
        {
            return false;
        }
    }

    private static int GetParentProcessId()
    {
        using var self = Process.GetCurrentProcess();
        var info = new ProcessBasicInformation();
        int status = NtQueryInformationProcess(
            self.Handle, 0, ref info, Marshal.SizeOf<ProcessBasicInformation>(), out _);
        return status == 0 ? (int)info.InheritedFromUniqueProcessId : 0;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ProcessBasicInformation
    {
        public IntPtr Reserved1;
        public IntPtr PebBaseAddress;
        public IntPtr Reserved2A;
        public IntPtr Reserved2B;
        public IntPtr UniqueProcessId;
        public IntPtr InheritedFromUniqueProcessId;
    }

    [DllImport("ntdll.dll")]
    private static extern int NtQueryInformationProcess(
        IntPtr processHandle,
        int processInformationClass,
        ref ProcessBasicInformation processInformation,
        int processInformationLength,
        out int returnLength);
}

/// <summary>
/// Transient IShellWindows browser registered for one --shell-open call.
/// Lives only as long as the hidden message-only window it exposes via
/// IWebBrowserApp::get_HWND. SHOpenFolderAndSelectItems finds it through
/// IShellWindows, QIs IServiceProvider / IShellBrowser / IShellView and calls
/// SelectItem with the item to reveal.
/// </summary>
internal sealed class ShellOpenHandshake : IDisposable
{
    private const int VariantSize = 32;

    private IntPtr _hwnd;
    private IShellWindows? _shellWindows;
    private IntPtr _dispatch;
    private IntPtr _pidlVariant;
    private IntPtr _emptyVariant;
    private int _pendingCookie;
    private int _windowCookie;
    private bool _pendingRegistered;
    private bool _registered;
    private bool _shouldCoUninitialize;
    private bool _disposed;

    internal ShellOpenStub Stub { get; }

    internal string? SelectedItemPath => Stub.SelectedItemPath;

    private ShellOpenHandshake(ShellOpenStub stub)
    {
        Stub = stub;
    }

    /// <summary>
    /// Creates the hidden window, registers a transient browser for
    /// <paramref name="folderPidl"/> with IShellWindows and calls OnNavigate.
    /// Returns null when COM or the shell registration is unavailable; the
    /// caller then falls back to a plain folder open.
    /// </summary>
    internal static ShellOpenHandshake? TryCreate(IntPtr folderPidl)
    {
        if (folderPidl == IntPtr.Zero) return null;

        int coHr = ShellOpenNative.CoInitializeEx(
            IntPtr.Zero, ShellOpenNative.COINIT_APARTMENTTHREADED);
        if (coHr == ShellOpenNative.RPC_E_CHANGED_MODE)
        {
            // Already on an MTA thread; the shell handshake needs an STA.
            return null;
        }
        bool shouldCoUninitialize = coHr >= 0;

        IntPtr hwnd = IntPtr.Zero;
        ShellOpenHandshake? handshake = null;
        try
        {
            hwnd = ShellOpenNative.CreateWindowExW(
                ShellOpenNative.WS_EX_TOOLWINDOW | ShellOpenNative.WS_EX_NOACTIVATE,
                "STATIC",
                null,
                ShellOpenNative.WS_POPUP,
                0, 0, 0, 0,
                IntPtr.Zero,
                IntPtr.Zero,
                ShellOpenNative.GetModuleHandleW(null),
                IntPtr.Zero);
            if (hwnd == IntPtr.Zero)
            {
                if (shouldCoUninitialize) ShellOpenNative.CoUninitialize();
                return null;
            }

            var stub = new ShellOpenStub
            {
                WindowHandle = hwnd,
                FolderPidl = folderPidl,
            };
            handshake = new ShellOpenHandshake(stub)
            {
                _hwnd = hwnd,
                _shouldCoUninitialize = shouldCoUninitialize,
            };
            if (!handshake.Register())
            {
                handshake.Dispose();
                return null;
            }
            return handshake;
        }
        catch (Exception ex)
        {
            if (handshake is not null)
            {
                handshake.Dispose();
            }
            else
            {
                if (hwnd != IntPtr.Zero) _ = ShellOpenNative.DestroyWindow(hwnd);
                if (shouldCoUninitialize) ShellOpenNative.CoUninitialize();
            }
            AppStorage.Log(
                $"ShellOpenHandshake create failed: {ex.GetType().Name}: {ex.Message}");
            return null;
        }
    }

    private bool Register()
    {
        try
        {
            var shellWindowsType = Type.GetTypeFromCLSID(ShellOpenNative.ShellWindowsClsid);
            if (shellWindowsType is null) return false;
            _shellWindows = Activator.CreateInstance(shellWindowsType) as IShellWindows;
            if (_shellWindows is null) return false;

            _pidlVariant = AllocZeroedVariant();
            _emptyVariant = AllocZeroedVariant();
            int pidlSize = ShellOpenNative.ILGetSize(Stub.FolderPidl);
            if (pidlSize <= 0) return false;
            int hr = ShellOpenNative.InitVariantFromBuffer(
                Stub.FolderPidl, (uint)pidlSize, _pidlVariant);
            if (hr < 0) return false;

            hr = _shellWindows.RegisterPending(
                (int)ShellOpenNative.GetCurrentThreadId(),
                _pidlVariant, _emptyVariant,
                ShellOpenNative.SWC_BROWSER,
                out _pendingCookie);
            _pendingRegistered = hr >= 0;

            _dispatch = Marshal.GetComInterfaceForObject(Stub, typeof(IWebBrowserApp));
            if (_dispatch == IntPtr.Zero) return false;
            hr = _shellWindows.Register(
                _dispatch, unchecked((int)_hwnd.ToInt64()), ShellOpenNative.SWC_BROWSER, out _windowCookie);
            _registered = hr >= 0;
            if (!_registered) return false;

            // OnNavigate tells the shell the browser's current location. A
            // failure here only weakens lookup for selection callbacks; the
            // hot/cold folder open still proceeds.
            hr = _shellWindows.OnNavigate(_windowCookie, _pidlVariant);
            if (hr < 0)
            {
                AppStorage.Log($"ShellOpenHandshake OnNavigate failed: 0x{hr:X8}");
            }
            return true;
        }
        catch (Exception ex)
        {
            AppStorage.Log(
                $"ShellOpenHandshake register failed: {ex.GetType().Name}: {ex.Message}");
            return false;
        }
    }

    private static IntPtr AllocZeroedVariant()
    {
        IntPtr ptr = Marshal.AllocHGlobal(VariantSize);
        for (int i = 0; i < VariantSize; i++)
        {
            Marshal.WriteByte(ptr, i, 0);
        }
        return ptr;
    }

    /// <summary>
    /// Pump Win32 messages until SelectItem reports the revealed item or the
    /// timeout elapses. SelectItem posts WM_CLOSE to the hidden window, which
    /// DefWindowProc turns into DestroyWindow, so a late callback wakes the
    /// pump immediately rather than waiting out the full timeout.
    /// </summary>
    internal void Pump(int timeoutMs)
    {
        long deadline = Environment.TickCount64 + timeoutMs;
        while (Stub.SelectedItemPath is null)
        {
            while (ShellOpenNative.PeekMessage(
                       out var msg, IntPtr.Zero, 0, 0, ShellOpenNative.PM_REMOVE))
            {
                if (msg.message == ShellOpenNative.WM_QUIT) return;
                _ = ShellOpenNative.TranslateMessage(ref msg);
                _ = ShellOpenNative.DispatchMessage(ref msg);
            }
            int remaining = (int)(deadline - Environment.TickCount64);
            if (remaining <= 0) break;
            _ = ShellOpenNative.MsgWaitForMultipleObjectsEx(
                0, null, (uint)Math.Min(remaining, 50),
                ShellOpenNative.QS_ALLINPUT, ShellOpenNative.MWMO_INPUTAVAILABLE);
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        try
        {
            if (_shellWindows is not null)
            {
                if (_registered) _ = _shellWindows.Revoke(_windowCookie);
                if (_pendingRegistered && _pendingCookie != _windowCookie)
                {
                    _ = _shellWindows.Revoke(_pendingCookie);
                }
            }
        }
        catch (Exception ex) when (ex is COMException or InvalidComObjectException)
        {
            // ShellWindows is out-of-proc and may vanish during shell restart.
        }
        _registered = false;
        _pendingRegistered = false;

        if (_dispatch != IntPtr.Zero)
        {
            _ = Marshal.Release(_dispatch);
            _dispatch = IntPtr.Zero;
        }
        if (_pidlVariant != IntPtr.Zero)
        {
            _ = ShellOpenNative.VariantClear(_pidlVariant);
            Marshal.FreeHGlobal(_pidlVariant);
            _pidlVariant = IntPtr.Zero;
        }
        if (_emptyVariant != IntPtr.Zero)
        {
            _ = ShellOpenNative.VariantClear(_emptyVariant);
            Marshal.FreeHGlobal(_emptyVariant);
            _emptyVariant = IntPtr.Zero;
        }
        if (_shellWindows is not null)
        {
            try
            {
                // ReleaseComObject (not FinalRelease): the shell singleton's
                // RCW may be shared with another reference in this process.
                _ = Marshal.ReleaseComObject(_shellWindows);
            }
            catch (Exception)
            {
                // Already released during COM shutdown.
            }
            _shellWindows = null;
        }
        if (_hwnd != IntPtr.Zero)
        {
            _ = ShellOpenNative.DestroyWindow(_hwnd);
            _hwnd = IntPtr.Zero;
        }
        if (_shouldCoUninitialize)
        {
            _shouldCoUninitialize = false;
            ShellOpenNative.CoUninitialize();
        }
    }
}

/// <summary>
/// COM object handed to IShellWindows. It implements the shell browser
/// interfaces SHOpenFolderAndSelectItems QIs during the reveal handshake:
/// IWebBrowserApp (flat dual vtable, 45 methods, matching exdisp.h exactly),
/// IServiceProvider, IShellBrowser, IShellView and IOleWindow.
///
/// The flat IWebBrowserApp declaration is intentional: .NET's CCW inserts
/// IDispatch slots 3-6 automatically for InterfaceIsDual, so the managed
/// methods start at slot 7. exdisp.h's IWebBrowser has 25 methods and
/// IWebBrowserApp adds 20 (not 18+22); the slot positions verified against
/// the Windows SDK are get_TopLevelContainer=19, get_HWND=37, get_Visible=40.
/// Getting any signature or order wrong shifts the vtable and crashes the
/// shell caller, so keep this list in sync with ExDisp.h.
/// </summary>
[ComVisible(true)]
[ClassInterface(ClassInterfaceType.None)]
public sealed class ShellOpenStub :
    IWebBrowserApp, IWebBrowser, IServiceProvider, IShellView, IShellBrowser, IOleWindow
{
    private static readonly Guid IID_IShellItem = new("43826D1E-E718-42EE-BC55-A1E261C37BFE");
    private static readonly Guid IID_IShellView = new("000214E3-0000-0000-C000-000000000046");
    private static readonly Guid IID_IShellBrowser = new("000214E2-0000-0000-C000-000000000046");
    private static readonly Guid IID_IOleWindow = new("00000114-0000-0000-C000-000000000046");
    private static readonly Guid IID_IServiceProvider = new("6D5140C1-7436-11CE-8034-00AA006009FA");
    private static readonly Guid IID_IWebBrowserApp = new("0002DF05-0000-0000-C000-000000000046");
    private static readonly Guid IID_IWebBrowser = new("EAB22AC1-30C1-11CF-A7EB-0000C05BAE0B");
    private static readonly Guid IID_IDispatch = new("00020400-0000-0000-C000-000000000046");
    private static readonly Guid IID_IUnknown = new("00000000-0000-0000-C000-000000000046");

    private const int S_OK = 0;
    private const int E_NOTIMPL = unchecked((int)0x80004001);
    private const int E_NOINTERFACE = unchecked((int)0x80004002);
    private const int E_UNEXPECTED = unchecked((int)0x8000FFFF);
    private const int E_OUTOFMEMORY = unchecked((int)0x8007000E);
    private const uint SVSI_SELECT = 0x00000001;
    // SVSI_EDIT is 0x3 (SELECT | 0x2) in ShObjIdl_core.h, not a single bit.
    private const uint SVSI_EDIT = 0x00000003;
    private const uint SIGDN_DESKTOPABSOLUTEPARSING = 0x80028000;

    public IntPtr WindowHandle { get; set; }
    public IntPtr FolderPidl { get; set; }
    public string? SelectedItemPath { get; private set; }

    private IntPtr SelfInterface(Guid riid)
    {
        Type? type = null;
        if (riid == IID_IWebBrowserApp) type = typeof(IWebBrowserApp);
        else if (riid == IID_IWebBrowser) type = typeof(IWebBrowser);
        else if (riid == IID_IShellView) type = typeof(IShellView);
        else if (riid == IID_IShellBrowser) type = typeof(IShellBrowser);
        else if (riid == IID_IOleWindow) type = typeof(IOleWindow);
        else if (riid == IID_IServiceProvider) type = typeof(IServiceProvider);
        else if (riid == IID_IDispatch || riid == IID_IUnknown) type = typeof(IWebBrowserApp);
        if (type is null) return IntPtr.Zero;

        IntPtr ptr = Marshal.GetComInterfaceForObject(this, type);
        if (riid == IID_IDispatch || riid == IID_IUnknown)
        {
            var qiid = riid;
            int hr = Marshal.QueryInterface(ptr, in qiid, out var result);
            _ = Marshal.Release(ptr);
            return hr >= 0 ? result : IntPtr.Zero;
        }
        return ptr;
    }

    public int QueryService(ref Guid guidService, ref Guid riid, out IntPtr ppvObject)
    {
        _ = guidService; // SID_STopLevelBrowser / SID_SShellBrowser both map to our interfaces
        ppvObject = SelfInterface(riid);
        return ppvObject != IntPtr.Zero ? S_OK : E_NOINTERFACE;
    }

    // IOleWindow (also inherited by IShellView and IShellBrowser)
    public int GetWindow(out IntPtr phwnd)
    {
        phwnd = WindowHandle;
        return S_OK;
    }

    public int ContextSensitiveHelp(int fEnterMode) => E_NOTIMPL;

    // IShellView
    public int TranslateAccelerator(IntPtr pmsg) => E_NOTIMPL;
    public int EnableModeless(int fEnable) => S_OK;
    public int UIActivate(uint uState) => S_OK;
    public int Refresh() => S_OK;
    int IShellView.Refresh() => S_OK;
    public int CreateViewWindow(
        IntPtr psvPrevious, IntPtr pfs, IntPtr psb, IntPtr prcView, out IntPtr phWnd)
    {
        phWnd = IntPtr.Zero;
        return E_NOTIMPL;
    }
    public int DestroyViewWindow() => S_OK;
    public int GetCurrentInfo(IntPtr pfs) => S_OK;
    public int AddPropertySheetPages(uint dwReserved, IntPtr pfn, IntPtr lparam) => E_NOTIMPL;
    public int SaveViewState() => S_OK;

    public int SelectItem(IntPtr pidlItem, uint uFlags)
    {
        if (pidlItem == IntPtr.Zero) return S_OK;
        if ((uFlags & SVSI_SELECT) == 0) return S_OK;
        // SVSI_EDIT is SELECT|0x2; real SHOpenFolderAndSelectItems passes
        // 0x1D (SELECT|DESELECTOTHERS|ENSUREVISIBLE|FOCUSED), so test the
        // full mask rather than requiring the edit bit to be absent.
        if ((uFlags & SVSI_EDIT) == SVSI_EDIT) return S_OK;
        if (FolderPidl == IntPtr.Zero) return E_UNEXPECTED;

        IntPtr combined = ShellOpenNative.ILCombine(FolderPidl, pidlItem);
        if (combined == IntPtr.Zero) return E_OUTOFMEMORY;
        try
        {
            var iid = IID_IShellItem;
            int hr = ShellOpenNative.SHCreateItemFromIDList(combined, ref iid, out var item);
            if (hr < 0 || item is null) return S_OK;
            try
            {
                hr = item.GetDisplayName(SIGDN_DESKTOPABSOLUTEPARSING, out var namePtr);
                if (hr >= 0 && namePtr != IntPtr.Zero)
                {
                    try
                    {
                        SelectedItemPath = Marshal.PtrToStringUni(namePtr);
                        if (WindowHandle != IntPtr.Zero)
                        {
                            _ = ShellOpenNative.PostMessage(
                                WindowHandle, ShellOpenNative.WM_CLOSE,
                                IntPtr.Zero, IntPtr.Zero);
                        }
                    }
                    finally
                    {
                        ShellOpenNative.CoTaskMemFree(namePtr);
                    }
                }
            }
            finally
            {
                _ = Marshal.ReleaseComObject(item);
            }
        }
        finally
        {
            ShellOpenNative.CoTaskMemFree(combined);
        }
        return S_OK;
    }

    public int GetItemObject(uint uItem, ref Guid riid, out IntPtr ppv)
    {
        ppv = IntPtr.Zero;
        return E_NOINTERFACE;
    }

    // IShellBrowser
    public int InsertMenusSB(IntPtr hmenuShared, IntPtr lpMenuWidths) => E_NOTIMPL;
    public int SetMenuSB(IntPtr hmenuShared, IntPtr holemenuRes, IntPtr hwndActiveObject) => E_NOTIMPL;
    public int RemoveMenusSB(IntPtr hmenuShared) => E_NOTIMPL;
    public int SetStatusTextSB(IntPtr pszStatusText) => S_OK;
    public int EnableModelessSB(int fEnable) => S_OK;
    public int TranslateAcceleratorSB(IntPtr pmsg, ushort wID) => E_NOTIMPL;
    public int BrowseObject(IntPtr pidl, uint wFlags) => E_NOTIMPL;
    public int GetViewStateStream(uint grfMode, out IntPtr ppStrm)
    {
        ppStrm = IntPtr.Zero;
        return E_NOTIMPL;
    }
    public int GetControlWindow(uint id, out IntPtr phwnd)
    {
        phwnd = IntPtr.Zero;
        return E_NOTIMPL;
    }
    public int SendControlMsg(
        uint id, uint uMsg, IntPtr wParam, IntPtr lParam, out IntPtr pret)
    {
        pret = IntPtr.Zero;
        return E_NOTIMPL;
    }
    public int QueryActiveShellView(out IntPtr ppshv)
    {
        ppshv = Marshal.GetComInterfaceForObject(this, typeof(IShellView));
        return S_OK;
    }
    public int OnViewWindowActive(IntPtr pshv) => S_OK;
    public int SetToolbarItems(IntPtr lpButtons, uint nButtons, uint uFlags) => E_NOTIMPL;

    // IWebBrowser / IWebBrowserApp (flat dual vtable: 25 + 20 methods)
    public int GoBack() => E_NOTIMPL;
    public int GoForward() => E_NOTIMPL;
    public int GoHome() => E_NOTIMPL;
    public int GoSearch() => E_NOTIMPL;
    public int Navigate(
        [MarshalAs(UnmanagedType.BStr)] string url,
        IntPtr flags, IntPtr target, IntPtr post, IntPtr headers) => E_NOTIMPL;
    public int Refresh2(IntPtr level) => S_OK;
    public int Stop() => S_OK;
    public int get_Application(out IntPtr ppDisp)
    {
        ppDisp = SelfInterface(IID_IWebBrowserApp);
        return S_OK;
    }
    public int get_Parent(out IntPtr ppDisp) => get_Application(out ppDisp);
    public int get_Container(out IntPtr ppDisp) => get_Application(out ppDisp);
    public int get_Document(out IntPtr ppDisp) => get_Application(out ppDisp);
    public int get_TopLevelContainer(out short pBool)
    {
        pBool = -1; // VARIANT_TRUE
        return S_OK;
    }
    public int get_Type(out IntPtr bstr)
    {
        bstr = Marshal.StringToBSTR("FileTabs");
        return S_OK;
    }
    public int get_Left(out int pl) { pl = 0; return S_OK; }
    public int put_Left(int v) => S_OK;
    public int get_Top(out int pl) { pl = 0; return S_OK; }
    public int put_Top(int v) => S_OK;
    public int get_Width(out int pl) { pl = 0; return S_OK; }
    public int put_Width(int v) => S_OK;
    public int get_Height(out int pl) { pl = 0; return S_OK; }
    public int put_Height(int v) => S_OK;
    public int get_LocationName(out IntPtr bstr)
    {
        bstr = Marshal.StringToBSTR(string.Empty);
        return S_OK;
    }
    public int get_LocationURL(out IntPtr bstr) => get_LocationName(out bstr);
    public int get_Busy(out short pBool) { pBool = 0; return S_OK; }
    public int Quit()
    {
        if (WindowHandle != IntPtr.Zero)
        {
            _ = ShellOpenNative.PostMessage(
                WindowHandle, ShellOpenNative.WM_CLOSE, IntPtr.Zero, IntPtr.Zero);
        }
        return S_OK;
    }
    public int ClientToWindow(ref int width, ref int height) => S_OK;
    public int PutProperty([MarshalAs(UnmanagedType.BStr)] string property, IntPtr vtValue) => E_NOTIMPL;
    public int GetProperty([MarshalAs(UnmanagedType.BStr)] string property, IntPtr pvtValue) => E_NOTIMPL;
    public int get_Name(out IntPtr bstr) => get_Type(out bstr);
    public int get_HWND(out IntPtr hwnd)
    {
        hwnd = WindowHandle;
        return S_OK;
    }
    public int get_FullName(out IntPtr bstr)
    {
        bstr = Marshal.StringToBSTR(Environment.ProcessPath ?? string.Empty);
        return S_OK;
    }
    public int get_Path(out IntPtr bstr) => get_FullName(out bstr);
    public int get_Visible(out short pBool)
    {
        pBool = 0; // VARIANT_FALSE
        return S_OK;
    }
    public int put_Visible(short v) => S_OK;
    public int get_StatusBar(out short pBool) { pBool = 0; return S_OK; }
    public int put_StatusBar(short v) => S_OK;
    public int get_StatusText(out IntPtr bstr)
    {
        bstr = Marshal.StringToBSTR(string.Empty);
        return S_OK;
    }
    public int put_StatusText([MarshalAs(UnmanagedType.BStr)] string s) => S_OK;
    public int get_ToolBar(out int v) { v = 0; return S_OK; }
    public int put_ToolBar(int v) => S_OK;
    public int get_MenuBar(out short v) { v = 0; return S_OK; }
    public int put_MenuBar(short v) => S_OK;
    public int get_FullScreen(out short v) { v = 0; return S_OK; }
    public int put_FullScreen(short v) => S_OK;
}

[StructLayout(LayoutKind.Sequential)]
internal struct ShellOpenMsg
{
    public IntPtr hwnd;
    public uint message;
    public IntPtr wParam;
    public IntPtr lParam;
    public uint time;
    public int ptX;
    public int ptY;
}

/// <summary>Raw shell/user32 P/Invokes shared by the --shell-open broker.</summary>
internal static class ShellOpenNative
{
    internal static readonly Guid ShellWindowsClsid = new("9BA05972-F6A8-11CF-A442-00A0C90A8F39");

    internal const int S_OK = 0;
    internal const uint WM_CLOSE = 0x0010;
    internal const uint WM_QUIT = 0x0012;
    internal const uint PM_REMOVE = 0x0001;
    internal const uint QS_ALLINPUT = 0x04FF;
    internal const uint MWMO_INPUTAVAILABLE = 0x0004;
    internal const uint COINIT_APARTMENTTHREADED = 0x2;
    internal const int RPC_E_CHANGED_MODE = unchecked((int)0x80010106);
    internal const uint WS_EX_TOOLWINDOW = 0x00000080;
    internal const uint WS_EX_NOACTIVATE = 0x08000000;
    internal const uint WS_POPUP = 0x80000000;
    internal const int SWC_BROWSER = 1;

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    internal static extern int SHParseDisplayName(
        string pszName, IntPtr pbc, out IntPtr ppidl, uint sfgaoIn, out uint psfgaoOut);

    [DllImport("shell32.dll")]
    internal static extern IntPtr ILCombine(IntPtr pidl1, IntPtr pidl2);

    [DllImport("shell32.dll")]
    internal static extern int ILGetSize(IntPtr pidl);

    [DllImport("shell32.dll")]
    internal static extern int SHCreateItemFromIDList(
        IntPtr pidl, ref Guid riid, [MarshalAs(UnmanagedType.Interface)] out IShellItem? ppv);

    [DllImport("propsys.dll")]
    internal static extern int InitVariantFromBuffer(IntPtr pv, uint cb, IntPtr pvar);

    [DllImport("oleaut32.dll")]
    internal static extern int VariantClear(IntPtr pvar);

    [DllImport("ole32.dll")]
    internal static extern void CoTaskMemFree(IntPtr pv);

    [DllImport("ole32.dll")]
    internal static extern int CoInitializeEx(IntPtr pvReserved, uint dwCoInit);

    [DllImport("ole32.dll")]
    internal static extern void CoUninitialize();

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    internal static extern IntPtr CreateWindowExW(
        uint dwExStyle, string lpClassName, string? lpWindowName, uint dwStyle,
        int x, int y, int nWidth, int nHeight,
        IntPtr hWndParent, IntPtr hMenu, IntPtr hInstance, IntPtr lpParam);

    [DllImport("user32.dll")]
    internal static extern bool DestroyWindow(IntPtr hwnd);

    [DllImport("user32.dll")]
    internal static extern bool PostMessage(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")]
    internal static extern bool PeekMessage(
        out ShellOpenMsg msg, IntPtr hwnd, uint min, uint max, uint remove);

    [DllImport("user32.dll")]
    internal static extern bool TranslateMessage(ref ShellOpenMsg msg);

    [DllImport("user32.dll")]
    internal static extern IntPtr DispatchMessage(ref ShellOpenMsg msg);

    [DllImport("user32.dll")]
    internal static extern uint MsgWaitForMultipleObjectsEx(
        uint count, IntPtr[]? handles, uint ms, uint wakeMask, uint flags);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    internal static extern IntPtr GetModuleHandleW(string? name);

    [DllImport("kernel32.dll")]
    internal static extern uint GetCurrentThreadId();
}

// --- Shell COM interfaces -------------------------------------------------
// Signatures and declaration order follow the Windows SDK headers (ExDisp.h,
// ShObjIdl_core.h, ShlGuid.h). Do not reorder or add/remove methods: the CLR
// builds the CCW vtable from this order.

[ComImport, Guid("43826D1E-E718-42EE-BC55-A1E261C37BFE"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
public interface IShellItem
{
    [PreserveSig] int BindToHandler(IntPtr pbc, ref Guid bhid, ref Guid riid, out IntPtr ppv);
    [PreserveSig] int GetParent(out IShellItem ppsi);
    [PreserveSig] int GetDisplayName(uint sigdnName, out IntPtr ppszName);
    [PreserveSig] int GetAttributes(uint sfgaoMask, out uint psfgaoAttribs);
    [PreserveSig] int Compare(IShellItem psi, uint hint, out int piOrder);
}

[ComImport, Guid("000214E3-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
public interface IShellView
{
    [PreserveSig] int GetWindow(out IntPtr phwnd);
    [PreserveSig] int ContextSensitiveHelp(int fEnterMode);
    [PreserveSig] int TranslateAccelerator(IntPtr pmsg);
    [PreserveSig] int EnableModeless(int fEnable);
    [PreserveSig] int UIActivate(uint uState);
    [PreserveSig] int Refresh();
    [PreserveSig] int CreateViewWindow(IntPtr psvPrevious, IntPtr pfs, IntPtr psb, IntPtr prcView, out IntPtr phWnd);
    [PreserveSig] int DestroyViewWindow();
    [PreserveSig] int GetCurrentInfo(IntPtr pfs);
    [PreserveSig] int AddPropertySheetPages(uint dwReserved, IntPtr pfn, IntPtr lparam);
    [PreserveSig] int SaveViewState();
    [PreserveSig] int SelectItem(IntPtr pidlItem, uint uFlags);
    [PreserveSig] int GetItemObject(uint uItem, ref Guid riid, out IntPtr ppv);
}

[ComImport, Guid("000214E2-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
public interface IShellBrowser
{
    [PreserveSig] int GetWindow(out IntPtr phwnd);
    [PreserveSig] int ContextSensitiveHelp(int fEnterMode);
    [PreserveSig] int InsertMenusSB(IntPtr hmenuShared, IntPtr lpMenuWidths);
    [PreserveSig] int SetMenuSB(IntPtr hmenuShared, IntPtr holemenuRes, IntPtr hwndActiveObject);
    [PreserveSig] int RemoveMenusSB(IntPtr hmenuShared);
    [PreserveSig] int SetStatusTextSB(IntPtr pszStatusText);
    [PreserveSig] int EnableModelessSB(int fEnable);
    [PreserveSig] int TranslateAcceleratorSB(IntPtr pmsg, ushort wID);
    [PreserveSig] int BrowseObject(IntPtr pidl, uint wFlags);
    [PreserveSig] int GetViewStateStream(uint grfMode, out IntPtr ppStrm);
    [PreserveSig] int GetControlWindow(uint id, out IntPtr phwnd);
    [PreserveSig] int SendControlMsg(uint id, uint uMsg, IntPtr wParam, IntPtr lParam, out IntPtr pret);
    [PreserveSig] int QueryActiveShellView(out IntPtr ppshv);
    [PreserveSig] int OnViewWindowActive(IntPtr pshv);
    [PreserveSig] int SetToolbarItems(IntPtr lpButtons, uint nButtons, uint uFlags);
}

[ComImport, Guid("6D5140C1-7436-11CE-8034-00AA006009FA"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
public interface IServiceProvider
{
    [PreserveSig] int QueryService(ref Guid guidService, ref Guid riid, out IntPtr ppvObject);
}

[ComImport, Guid("00000114-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
public interface IOleWindow
{
    [PreserveSig] int GetWindow(out IntPtr phwnd);
    [PreserveSig] int ContextSensitiveHelp(int fEnterMode);
}

[ComImport, Guid("85CB6900-4D95-11CF-960C-0080C7F4EE85"), InterfaceType(ComInterfaceType.InterfaceIsDual)]
public interface IShellWindows
{
    [PreserveSig] int get_Count(out int count);
    [PreserveSig] int Item(IntPtr index, out IntPtr folder);
    [PreserveSig] int _NewEnum(out IntPtr ppunk);
    [PreserveSig] int Register(IntPtr pid, int hwnd, int swClass, out int plCookie);
    [PreserveSig] int RegisterPending(int lThreadId, IntPtr pvarloc, IntPtr pvarlocRoot, int swClass, out int plCookie);
    [PreserveSig] int Revoke(int lCookie);
    [PreserveSig] int OnNavigate(int lCookie, IntPtr pvarLoc);
    [PreserveSig] int OnActivated(int lCookie, short fActive);
    [PreserveSig] int FindWindowSW(IntPtr pvarLoc, IntPtr pvarLocRoot, int swClass, out int phwnd, int swfwOptions, out IntPtr ppdispOut);
    [PreserveSig] int OnCreated(int lCookie, IntPtr punk);
    [PreserveSig] int ProcessAttachDetach(short fAttach);
}

[ComImport, Guid("EAB22AC1-30C1-11CF-A7EB-0000C05BAE0B"), InterfaceType(ComInterfaceType.InterfaceIsDual)]
public interface IWebBrowser
{
    [PreserveSig] int GoBack();
    [PreserveSig] int GoForward();
    [PreserveSig] int GoHome();
    [PreserveSig] int GoSearch();
    [PreserveSig] int Navigate([MarshalAs(UnmanagedType.BStr)] string url, IntPtr flags, IntPtr target, IntPtr post, IntPtr headers);
    [PreserveSig] int Refresh();
    [PreserveSig] int Refresh2(IntPtr level);
    [PreserveSig] int Stop();
    [PreserveSig] int get_Application(out IntPtr ppDisp);
    [PreserveSig] int get_Parent(out IntPtr ppDisp);
    [PreserveSig] int get_Container(out IntPtr ppDisp);
    [PreserveSig] int get_Document(out IntPtr ppDisp);
    [PreserveSig] int get_TopLevelContainer(out short pBool);
    [PreserveSig] int get_Type(out IntPtr bstr);
    [PreserveSig] int get_Left(out int pl);
    [PreserveSig] int put_Left(int v);
    [PreserveSig] int get_Top(out int pl);
    [PreserveSig] int put_Top(int v);
    [PreserveSig] int get_Width(out int pl);
    [PreserveSig] int put_Width(int v);
    [PreserveSig] int get_Height(out int pl);
    [PreserveSig] int put_Height(int v);
    [PreserveSig] int get_LocationName(out IntPtr bstr);
    [PreserveSig] int get_LocationURL(out IntPtr bstr);
    [PreserveSig] int get_Busy(out short pBool);
}

[ComImport, Guid("0002DF05-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsDual)]
public interface IWebBrowserApp
{
    [PreserveSig] int GoBack();
    [PreserveSig] int GoForward();
    [PreserveSig] int GoHome();
    [PreserveSig] int GoSearch();
    [PreserveSig] int Navigate([MarshalAs(UnmanagedType.BStr)] string url, IntPtr flags, IntPtr target, IntPtr post, IntPtr headers);
    [PreserveSig] int Refresh();
    [PreserveSig] int Refresh2(IntPtr level);
    [PreserveSig] int Stop();
    [PreserveSig] int get_Application(out IntPtr ppDisp);
    [PreserveSig] int get_Parent(out IntPtr ppDisp);
    [PreserveSig] int get_Container(out IntPtr ppDisp);
    [PreserveSig] int get_Document(out IntPtr ppDisp);
    [PreserveSig] int get_TopLevelContainer(out short pBool);
    [PreserveSig] int get_Type(out IntPtr bstr);
    [PreserveSig] int get_Left(out int pl);
    [PreserveSig] int put_Left(int v);
    [PreserveSig] int get_Top(out int pl);
    [PreserveSig] int put_Top(int v);
    [PreserveSig] int get_Width(out int pl);
    [PreserveSig] int put_Width(int v);
    [PreserveSig] int get_Height(out int pl);
    [PreserveSig] int put_Height(int v);
    [PreserveSig] int get_LocationName(out IntPtr bstr);
    [PreserveSig] int get_LocationURL(out IntPtr bstr);
    [PreserveSig] int get_Busy(out short pBool);
    [PreserveSig] int Quit();
    [PreserveSig] int ClientToWindow(ref int width, ref int height);
    [PreserveSig] int PutProperty([MarshalAs(UnmanagedType.BStr)] string property, IntPtr vtValue);
    [PreserveSig] int GetProperty([MarshalAs(UnmanagedType.BStr)] string property, IntPtr pvtValue);
    [PreserveSig] int get_Name(out IntPtr bstr);
    [PreserveSig] int get_HWND(out IntPtr hwnd);
    [PreserveSig] int get_FullName(out IntPtr bstr);
    [PreserveSig] int get_Path(out IntPtr bstr);
    [PreserveSig] int get_Visible(out short pBool);
    [PreserveSig] int put_Visible(short v);
    [PreserveSig] int get_StatusBar(out short pBool);
    [PreserveSig] int put_StatusBar(short v);
    [PreserveSig] int get_StatusText(out IntPtr bstr);
    [PreserveSig] int put_StatusText([MarshalAs(UnmanagedType.BStr)] string s);
    [PreserveSig] int get_ToolBar(out int v);
    [PreserveSig] int put_ToolBar(int v);
    [PreserveSig] int get_MenuBar(out short v);
    [PreserveSig] int put_MenuBar(short v);
    [PreserveSig] int get_FullScreen(out short v);
    [PreserveSig] int put_FullScreen(short v);
}
