using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using Microsoft.WindowsAPICodePack.Controls.WindowsForms;

namespace FileTabs;

/// <summary>
/// 轻量选择快照：单次 COM 遍历同时满足重命名按钮、文件操作按钮和状态栏的判定，
/// 避免 WindowsAPICodePack 的 <c>ExplorerBrowser.SelectedItems</c> / <c>Items</c>
/// 每次访问都把整个 IShellItemArray 全量物化为 ShellObjectCollection。
/// </summary>
internal readonly record struct ShellSelectionSnapshot(
    int SelectedCount,
    bool HasAnyFileSystemItem,
    bool CanRenameSingleItem,
    bool AllFolders,
    List<string>? SelectedFolderPaths,
    int TotalItemCount)
{
    public static readonly ShellSelectionSnapshot Empty = new(0, false, false, false, null, 0);
}

/// <summary>
/// 直接通过 IExplorerBrowser → IFolderView → IShellItemArray / IShellItem 做 O(1) 计数与
/// 按需早停遍历，绕开 WindowsAPICodePack 逐项 <c>ShellObjectFactory.Create</c> 的开销。
/// </summary>
internal static class ShellViewQuery
{
    private const uint SvgIoSelection = 0x00000001;
    private const uint SvgIoAllView = 0x00000002;
    private const uint SfgaoFolder = 0x20000000;
    private const uint SfgaoFileSystem = 0x40000000;
    private const uint SigdnDesktopAbsoluteParsing = 0x80028000;
    private const uint SigdnFileSysPath = 0x80058000;

    private static Guid IidFolderView = new("cde725b0-ccc9-4519-917e-325d72fab4ce");
    private static Guid IidShellView = new("000214e3-0000-0000-c000-000000000046");
    private static Guid IidShellItemArray = new("b63ea76d-1f85-456f-a19c-48159efa858b");

    private static readonly FieldInfo? ExplorerBrowserControlField =
        typeof(ExplorerBrowser).GetField(
            "explorerBrowserControl",
            BindingFlags.Instance | BindingFlags.NonPublic);

    /// <summary>O(1) 获取当前视图的项目总数。</summary>
    public static int GetItemCount(ExplorerBrowser browser)
    {
        var view = GetFolderView(browser);
        if (view is null) return 0;
        try
        {
            return view.ItemCount(SvgIoAllView, out var count) == 0 ? count : 0;
        }
        finally
        {
            Marshal.ReleaseComObject(view);
        }
    }

    /// <summary>O(1) 获取当前选中项数量。</summary>
    public static int GetSelectedCount(ExplorerBrowser browser)
    {
        var view = GetFolderView(browser);
        if (view is null) return 0;
        try
        {
            return view.ItemCount(SvgIoSelection, out var count) == 0 ? count : 0;
        }
        finally
        {
            Marshal.ReleaseComObject(view);
        }
    }

    /// <summary>
    /// 单次快照：对纯文件或混合全选在检查 2 项后立刻早停（O(1)），
    /// 仅全文件夹选中时才收集路径并 O(1) 读取视图总数。
    /// </summary>
    public static ShellSelectionSnapshot GetSelectionSnapshot(ExplorerBrowser browser)
    {
        var view = GetFolderView(browser);
        if (view is null) return ShellSelectionSnapshot.Empty;
        try
        {
            if (view.ItemCount(SvgIoSelection, out var selectedCount) != 0 || selectedCount <= 0)
            {
                return ShellSelectionSnapshot.Empty;
            }

            var iidArray = IidShellItemArray;
            if (view.Items(SvgIoSelection, ref iidArray, out var arrayObj) != 0
                || arrayObj is not INativeShellItemArray array)
            {
                return ShellSelectionSnapshot.Empty;
            }

            try
            {
                if (array.GetCount(out var count) != 0 || count == 0)
                {
                    return ShellSelectionSnapshot.Empty;
                }

                var fsCount = 0;
                var allFolders = true;
                List<string>? folderPaths = null;

                for (uint i = 0; i < count; i++)
                {
                    if (array.GetItemAt(i, out var item) != 0 || item is null) continue;
                    try
                    {
                        var mask = SfgaoFolder | SfgaoFileSystem;
                        if (item.GetAttributes(mask, out var attrs) != 0)
                        {
                            allFolders = false;
                            folderPaths = null;
                            continue;
                        }

                        var isFolder = (attrs & SfgaoFolder) != 0;
                        var isFileSystem = (attrs & SfgaoFileSystem) != 0;
                        if (isFileSystem) fsCount++;

                        if (!isFolder)
                        {
                            allFolders = false;
                            folderPaths = null;
                        }
                        else if (allFolders && isFileSystem)
                        {
                            if (item.GetDisplayName(SigdnFileSysPath, out var path) == 0
                                && !string.IsNullOrWhiteSpace(path)
                                && Path.IsPathRooted(path))
                            {
                                folderPaths ??= new List<string>((int)Math.Min(count, 64));
                                folderPaths.Add(path);
                            }
                        }

                        // 非全文件夹且已确认至少有 2 个文件系统项：
                        // HasAnyFileSystemItem=true、CanRenameSingleItem=false、AllFolders=false
                        // 均已定案，剩余数千上万项无需再查。
                        if (!allFolders && fsCount >= 2) break;
                    }
                    finally
                    {
                        Marshal.ReleaseComObject(item);
                    }
                }

                var totalCount = 0;
                if (allFolders)
                {
                    _ = view.ItemCount(SvgIoAllView, out totalCount);
                }

                return new ShellSelectionSnapshot(
                    SelectedCount: (int)count,
                    HasAnyFileSystemItem: fsCount > 0,
                    CanRenameSingleItem: fsCount == 1,
                    AllFolders: allFolders,
                    SelectedFolderPaths: allFolders ? (folderPaths ?? new List<string>()) : null,
                    TotalItemCount: totalCount);
            }
            finally
            {
                Marshal.ReleaseComObject(array);
            }
        }
        finally
        {
            Marshal.ReleaseComObject(view);
        }
    }

