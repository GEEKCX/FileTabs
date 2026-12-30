using System.IO;
using System.Runtime.InteropServices;

namespace FileTabs;

/// <summary>
/// 把可能卡住 UI 的路径探测放到后台。UNC 与未就绪盘符上的
/// Directory.Exists / File.Exists / DriveInfo 都可能等到网络超时。
/// </summary>
internal static class BackgroundPathProbe
{
    public static bool IsUncPath(string? path)
        => !string.IsNullOrWhiteSpace(path)
           && (path.StartsWith(@"\\", StringComparison.Ordinal)
               || path.StartsWith("//", StringComparison.Ordinal));

    public static Task<bool> PathExistsAsync(string path)
        => Task.Run(() =>
        {
            try
            {
                return Directory.Exists(path) || File.Exists(path);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException
                or ArgumentException or NotSupportedException)
            {
                return false;
            }
        });

    public static Task<bool> DirectoryExistsAsync(string path)
        => Task.Run(() =>
        {
            try
            {
                return Directory.Exists(path);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException
                or ArgumentException or NotSupportedException)
            {
                return false;
            }
        });

    public static Task<IReadOnlyList<DriveSnapshot>> GetReadyDrivesAsync()
        => Task.Run(() =>
        {
            var drives = new List<DriveSnapshot>();
            try
            {
                foreach (var drive in DriveInfo.GetDrives())
                {
                    try
                    {
                        if (!drive.IsReady) continue;
                        drives.Add(new DriveSnapshot(
                            drive.Name,
                            drive.RootDirectory.FullName,
                            drive.VolumeLabel));
                    }
                    catch (Exception)
                    {
                        // 光驱/网络盘可能随时不可用，跳过这一项。
                    }
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // 盘符枚举失败时返回已经收集到的项。
            }

            return (IReadOnlyList<DriveSnapshot>)drives;
        });

    /// <summary>桌面、下载、文档等常用文件夹的实际位置。</summary>
    public static Task<IReadOnlyList<FavoriteMenuTarget>> GetKnownFoldersAsync()
        => Task.Run(() =>
        {
            try
            {
                return FavoriteMenuLogic.BuildKnownFolderEntries(
                    folder => Environment.GetFolderPath(folder), DownloadsPath(), Directory.Exists);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException
                or ArgumentException or System.Security.SecurityException)
            {
                return (IReadOnlyList<FavoriteMenuTarget>)[];
            }
        });

    /// <summary>下载目录可以被用户移到别的盘，.NET 的 SpecialFolder 里也没有它。</summary>
    internal static string? DownloadsPath()
    {
        var id = new Guid("374DE290-123F-4565-9164-39C4925E467B");
        const uint DontVerify = 0x4000;
        var result = SHGetKnownFolderPath(in id, DontVerify, IntPtr.Zero, out var buffer);
        try
        {
            return result == 0 ? Marshal.PtrToStringUni(buffer) : null;
        }
        finally
        {
            Marshal.FreeCoTaskMem(buffer);
        }
    }

    [DllImport("shell32.dll")]
    private static extern int SHGetKnownFolderPath(in Guid id, uint flags, IntPtr token, out IntPtr path);
}

internal readonly record struct DriveSnapshot(string Name, string RootPath, string VolumeLabel);
