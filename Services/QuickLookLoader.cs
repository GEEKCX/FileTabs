using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Media.Imaging;

namespace FileTabs;

public enum QuickLookContentKind
{
    Image,
    Text,
    Fallback,
}

/// <summary>预览结果：窗口只负责把文件名/说明/内容贴到 UI 上。</summary>
public sealed record QuickLookContent(
    QuickLookContentKind Kind,
    string FileName,
    string InfoText,
    BitmapImage? Image = null,
    string? Text = null,
    string? Message = null);

/// <summary>
/// 快速预览的读取与解码，完全不依赖窗口：目录/文件检查、OneDrive 云端
/// 占位跳过、流式读取、BitmapImage 冻结解码与 UTF-16 BOM 文本解码都在
/// 后台 Task.Run 里完成。窗口先显示加载态，拿到结果再贴内容；关闭窗口
/// 取消 token，后台读取立即退出，不再往已关闭的窗口回写。
///
/// 预览是“顺手看一眼”，任何 IO/格式/OOM 异常都转成可读的 Fallback，
/// 绝不让 OutOfMemoryException 冒泡到全局未处理异常处理器弹崩溃恢复框。
/// 只有 OperationCanceledException 会向上抛（窗口静默忽略）。
/// </summary>
public static class QuickLookLoader
{
    private static readonly HashSet<string> ImageExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".png", ".jpg", ".jpeg", ".jfif", ".gif", ".bmp", ".webp", ".tif", ".tiff", ".ico",
    };

    private static readonly HashSet<string> TextExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".txt", ".md", ".markdown", ".json", ".xml", ".yml", ".yaml", ".ini", ".log",
        ".csv", ".tsv", ".cs", ".xaml", ".py", ".js", ".ts", ".tsx", ".jsx", ".html",
        ".htm", ".css", ".scss", ".sql", ".ps1", ".bat", ".cmd", ".sh", ".toml",
        ".config", ".editorconfig", ".gitignore", ".props", ".targets", ".sln", ".csproj",
    };

    // 超过这个量的文本只读前 256 KB；再大的文件多半是日志/数据，预览价值低。
    internal const int MaxTextBytes = 256 * 1024;
    internal const int MaxReadBytes = MaxTextBytes * 8;
    private const int ChunkBytes = 64 * 1024;

    public static async Task<QuickLookContent> LoadAsync(
        string path, CancellationToken cancellationToken)
    {
        // async 包装让“已取消”也以 Task 形式返回，不会在调用点同步抛出。
        cancellationToken.ThrowIfCancellationRequested();
        return await Task.Run(() => Load(path, cancellationToken), cancellationToken)
            .ConfigureAwait(false);
    }

    private static QuickLookContent Load(string path, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (string.IsNullOrWhiteSpace(path))
        {
            return Fallback(string.Empty, "文件", "路径为空，无法预览。");
        }

        if (Directory.Exists(path))
        {
            var folderName = Path.GetFileName(path.TrimEnd(
                Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
            if (string.IsNullOrEmpty(folderName)) folderName = path;
            return Fallback(folderName, "文件夹", "文件夹暂不预览");
        }

        // OneDrive 按需文件的占位：本地没有内容，读它会让同步引擎现场
        // 下载整份文件。快速预览绝不能因此触发一个几 GB 的下载。
        if (CloudFileGuard.IsCloudPlaceholder(path))
        {
            return Fallback(
                Path.GetFileName(path),
                "OneDrive 云端文件（未下载到本地）",
                "云端占位文件，快速预览不会触发自动下载。");
        }

        FileInfo info;
        try
        {
            info = new FileInfo(path);
        }
        catch (Exception ex) when (IsPreviewException(ex))
        {
            return Fallback(Path.GetFileName(path), "文件", "无法预览此文件：" + ex.Message);
        }

        if (!info.Exists)
        {
            return Fallback(
                Path.GetFileName(path), "文件", "文件不存在或已被移动。");
        }

        var fileName = info.Name;
        var infoText = BuildInfoText(info);
        var extension = info.Extension;

        if (ImageExtensions.Contains(extension))
        {
            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                var image = DecodeImage(path, info.Length, cancellationToken);
                cancellationToken.ThrowIfCancellationRequested();
                return new QuickLookContent(
                    QuickLookContentKind.Image, fileName, infoText, Image: image);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (OutOfMemoryException)
            {
                return Fallback(fileName, infoText, "内存不足，无法预览此图片。");
            }
            catch (Exception ex) when (IsPreviewException(ex))
            {
                return Fallback(fileName, infoText, "无法读取图片：" + ex.Message);
            }
        }

        if (TextExtensions.Contains(extension))
        {
            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (info.Length == 0)
                {
                    return Fallback(fileName, infoText, "空文件");
                }
                if (info.Length > MaxReadBytes)
                {
                    return Fallback(fileName, infoText, "文件太大，暂不预览");
                }

                var bytes = ReadPrefix(path, (int)info.Length, cancellationToken);
                cancellationToken.ThrowIfCancellationRequested();

                // NUL 字节是二进制文件最稳的判据；UTF-16 文本本身也含 NUL，
                // 所以带 UTF-16 BOM 的文件跳过这一步。
                if (!HasUtf16Bom(bytes) && Array.IndexOf(bytes, (byte)0) >= 0)
                {
                    return Fallback(fileName, infoText, "二进制文件，暂无预览");
                }

                var text = DecodeText(bytes);
                if (text.Length > MaxTextBytes)
                {
                    text = text[..MaxTextBytes] + Environment.NewLine + "…";
                }
                return new QuickLookContent(
                    QuickLookContentKind.Text, fileName, infoText, Text: text);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (OutOfMemoryException)
            {
                return Fallback(fileName, infoText, "内存不足，无法预览此文件。");
            }
            catch (Exception ex) when (IsPreviewException(ex))
            {
                return Fallback(fileName, infoText, "无法读取文件：" + ex.Message);
            }
        }

        return Fallback(fileName, infoText, "此类型暂不支持快速预览");
    }

    private static BitmapImage DecodeImage(
        string path, long length, CancellationToken cancellationToken)
    {
        using var stream = new FileStream(
            path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete,
            ChunkBytes, FileOptions.SequentialScan);
        var bitmap = new BitmapImage();
        bitmap.BeginInit();
        bitmap.CacheOption = BitmapCacheOption.OnLoad;
        bitmap.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
        bitmap.StreamSource = stream;
        // 大图限制解码宽度，避免一张 8000px 的图把内存吃满；小图不设，
        // 否则 WPF 会把 32px 图标放大到 1600px 再显示。
        if (length > 4 * 1024 * 1024)
        {
            bitmap.DecodePixelWidth = 1600;
        }
        bitmap.EndInit();
        cancellationToken.ThrowIfCancellationRequested();
        // 冻结后可以安全地从后台线程交给 UI 线程。
        bitmap.Freeze();
        return bitmap;
    }

    private static byte[] ReadPrefix(
        string path, int expectedLength, CancellationToken cancellationToken)
    {
        var bytes = new byte[expectedLength];
        using var stream = new FileStream(
            path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete,
            ChunkBytes, FileOptions.SequentialScan);
        var offset = 0;
        while (offset < bytes.Length)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var read = stream.Read(bytes, offset, Math.Min(ChunkBytes, bytes.Length - offset));
            if (read <= 0) break;
            offset += read;
        }
        if (offset < bytes.Length)
        {
            Array.Resize(ref bytes, offset);
        }
        return bytes;
    }

    private static string BuildInfoText(FileInfo info)
    {
        var type = info.Extension.TrimStart('.').ToUpperInvariant();
        var modified = info.LastWriteTime.ToString("yyyy-MM-dd HH:mm");
        return string.IsNullOrEmpty(type)
            ? $"{FormatSize(info.Length)}  ·  {modified}"
            : $"{FormatSize(info.Length)}  ·  {modified}  ·  {type}";
    }

    internal static string FormatSize(long bytes)
    {
        string[] units = ["B", "KB", "MB", "GB", "TB"];
        double value = bytes;
        var unit = 0;
        while (value >= 1024 && unit < units.Length - 1)
        {
            value /= 1024;
            unit++;
        }
        return unit == 0 ? $"{bytes} B" : $"{value:0.#} {units[unit]}";
    }

    private static bool HasUtf16Bom(ReadOnlySpan<byte> bytes)
        => bytes.Length >= 2
            && ((bytes[0] == 0xFF && bytes[1] == 0xFE)
                || (bytes[0] == 0xFE && bytes[1] == 0xFF));

    internal static string DecodeText(byte[] bytes)
    {
        if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF)
            return Encoding.UTF8.GetString(bytes, 3, bytes.Length - 3);
        if (bytes.Length >= 2 && bytes[0] == 0xFF && bytes[1] == 0xFE)
            return Encoding.Unicode.GetString(bytes, 2, bytes.Length - 2);
        if (bytes.Length >= 2 && bytes[0] == 0xFE && bytes[1] == 0xFF)
            return Encoding.BigEndianUnicode.GetString(bytes, 2, bytes.Length - 2);
        return Encoding.UTF8.GetString(bytes);
    }

    private static QuickLookContent Fallback(
        string fileName, string infoText, string message)
        => new(QuickLookContentKind.Fallback, fileName, infoText, Message: message);

    private static bool IsPreviewException(Exception ex)
        => ex is IOException
            or UnauthorizedAccessException
            or ArgumentException
            or NotSupportedException
            or FormatException
            or InvalidOperationException
            or System.Runtime.InteropServices.COMException
            or System.Security.SecurityException;
}
