using System.IO;
using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;
using System.Threading;

namespace FileTabs.Tests;

public sealed class ShellOpenBrokerTests
{
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int GetIntPtrFn(IntPtr self, out IntPtr value);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int GetShortFn(IntPtr self, out short value);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int GetTypeInfoCountFn(IntPtr self, ref uint pctinfo);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int QueryServiceFn(IntPtr self, ref Guid service, ref Guid riid, out IntPtr ppv);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int QueryActiveShellViewFn(IntPtr self, out IntPtr ppshv);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int SelectItemFn(IntPtr self, IntPtr pidlItem, uint uFlags);

    [DllImport("shell32.dll")]
    private static extern IntPtr ILFindLastID(IntPtr pidl);

    private static readonly Guid IID_IDispatch = new("00020400-0000-0000-C000-000000000046");
    private static readonly Guid IID_IWebBrowser = new("EAB22AC1-30C1-11CF-A7EB-0000C05BAE0B");
    private static readonly Guid IID_IServiceProvider = new("6D5140C1-7436-11CE-8034-00AA006009FA");
    private static readonly Guid IID_IShellBrowser = new("000214E2-0000-0000-C000-000000000046");
    private static readonly Guid SID_STopLevelBrowser = new("4C96BE40-915C-11CF-99D3-00AA004AE837");

    private sealed class TempFolder : IDisposable
    {
        public string FolderPath { get; }
        public string FilePath { get; }