    /// <summary>收集当前所有选中的真实文件系统路径，不物化 ShellObject。</summary>
    public static List<string> GetSelectedFileSystemPaths(ExplorerBrowser browser)
    {
        var result = new List<string>();
        var view = GetFolderView(browser);
        if (view is null) return result;
        try
        {
            if (view.ItemCount(SvgIoSelection, out var selectedCount) != 0 || selectedCount <= 0)
            {
                return result;
            }

            var iidArray = IidShellItemArray;
            if (view.Items(SvgIoSelection, ref iidArray, out var arrayObj) != 0
                || arrayObj is not INativeShellItemArray array)
            {
                return result;
            }

            try
            {
                if (array.GetCount(out var count) != 0 || count == 0) return result;
                result.Capacity = (int)count;
                for (uint i = 0; i < count; i++)
                {
                    if (array.GetItemAt(i, out var item) != 0 || item is null) continue;
                    try
                    {
                        if (item.GetAttributes(SfgaoFileSystem, out var attrs) == 0
                            && (attrs & SfgaoFileSystem) != 0
                            && item.GetDisplayName(SigdnFileSysPath, out var path) == 0
                            && !string.IsNullOrWhiteSpace(path)
                            && Path.IsPathRooted(path))
                        {
                            result.Add(path);
                        }
                    }
                    finally
                    {
                        Marshal.ReleaseComObject(item);
                    }
                }
            }
            finally
            {
                Marshal.ReleaseComObject(array);
            }
        }
        finally
        {
            Marshal.ReleaseComObject(view);
        }
        return result;
    }

    /// <summary>仅当恰好选中 1 项时返回其解析名（用于属性对话框）。</summary>
    public static bool TryGetSingleSelectedParsingName(ExplorerBrowser browser, out string? parsingName)
    {
        parsingName = null;
        var view = GetFolderView(browser);
        if (view is null) return false;
        try
        {
            if (view.ItemCount(SvgIoSelection, out var selectedCount) != 0 || selectedCount != 1)
            {
                return false;
            }

            var iidArray = IidShellItemArray;
            if (view.Items(SvgIoSelection, ref iidArray, out var arrayObj) != 0
                || arrayObj is not INativeShellItemArray array)
            {
                return false;
            }

            try
            {
                if (array.GetItemAt(0, out var item) != 0 || item is null) return false;
                try
                {
                    if (item.GetDisplayName(SigdnDesktopAbsoluteParsing, out var name) == 0
                        && !string.IsNullOrWhiteSpace(name))
                    {
                        parsingName = name;
                        return true;
                    }
                }
                finally
                {
                    Marshal.ReleaseComObject(item);
                }
            }
            finally
            {
                Marshal.ReleaseComObject(array);
            }
        }
        finally
        {
            Marshal.ReleaseComObject(view);
        }
        return false;
    }

