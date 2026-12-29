using System.IO;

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
}

internal readonly record struct DriveSnapshot(string Name, string RootPath, string VolumeLabel);