        public TempFolder()
        {
            FolderPath = Path.Combine(
                Path.GetTempPath(), "FileTabsShellOpenTests_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(FolderPath);
            FilePath = Path.Combine(FolderPath, "reveal-target.txt");
            File.WriteAllText(FilePath, "x");
        }

        public void Dispose()
        {
            try { Directory.Delete(FolderPath, recursive: true); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }

    [Theory]
    [InlineData(@"C:\", @"C:\")]
    [InlineData(@"C:""", @"C:\")]
    [InlineData(@"C:\work", @"C:\work")]
    [InlineData(@"C:\work\a b", @"C:\work\a b")]
    [InlineData(@"C:\work""", @"C:\work\")]
    [InlineData("  C:\\work  ", @"C:\work")]
    public void NormalizeShellPath_RestoresEscapedTrailingQuote(string raw, string expected)
    {
        Assert.Equal(expected, ShellOpenBroker.NormalizeShellPath(raw));
    }

    [Fact]
    public void TryGetShellOpenPath_ParsesRedirectedCommandLine()
    {
        Assert.True(ShellOpenBroker.TryGetShellOpenPath(
            new[] { "--shell-open", @"C:\work" }, out var path));
        Assert.Equal(@"C:\work", path);

        Assert.True(ShellOpenBroker.TryGetShellOpenPath(
            new[] { "--SHELL-OPEN", @"C:\work\a b" }, out path));
        Assert.Equal(@"C:\work\a b", path);

        // Drive root arrives as C:" after CommandLineToArgvW quote escaping.
        Assert.True(ShellOpenBroker.TryGetShellOpenPath(
            new[] { "--shell-open", "C:\"" }, out path));
        Assert.Equal(@"C:\", path);

        Assert.False(ShellOpenBroker.TryGetShellOpenPath(Array.Empty<string>(), out _));
        Assert.False(ShellOpenBroker.TryGetShellOpenPath(new[] { "--shell-open" }, out _));
        Assert.False(ShellOpenBroker.TryGetShellOpenPath(new[] { "--shell-open", "  " }, out _));
        Assert.False(ShellOpenBroker.TryGetShellOpenPath(new[] { "--other", @"C:\work" }, out _));
    }

    [Fact]
    public void Stub_IWebBrowserAppVtableSlotsAndIDispatch_MatchExdispLayout()
    {
        using var temp = new TempFolder();
        RunInCom(() =>
        {
            IntPtr hwnd = CreateHiddenWindow();
            IntPtr folderPidl = ParsePidl(temp.FolderPath);
            try
            {
                var stub = new ShellOpenStub { WindowHandle = hwnd, FolderPidl = folderPidl };
                IntPtr appPtr = Marshal.GetComInterfaceForObject(stub, typeof(IWebBrowserApp));
                Assert.NotEqual(IntPtr.Zero, appPtr);
                try
                {
                    // Raw vtable slots, independent of managed interface metadata:
                    // IWebBrowser(25) + IWebBrowserApp(20), methods start at slot 7.
                    // get_TopLevelContainer = 7 + 12 = 19,
                    // get_HWND = 7 + 25 + 5 = 37,
                    // get_Visible = 7 + 25 + 8 = 40.
                    var getTopLevelContainer = GetVtableFunction<GetShortFn>(appPtr, 19);
                    Assert.Equal(0, getTopLevelContainer(appPtr, out short topLevel));
                    Assert.Equal(-1, topLevel); // VARIANT_TRUE

                    var getHwnd = GetVtableFunction<GetIntPtrFn>(appPtr, 37);
                    Assert.Equal(0, getHwnd(appPtr, out IntPtr reportedHwnd));
                    Assert.Equal(hwnd, reportedHwnd);

                    var getVisible = GetVtableFunction<GetShortFn>(appPtr, 40);
                    Assert.Equal(0, getVisible(appPtr, out short visible));
                    Assert.Equal(0, visible); // VARIANT_FALSE

                    // IDispatch: QI succeeds and the auto-generated IDispatch
                    // occupies slots 3-6 before the managed methods at slot 7.
                    Guid iidDispatch = IID_IDispatch;
                    int hr = Marshal.QueryInterface(appPtr, in iidDispatch, out IntPtr dispatchPtr);
                    Assert.Equal(0, hr);
                    Assert.NotEqual(IntPtr.Zero, dispatchPtr);
                    try
                    {
                        var getTypeInfoCount = GetVtableFunction<GetTypeInfoCountFn>(dispatchPtr, 3);
                        uint typeInfoCount = 0;
                        _ = getTypeInfoCount(dispatchPtr, ref typeInfoCount);
                        Assert.Equal(0u, typeInfoCount);
                    }
                    finally
                    {
                        _ = Marshal.Release(dispatchPtr);
                    }

                    // QI for IWebBrowser yields the 25-method vtable; slot 19 is
                    // still get_TopLevelContainer (methods start at slot 7).
                    Guid iidWebBrowser = IID_IWebBrowser;
                    hr = Marshal.QueryInterface(appPtr, in iidWebBrowser, out IntPtr webBrowserPtr);
                    Assert.Equal(0, hr);
                    Assert.NotEqual(IntPtr.Zero, webBrowserPtr);
                    try
                    {
                        var webBrowserTopLevel = GetVtableFunction<GetShortFn>(webBrowserPtr, 19);
                        Assert.Equal(0, webBrowserTopLevel(webBrowserPtr, out short wbTopLevel));
                        Assert.Equal(-1, wbTopLevel);
                    }
                    finally
                    {
                        _ = Marshal.Release(webBrowserPtr);
                    }
                }
                finally
                {
                    _ = Marshal.Release(appPtr);
                }
            }
            finally
            {
                ShellOpenNative.CoTaskMemFree(folderPidl);
                _ = ShellOpenNative.DestroyWindow(hwnd);
            }
        });
    }

    [Fact]
    public void Stub_ServiceProviderBrowserViewChain_ResolvesSelectedItemPath()
    {
        using var temp = new TempFolder();
        RunInCom(() =>
        {
            IntPtr hwnd = CreateHiddenWindow();
            IntPtr folderPidl = ParsePidl(temp.FolderPath);
            IntPtr itemPidl = ParsePidl(temp.FilePath);
            try
            {
                var stub = new ShellOpenStub { WindowHandle = hwnd, FolderPidl = folderPidl };
                IntPtr appPtr = Marshal.GetComInterfaceForObject(stub, typeof(IWebBrowserApp));
                Assert.NotEqual(IntPtr.Zero, appPtr);
                try
                {
                    Guid iidServiceProvider = IID_IServiceProvider;
                    int hr = Marshal.QueryInterface(
                        appPtr, in iidServiceProvider, out IntPtr spPtr);
                    Assert.Equal(0, hr);
                    Assert.NotEqual(IntPtr.Zero, spPtr);
                    try
                    {
                        // IServiceProvider::QueryService is vtable slot 3.
                        var queryService = GetVtableFunction<QueryServiceFn>(spPtr, 3);
                        Guid service = SID_STopLevelBrowser;
                        Guid riid = IID_IShellBrowser;
                        hr = queryService(spPtr, ref service, ref riid, out IntPtr browserPtr);
                        Assert.Equal(0, hr);
                        Assert.NotEqual(IntPtr.Zero, browserPtr);
                        try
                        {
                            // IShellBrowser: IOleWindow(2) + 10 methods before
                            // QueryActiveShellView -> slot 3 + 2 + 10 = 15.
                            var queryActiveShellView =
                                GetVtableFunction<QueryActiveShellViewFn>(browserPtr, 15);
                            hr = queryActiveShellView(browserPtr, out IntPtr viewPtr);
                            Assert.Equal(0, hr);
                            Assert.NotEqual(IntPtr.Zero, viewPtr);
                            try
                            {
                                // IShellView: IOleWindow(2) + 9 methods before
                                // SelectItem -> slot 3 + 2 + 9 = 14.
                                var selectItem = GetVtableFunction<SelectItemFn>(viewPtr, 14);
                                IntPtr childPidl = ILFindLastID(itemPidl);
                                Assert.NotEqual(IntPtr.Zero, childPidl);
                                // Real SHOpenFolderAndSelectItems flags:
                                // SVSI_SELECT|SVSI_DESELECTOTHERS|SVSI_ENSUREVISIBLE|SVSI_FOCUSED.
                                hr = selectItem(viewPtr, childPidl, 0x1D);
                                Assert.Equal(0, hr);
                                Assert.Equal(temp.FilePath, stub.SelectedItemPath, ignoreCase: true);
                            }
                            finally
                            {
                                _ = Marshal.Release(viewPtr);
                            }
                        }
                        finally
                        {
                            _ = Marshal.Release(browserPtr);
                        }
                    }
                    finally
                    {
                        _ = Marshal.Release(spPtr);
                    }
                }
                finally
                {
                    _ = Marshal.Release(appPtr);
                }
            }
            finally
            {
                ShellOpenNative.CoTaskMemFree(itemPidl);
                ShellOpenNative.CoTaskMemFree(folderPidl);
                _ = ShellOpenNative.DestroyWindow(hwnd);
            }
        });
    }

    [Fact]
    public void Stub_SelectItem_IgnoresNonSelectAndEditFlags_ThenResolvesSelect()
    {
        using var temp = new TempFolder();
        RunInCom(() =>
        {
            IntPtr folderPidl = ParsePidl(temp.FolderPath);
            IntPtr itemPidl = ParsePidl(temp.FilePath);
            try
            {
                var stub = new ShellOpenStub { FolderPidl = folderPidl };
                IntPtr childPidl = ILFindLastID(itemPidl);
                Assert.NotEqual(IntPtr.Zero, childPidl);

                Assert.Equal(0, stub.SelectItem(childPidl, 0));       // SVSI_DESELECT
                Assert.Null(stub.SelectedItemPath);
                Assert.Equal(0, stub.SelectItem(childPidl, 0x3));     // SVSI_EDIT = SELECT|0x2
                Assert.Null(stub.SelectedItemPath);
                Assert.Equal(0, stub.SelectItem(IntPtr.Zero, 0x1));   // no item
                Assert.Null(stub.SelectedItemPath);

                Assert.Equal(0, stub.SelectItem(childPidl, 0x1D));    // real shell flags
                Assert.Equal(temp.FilePath, stub.SelectedItemPath, ignoreCase: true);
            }
            finally
            {
                ShellOpenNative.CoTaskMemFree(itemPidl);
                ShellOpenNative.CoTaskMemFree(folderPidl);
            }
        });
    }

    [Fact]
    public void Handshake_RegistersTransientBrowserWithShellWindows_AndRevokesOnDispose()
    {
        using var temp = new TempFolder();
        RunInCom(() =>
        {
            IntPtr folderPidl = ParsePidl(temp.FolderPath);
            try
            {
                var shellWindowsType = Type.GetTypeFromCLSID(ShellOpenNative.ShellWindowsClsid);
                Assert.NotNull(shellWindowsType);
                var shellWindows = (IShellWindows)Activator.CreateInstance(shellWindowsType!)!;
                IntPtr pidlVar = Marshal.AllocHGlobal(32);
                IntPtr emptyVar = Marshal.AllocHGlobal(32);
                for (int i = 0; i < 32; i++)
                {
                    Marshal.WriteByte(pidlVar, i, 0);
                    Marshal.WriteByte(emptyVar, i, 0);
                }
                try
                {
                    int hr = ShellOpenNative.InitVariantFromBuffer(
                        folderPidl, (uint)ShellOpenNative.ILGetSize(folderPidl), pidlVar);
                    Assert.Equal(0, hr);

                    int hiddenHwnd;
                    using (var handshake = ShellOpenHandshake.TryCreate(folderPidl))
                    {
                        Assert.NotNull(handshake);
                        hiddenHwnd = unchecked((int)handshake!.Stub.WindowHandle.ToInt64());
                        Assert.NotEqual(0, hiddenHwnd);

                        hr = shellWindows.FindWindowSW(
                            pidlVar, emptyVar, ShellOpenNative.SWC_BROWSER,
                            out int foundHwnd, 1, out IntPtr foundDisp);
                        Assert.Equal(0, hr);
                        Assert.Equal(hiddenHwnd, foundHwnd);
                        if (foundDisp != IntPtr.Zero) _ = Marshal.Release(foundDisp);
                    }

                    // Dispose revoked the registration and destroyed the hidden
                    // window, so the same lookup must no longer return it.
                    hr = shellWindows.FindWindowSW(
                        pidlVar, emptyVar, ShellOpenNative.SWC_BROWSER,
                        out int afterHwnd, 1, out IntPtr afterDisp);
                    if (afterDisp != IntPtr.Zero) _ = Marshal.Release(afterDisp);
                    Assert.True(hr < 0 || afterHwnd != hiddenHwnd,
                        $"Revoked shell window still reported (hwnd={afterHwnd}, hr=0x{hr:X8}).");
                }
                finally
                {
                    _ = ShellOpenNative.VariantClear(pidlVar);
                    _ = ShellOpenNative.VariantClear(emptyVar);
                    Marshal.FreeHGlobal(pidlVar);
                    Marshal.FreeHGlobal(emptyVar);
                    _ = Marshal.FinalReleaseComObject(shellWindows);
                }
            }
            finally
            {
                ShellOpenNative.CoTaskMemFree(folderPidl);
            }
        });
    }

    private static void RunInCom(Action action)
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            int coHr = ShellOpenNative.CoInitializeEx(
                IntPtr.Zero, ShellOpenNative.COINIT_APARTMENTTHREADED);
            try
            {
                action();
            }
            catch (Exception ex)
            {
                failure = ex;
            }
            finally
            {
                if (coHr >= 0) ShellOpenNative.CoUninitialize();
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.IsBackground = true;
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(30)), "STA test thread timed out.");
        if (failure is not null)
        {
            ExceptionDispatchInfo.Capture(failure).Throw();
        }
    }

    private static IntPtr CreateHiddenWindow()
    {
        IntPtr hwnd = ShellOpenNative.CreateWindowExW(
            ShellOpenNative.WS_EX_TOOLWINDOW | ShellOpenNative.WS_EX_NOACTIVATE,
            "STATIC", null, ShellOpenNative.WS_POPUP,
            0, 0, 0, 0,
            IntPtr.Zero, IntPtr.Zero,
            ShellOpenNative.GetModuleHandleW(null), IntPtr.Zero);
        Assert.NotEqual(IntPtr.Zero, hwnd);
        return hwnd;
    }

    private static IntPtr ParsePidl(string path)
    {
        int hr = ShellOpenNative.SHParseDisplayName(path, IntPtr.Zero, out var pidl, 0, out _);
        Assert.True(hr >= 0 && pidl != IntPtr.Zero,
            $"SHParseDisplayName failed for '{path}': 0x{hr:X8}");
        return pidl;
    }

    private static T GetVtableFunction<T>(IntPtr comPtr, int slot) where T : Delegate
    {
        IntPtr vtable = Marshal.ReadIntPtr(comPtr);
        Assert.NotEqual(IntPtr.Zero, vtable);
        IntPtr fn = Marshal.ReadIntPtr(vtable, slot * IntPtr.Size);
        Assert.NotEqual(IntPtr.Zero, fn);
        return Marshal.GetDelegateForFunctionPointer<T>(fn);
    }
}
