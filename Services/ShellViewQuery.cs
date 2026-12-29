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

    /// <summary>
    /// COM 成功判定：S_OK(0) 与 S_FALSE(1) 都算成功。IShellItem::GetAttributes
    /// 在"请求的位里有部分不存在"时返回 S_FALSE，但照样把已解析的属性写进 out
    /// 参数——文件被同时请求 SFGAO_FOLDER 与 SFGAO_FILESYSTEM 时就是这种情形。
    /// 早期版本把 S_FALSE 当成失败跳过该条目，导致选中文件后 HasAnyFileSystemItem
    /// 恒为 false、工具栏剪切/复制/删除/重命名永远灰着（GitHub issue #3）。
    /// </summary>
    internal static bool Succeeded(int hr) => hr >= 0;

    /// <summary>
    /// 抓取休眠前的滚动位置与选中路径。滚动走 Win32，避免物化整个列表。
    /// </summary>
    public static TabViewState CaptureViewState(ExplorerBrowser browser)
    {
        var selected = GetSelectedFileSystemPaths(browser);
        return new TabViewState
        {
            ScrollPosition = TryGetVerticalScroll(browser),
            SelectedPaths = selected,
        };
    }

    /// <summary>
    /// 枚举完成后恢复滚动与选中。找不到原选中项时只恢复滚动，不报错。
    /// </summary>
    public static void RestoreViewState(ExplorerBrowser browser, TabViewState state, string? revealPath)
    {
        TrySetVerticalScroll(browser, state.ScrollPosition);
        if (!string.IsNullOrWhiteSpace(revealPath))
        {
            TrySelectItemByPath(browser, revealPath);
            return;
        }

        var restoredAny = false;
        foreach (var path in state.SelectedPaths)
        {
            if (TrySelectItemByPath(browser, path)) restoredAny = true;
        }

        if (!restoredAny)
        {
            TrySetVerticalScroll(browser, state.ScrollPosition);
        }
    }

    public static int TryGetVerticalScroll(ExplorerBrowser browser)
    {
        var hwnd = FindScrollableChild(browser);
        if (hwnd == IntPtr.Zero) return 0;
        var info = new ScrollInfo
        {
            Size = (uint)Marshal.SizeOf<ScrollInfo>(),
            Mask = SifAll,
        };
        return GetScrollInfo(hwnd, SbVert, ref info) ? info.Pos : 0;
    }

    public static void TrySetVerticalScroll(ExplorerBrowser browser, int position)
    {
        if (position <= 0) return;
        var hwnd = FindScrollableChild(browser);
        if (hwnd == IntPtr.Zero) return;
        var info = new ScrollInfo
        {
            Size = (uint)Marshal.SizeOf<ScrollInfo>(),
            Mask = SifAll,
        };
        if (!GetScrollInfo(hwnd, SbVert, ref info)) return;
        info.Pos = Math.Clamp(position, info.Min, Math.Max(info.Min, info.Max));
        _ = SetScrollInfo(hwnd, SbVert, ref info, true);
        _ = SendMessage(hwnd, WmVscroll, (IntPtr)SbThumbPosition, IntPtr.Zero);
    }

    private static IntPtr FindScrollableChild(ExplorerBrowser browser)
    {
        if (browser.IsDisposed || !browser.IsHandleCreated) return IntPtr.Zero;
        var best = IntPtr.Zero;
        var bestRange = 0;
        _ = EnumChildWindows(browser.Handle, (hwnd, _) =>
        {
            var info = new ScrollInfo
            {
                Size = (uint)Marshal.SizeOf<ScrollInfo>(),
                Mask = SifAll,
            };
            if (GetScrollInfo(hwnd, SbVert, ref info))
            {
                var range = info.Max - info.Min;
                if (range > bestRange)
                {
                    bestRange = range;
                    best = hwnd;
                }
            }
            return true;
        }, IntPtr.Zero);
        return best != IntPtr.Zero ? best : browser.Handle;
    }

    private const int SbVert = 1;
    private const uint SifAll = 0x17;
    private const int WmVscroll = 0x0115;
    private const int SbThumbPosition = 4;

    [StructLayout(LayoutKind.Sequential)]
    private struct ScrollInfo
    {
        public uint Size;
        public uint Mask;
        public int Min;
        public int Max;
        public uint Page;
        public int Pos;
        public int TrackPos;
    }

    private delegate bool EnumChildProc(IntPtr hwnd, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern bool EnumChildWindows(IntPtr parent, EnumChildProc callback, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern bool GetScrollInfo(IntPtr hwnd, int bar, ref ScrollInfo info);

    [DllImport("user32.dll")]
    private static extern int SetScrollInfo(IntPtr hwnd, int bar, ref ScrollInfo info, bool redraw);

    [DllImport("user32.dll")]
    private static extern IntPtr SendMessage(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam);

    /// <summary>
    /// 尝试就地显示/隐藏已存在的预览与详细信息窗格。找不到对应子窗口时
    /// 返回 false，调用方再走重建路径。
    /// </summary>
    public static bool TrySetExplorerPanesVisible(ExplorerBrowser browser, bool preview, bool details)
    {
        if (browser.IsDisposed || !browser.IsHandleCreated) return false;
        var previewHwnd = IntPtr.Zero;
        var detailsHwnd = IntPtr.Zero;
        _ = EnumChildWindows(browser.Handle, (hwnd, _) =>
        {
            Span<char> buffer = stackalloc char[64];
            var length = GetClassName(hwnd, ref MemoryMarshal.GetReference(buffer), buffer.Length);
            if (length <= 0) return true;
            var className = new string(buffer[..length]);
            if (className.Contains("Preview", StringComparison.OrdinalIgnoreCase)
                || className == "DUIPreviewWnd")
            {
                previewHwnd = hwnd;
            }
            else if (className.Contains("Details", StringComparison.OrdinalIgnoreCase)
                     || className == "DUIDetailsWnd")
            {
                detailsHwnd = hwnd;
            }
            return true;
        }, IntPtr.Zero);

        // 目标是显示但窗口还不存在：必须重建视图才能创建窗格。
        if ((preview && previewHwnd == IntPtr.Zero) || (details && detailsHwnd == IntPtr.Zero))
        {
            return false;
        }

        if (previewHwnd != IntPtr.Zero) _ = ShowWindow(previewHwnd, preview ? SwShow : SwHide);
        if (detailsHwnd != IntPtr.Zero) _ = ShowWindow(detailsHwnd, details ? SwShow : SwHide);
        return previewHwnd != IntPtr.Zero || detailsHwnd != IntPtr.Zero || (!preview && !details);
    }

    private const int SwHide = 0;
    private const int SwShow = 5;

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassName(IntPtr hwnd, ref char className, int maxCount);

    [DllImport("user32.dll")]
    private static extern bool ShowWindow(IntPtr hwnd, int command);

    /// <summary>O(1) 获取当前视图的项目总数。</summary>
    public static int GetItemCount(ExplorerBrowser browser)
    {
        var view = GetFolderView(browser);
        if (view is null) return 0;
        try
        {
            return Succeeded(view.ItemCount(SvgIoAllView, out var count)) ? count : 0;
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
            return Succeeded(view.ItemCount(SvgIoSelection, out var count)) ? count : 0;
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
            if (!Succeeded(view.ItemCount(SvgIoSelection, out var selectedCount)) || selectedCount <= 0)
            {
                return ShellSelectionSnapshot.Empty;
            }

            var iidArray = IidShellItemArray;
            if (!Succeeded(view.Items(SvgIoSelection, ref iidArray, out var arrayObj))
                || arrayObj is not INativeShellItemArray array)
            {
                return ShellSelectionSnapshot.Empty;
            }

            try
            {
                if (!Succeeded(array.GetCount(out var count)) || count == 0)
                {
                    return ShellSelectionSnapshot.Empty;
                }

                var fsCount = 0;
                var allFolders = true;
                List<string>? folderPaths = null;

                for (uint i = 0; i < count; i++)
                {
                    if (!Succeeded(array.GetItemAt(i, out var item)) || item is null) continue;
                    try
                    {
                        var mask = SfgaoFolder | SfgaoFileSystem;
                        if (!Succeeded(item.GetAttributes(mask, out var attrs)))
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
                            if (Succeeded(item.GetDisplayName(SigdnFileSysPath, out var path))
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
            if (!Succeeded(view.ItemCount(SvgIoSelection, out var selectedCount)) || selectedCount <= 0)
            {
                return result;
            }

            var iidArray = IidShellItemArray;
            if (!Succeeded(view.Items(SvgIoSelection, ref iidArray, out var arrayObj))
                || arrayObj is not INativeShellItemArray array)
            {
                return result;
            }

            try
            {
                if (!Succeeded(array.GetCount(out var count)) || count == 0) return result;
                result.Capacity = (int)count;
                for (uint i = 0; i < count; i++)
                {
                    if (!Succeeded(array.GetItemAt(i, out var item)) || item is null) continue;
                    try
                    {
                        if (Succeeded(item.GetAttributes(SfgaoFileSystem, out var attrs))
                            && (attrs & SfgaoFileSystem) != 0
                            && Succeeded(item.GetDisplayName(SigdnFileSysPath, out var path))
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
            if (!Succeeded(view.ItemCount(SvgIoSelection, out var selectedCount)) || selectedCount != 1)
            {
                return false;
            }

            var iidArray = IidShellItemArray;
            if (!Succeeded(view.Items(SvgIoSelection, ref iidArray, out var arrayObj))
                || arrayObj is not INativeShellItemArray array)
            {
                return false;
            }

            try
            {
                if (!Succeeded(array.GetItemAt(0, out var item)) || item is null) return false;
                try
                {
                    if (Succeeded(item.GetDisplayName(SigdnDesktopAbsoluteParsing, out var name))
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
    /// 在原生列表里选中、聚焦并滚动到指定文件系统条目。O(1)：把条目自己的
    /// pidl 直接交给 <c>IFolderView.SelectAndPositionItems</c>，不枚举视图，
    /// 选中之后仍然由原生视图持有选择状态，右键菜单与拖放的保真度不变。
    /// 条目不在当前视图里（被隐藏、属于别的文件夹）时返回 false。
    /// </summary>
    public static bool TrySelectItemByPath(ExplorerBrowser browser, string fullPath)
    {
        if (string.IsNullOrWhiteSpace(fullPath)) return false;
        var view = GetFolderView(browser);
        if (view is null) return false;

        var pidl = IntPtr.Zero;
        var childArray = IntPtr.Zero;
        try
        {
            // 解析成绝对 pidl；视图里的条目是它的最后一段（相对当前文件夹的子项）。
            if (!Succeeded(SHParseDisplayName(fullPath, IntPtr.Zero, out pidl, 0, out _))
                || pidl == IntPtr.Zero)
            {
                return false;
            }
            // SelectAndPositionItems 要的是"指向子 pidl 的指针数组"，不是 pidl 本身；
            // 第三个参数 apt 传 null 表示沿用条目当前位置。
            childArray = Marshal.AllocHGlobal(IntPtr.Size);
            Marshal.WriteIntPtr(childArray, ILFindLastID(pidl));
            return Succeeded(view.SelectAndPositionItems(
                1, childArray, IntPtr.Zero,
                SvsiSelection | SvsiDeselectOthers | SvsiEnsureVisible | SvsiFocused));
        }
        finally
        {
            if (childArray != IntPtr.Zero) Marshal.FreeHGlobal(childArray);
            if (pidl != IntPtr.Zero) Marshal.FreeCoTaskMem(pidl);
            Marshal.ReleaseComObject(view);
        }
    }

    private const uint SvsiSelection = 0x00000001;
    private const uint SvsiDeselectOthers = 0x00000004;
    private const uint SvsiEnsureVisible = 0x00000008;
    private const uint SvsiFocused = 0x00000010;

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int SHParseDisplayName(
        string name, IntPtr bindContext, out IntPtr pidl, uint attributesIn, out uint attributesOut);

    [DllImport("shell32.dll", ExactSpelling = true)]
    private static extern IntPtr ILFindLastID(IntPtr pidl);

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
        if (!Succeeded(hr) || ppv == IntPtr.Zero) return false;

        INativeShellView? view = null;
        try
        {
            view = (INativeShellView)Marshal.GetObjectForIUnknown(ppv);
            return Succeeded(view.Refresh());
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
        if (!Succeeded(hr) || ppv == IntPtr.Zero) return null;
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
        // 以下方法按 IFolderView vtable 顺序占位：少一个槽位后面全体错位，
        // 曾把 SelectAndPositionItems 调成 GetAutoArrange，选中静默失败。
        [PreserveSig] int GetSelectionMarkedItem(out int piItem);
        [PreserveSig] int GetFocusedItem(out int piItem);
        [PreserveSig] int GetItemPosition(IntPtr pidl, out Point32 ppt);
        [PreserveSig] int GetSpacing(out Point32 ppt);
        [PreserveSig] int GetDefaultSpacing(out Point32 ppt);
        [PreserveSig] int GetAutoArrange();
        [PreserveSig] int SelectItem(int iItemIndex, uint dwFlags);
        [PreserveSig] int SelectAndPositionItems(uint cidl, IntPtr apidl, IntPtr apt, uint dwFlags);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Point32
    {
        public int X;
        public int Y;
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
