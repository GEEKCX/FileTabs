using System.Runtime.InteropServices;
using Accessibility;

namespace FileTabs;

/// <summary>
/// 判断屏幕坐标是否落在原生 shell 文件列表的空白处。
/// 现代 Windows 的 shell 视图没有实现 IFolderView::GetItemPosition
/// （实测返回 E_NOTIMPL），GetSpacing 也不可用，所以改用 MSAA 命中测试：
/// AccessibleObjectFromPoint 返回该点下的可访问对象，收集它到根的 role 链，
/// 交给 FavoriteMenuLogic.IsBlankHit 判断。
/// 调用方必须在 UI 线程执行（AccessibleObjectFromPoint 走窗口所属线程）。
/// </summary>
internal static class ShellPointHitTest
{
    private const int MaxAncestorDepth = 12;
    private const int ChildIdSelf = 0;

    /// <summary>
    /// 用文件列表 HWND 的客户区坐标做判定。返回 false 表示查询失败（例如
    /// HWND 已销毁或 MSAA 不可用），调用方应按「非空白」处理。
    /// </summary>
    public static bool TryIsBlankArea(IntPtr listHwnd, int clientX, int clientY, out bool isBlank)
    {
        isBlank = false;
        if (listHwnd == IntPtr.Zero || !IsWindow(listHwnd)) return false;
        var point = new NativePoint { X = clientX, Y = clientY };
        if (!ClientToScreen(listHwnd, ref point)) return false;
        return TryIsBlankAreaAtScreen(point.X, point.Y, out isBlank);
    }

    internal static bool TryIsBlankAreaAtScreen(int screenX, int screenY, out bool isBlank)
    {
        isBlank = false;
        var point = new NativePoint { X = screenX, Y = screenY };
        // pvarChild 不转换：Marshal.GetObjectForNativeVariant 在 .NET 10 上会
        // 触发 Fatal CLR error；我们只关心对象本身的 role 链，忽略它即可。
        if (AccessibleObjectFromPoint(point, out var accObject, out _) != 0 || accObject is null)
        {
            return false;
        }

        var roles = new List<int>(8);
        var comObjects = new List<object>(MaxAncestorDepth + 1);
        object? current = accObject;
        try
        {
            for (var depth = 0; depth < MaxAncestorDepth && current is not null; depth++)
            {
                comObjects.Add(current);
                if (current is not IAccessible node)
                {
                    current = null;
                    break;
                }
                int role;
                try
                {
                    role = Convert.ToInt32(node.get_accRole(ChildIdSelf));
                }
                catch (COMException)
                {
                    break;
                }
                roles.Add(role);
                object? parent = null;
                try
                {
                    parent = node.accParent;
                }
                catch (COMException)
                {
                    parent = null;
                }
                current = parent;
            }
        }
        finally
        {
            if (current is not null && !comObjects.Contains(current)) comObjects.Add(current);
            foreach (var comObject in comObjects)
            {
                try
                {
                    Marshal.FinalReleaseComObject(comObject);
                }
                catch (Exception)
                {
                    // 释放失败不影响判定结果。
                }
            }
        }

        if (roles.Count == 0) return false;
        isBlank = FavoriteMenuLogic.IsBlankHit(roles);
        return true;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativePoint
    {
        public int X;
        public int Y;
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindow(IntPtr hwnd);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ClientToScreen(IntPtr hwnd, ref NativePoint point);

    [DllImport("oleacc.dll")]
    private static extern int AccessibleObjectFromPoint(
        NativePoint point,
        [MarshalAs(UnmanagedType.Interface)] out IAccessible? accessible,
        out IntPtr childVariant);
}