    /// <summary>
    /// 调用原生 <c>IShellView.Refresh()</c> 强制重新枚举当前文件夹内容，
    /// 等价于 Windows 资源管理器 F5，同时保留滚动位置、不污染导航历史。
    /// </summary>
    public static bool TryRefreshView(ExplorerBrowser browser)
    {
        if (browser.IsDisposed) return false;
        if (ExplorerBrowserControlField?.GetValue(browser) is not INativeExplorerBrowser native)
        {
            return false;
        }
        var iid = IidShellView;
        var hr = native.GetCurrentView(ref iid, out var ppv);
        if (hr != 0 || ppv == IntPtr.Zero) return false;

        INativeShellView? view = null;
        try
        {
            view = (INativeShellView)Marshal.GetObjectForIUnknown(ppv);
            return view.Refresh() == 0;
        }
        finally
        {
            Marshal.Release(ppv);
            if (view is not null) Marshal.ReleaseComObject(view);
        }
    }

    private static INativeFolderView? GetFolderView(ExplorerBrowser browser)
    {
        if (browser.IsDisposed) return null;
        if (ExplorerBrowserControlField?.GetValue(browser) is not INativeExplorerBrowser native)
        {
            return null;
        }
        var iid = IidFolderView;
        var hr = native.GetCurrentView(ref iid, out var ppv);
        if (hr != 0 || ppv == IntPtr.Zero) return null;
        try
        {
            return (INativeFolderView)Marshal.GetObjectForIUnknown(ppv);
        }
        finally
        {
            // GetObjectForIUnknown 已 AddRef；释放原始接口指针避免引用计数泄漏。
            Marshal.Release(ppv);
        }
    }

    [ComImport]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    [Guid("DFD3B6B5-C10C-4BE9-85F6-A66969F402F6")]
    private interface INativeExplorerBrowser
    {
        void Initialize();
        void Destroy();
        void SetRect();
        void SetPropertyBag();
        void SetEmptyText();
        [PreserveSig] int SetFolderSettings();
        [PreserveSig] int Advise();
        [PreserveSig] int Unadvise();
        void SetOptions();
        void GetOptions();
        void BrowseToIDList();
        [PreserveSig] int BrowseToObject();
        void FillFromObject();
        void RemoveAll();
        [PreserveSig] int GetCurrentView(ref Guid riid, out IntPtr ppv);
    }

    [ComImport]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    [Guid("cde725b0-ccc9-4519-917e-325d72fab4ce")]
    private interface INativeFolderView
    {
        [PreserveSig] int GetCurrentViewMode(out uint pViewMode);
        void SetCurrentViewMode(uint viewMode);
        void GetFolder(ref Guid riid, [MarshalAs(UnmanagedType.IUnknown)] out object ppv);
        void Item(int iItemIndex, out IntPtr ppidl);
        [PreserveSig] int ItemCount(uint uFlags, out int pcItems);
        [PreserveSig] int Items(uint uFlags, ref Guid riid, [MarshalAs(UnmanagedType.IUnknown)] out object ppv);
    }

    [ComImport]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    [Guid("000214E3-0000-0000-C000-000000000046")]
    private interface INativeShellView
    {
        // IOleWindow
        [PreserveSig] int GetWindow(out IntPtr phwnd);
        [PreserveSig] int ContextSensitiveHelp(int fEnterMode);
        // IShellView
        [PreserveSig] int TranslateAccelerator(IntPtr pmsg);
        [PreserveSig] int EnableModeless(int fEnable);
        [PreserveSig] int UIActivate(uint uState);
        [PreserveSig] int Refresh();
    }

    [ComImport]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    [Guid("B63EA76D-1F85-456F-A19C-48159EFA858B")]
    private interface INativeShellItemArray
    {
        void BindToHandler();
        void GetPropertyStore();
        void GetPropertyDescriptionList();
        void GetAttributes();
        [PreserveSig] int GetCount(out uint pdwNumItems);
        [PreserveSig] int GetItemAt(uint dwIndex, out INativeShellItem ppsi);
    }

    [ComImport]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    [Guid("43826D1E-E718-42EE-BC55-A1E261C37BFE")]
    private interface INativeShellItem
    {
        void BindToHandler();
        void GetParent();
        [PreserveSig] int GetDisplayName(uint sigdnName, [MarshalAs(UnmanagedType.LPWStr)] out string ppszName);
        [PreserveSig] int GetAttributes(uint sfgaoMask, out uint psfgaoAttribs);
        void Compare();
    }
}
