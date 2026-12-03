using System.IO;

namespace FileTabs;

/// <summary>
/// OneDrive 按需文件（Files On-Demand）的云端占位判定。
/// 占位文件本身在本地没有内容，读取它会让同步引擎现场下载整份文件：
/// 快速预览一张"云上"的 4 GB 视频缩略图就会触发 4 GB 下载，遍历目录
/// 时把占位目录里的内容全拉下来同样是灾难。Windows 用三个文件属性
/// 标记这类条目（数值来自 Win32 FILE_ATTRIBUTE_*，FileAttributes 枚举
/// 没有逐个公开这些名字，所以这里按位常量判断）：
/// - FILE_ATTRIBUTE_OFFLINE            0x1000   旧式 Offline 标记；
/// - FILE_ATTRIBUTE_RECALL_ON_OPEN     0x40000  打开即召回（文件/目录）；
/// - FILE_ATTRIBUTE_RECALL_ON_DATA_ACCESS 0x400000 访问数据即召回。
/// 只要命中任意一位就是云端占位，读它的内容可能触发下载。
/// </summary>
public static class CloudFileGuard
{
    /// <summary>FILE_ATTRIBUTE_OFFLINE (0x1000)。</summary>
    public const int OfflineAttribute = 0x1000;

    /// <summary>FILE_ATTRIBUTE_RECALL_ON_OPEN (0x40000)。</summary>
    public const int RecallOnOpenAttribute = 0x40000;

    /// <summary>FILE_ATTRIBUTE_RECALL_ON_DATA_ACCESS (0x400000)。</summary>
    public const int RecallOnDataAccessAttribute = 0x400000;

    /// <summary>三位任一位命中即视为云端占位。</summary>
    public const int PlaceholderMask =
        OfflineAttribute | RecallOnOpenAttribute | RecallOnDataAccessAttribute;

    /// <summary>按 Win32 属性位判定（FileAttributes 没有公开全部位）。</summary>
    public static bool IsCloudPlaceholder(int attributes)
        => (attributes & PlaceholderMask) != 0;

    /// <summary>
    /// 枚举回调里的判定：FileSystemEntry.Attributes 直接给出 FileAttributes，
    /// 按位比较不需要再打开条目（打开才会触发召回）。
    /// </summary>
    public static bool IsCloudPlaceholder(FileAttributes attributes)
        => IsCloudPlaceholder((int)attributes);

    /// <summary>
    /// 按路径判定。取属性不读内容，不会触发下载；路径不存在或无权
    /// 访问时返回 false，让调用方按普通文件继续处理（随后的读取失败
    /// 会走各自的错误分支）。
    /// </summary>
    public static bool IsCloudPlaceholder(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return false;
        try
        {
            return IsCloudPlaceholder(File.GetAttributes(path));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException
            or ArgumentException or NotSupportedException
            or System.ComponentModel.Win32Exception)
        {
            return false;
        }
    }
}
