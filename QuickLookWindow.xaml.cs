using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media.Imaging;

namespace FileTabs;

/// <summary>
/// 单选快速预览浮层。只覆盖最常见的图片与纯文本；其余类型显示文件信息，
/// 不试图接管系统预览处理器——那套注册/COM 生命周期比这个浮层的价值大得多。
/// </summary>
public partial class QuickLookWindow : Window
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
    private const int MaxTextBytes = 256 * 1024;
    private const int MaxReadBytes = MaxTextBytes * 8;

    public QuickLookWindow(string path)
    {
        InitializeComponent();
        var workArea = SystemParameters.WorkArea;
        Width = Math.Min(960, workArea.Width * 0.9);
        Height = Math.Min(680, workArea.Height * 0.9);
        try
        {
            LoadPreview(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException
            or ArgumentException or NotSupportedException or FormatException
            or System.Runtime.InteropServices.COMException or OutOfMemoryException)
        {
            // 预览失败不能把主窗口一起带走；给出可读的兜底即可。
            // 巨幅压缩图的位图解码会抛 OOM，必须在这里拦下，否则会冒泡到
            // 全局未处理异常处理器触发崩溃恢复对话框。
            ShowFallback($"无法预览此文件：{ex.Message}");
        }
    }

    private void LoadPreview(string path)
    {
        if (Directory.Exists(path))
        {
            FileNameText.Text = Path.GetFileName(path.TrimEnd(
                Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
            if (string.IsNullOrEmpty(FileNameText.Text)) FileNameText.Text = path;
            FileInfoText.Text = "文件夹";
            ShowFallback("文件夹暂不预览");
            return;
        }

        var info = new FileInfo(path);
        FileNameText.Text = info.Name;
        var type = info.Extension.TrimStart('.').ToUpperInvariant();
        FileInfoText.Text = string.IsNullOrEmpty(type)
            ? $"{FormatSize(info.Length)}  ·  {info.LastWriteTime:yyyy-MM-dd HH:mm}"
            : $"{FormatSize(info.Length)}  ·  {info.LastWriteTime:yyyy-MM-dd HH:mm}  ·  {type}";

        if (TryShowImage(path)) return;
        if (TryShowText(path)) return;
        ShowFallback("此类型暂不支持快速预览");
    }

    private bool TryShowImage(string path)
    {
        if (!ImageExtensions.Contains(Path.GetExtension(path))) return false;
        try
        {
            using var stream = File.OpenRead(path);
            var bitmap = new BitmapImage();
            bitmap.BeginInit();
            bitmap.CacheOption = BitmapCacheOption.OnLoad;
            bitmap.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
            bitmap.StreamSource = stream;
            // 大图限制解码宽度，避免一张 8000px 的图把内存吃满；小图不设，
            // 否则 WPF 会把 32px 图标放大到 1600px 再显示。
            if (new FileInfo(path).Length > 4 * 1024 * 1024)
            {
                bitmap.DecodePixelWidth = 1600;
            }
            bitmap.EndInit();
            bitmap.Freeze();
            PreviewImage.Source = bitmap;
            PreviewImage.Visibility = Visibility.Visible;
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException
            or NotSupportedException or ArgumentException or InvalidOperationException
            or FormatException or System.Runtime.InteropServices.COMException
            or OutOfMemoryException)
        {
            ShowFallback($"无法读取图片：{ex.Message}");
            return true;
        }
    }

    private bool TryShowText(string path)
    {
        if (!TextExtensions.Contains(Path.GetExtension(path))) return false;
        try
        {
            var info = new FileInfo(path);
            if (info.Length == 0)
            {
                ShowFallback("空文件");
                return true;
            }
            if (info.Length > MaxReadBytes)
            {
                ShowFallback("文件太大，暂不预览");
                return true;
            }

            var bytes = File.ReadAllBytes(path);
            // NUL 字节是二进制文件最稳的判据；UTF-16 文本本身也含 NUL，
            // 所以带 UTF-16 BOM 的文件跳过这一步。
            var hasUtf16Bom = bytes.Length >= 2
                && ((bytes[0] == 0xFF && bytes[1] == 0xFE)
                    || (bytes[0] == 0xFE && bytes[1] == 0xFF));
            if (!hasUtf16Bom && Array.IndexOf(bytes, (byte)0) >= 0)
            {
                ShowFallback("二进制文件，暂无预览");
                return true;
            }

            var text = DecodeText(bytes);
            PreviewText.Text = text.Length > MaxTextBytes
                ? text[..MaxTextBytes] + Environment.NewLine + "…"
                : text;
            PreviewText.Visibility = Visibility.Visible;
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException
            or NotSupportedException or ArgumentException)
        {
            ShowFallback($"无法读取文件：{ex.Message}");
            return true;
        }
    }

    private static string DecodeText(byte[] bytes)
    {
        if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF)
            return Encoding.UTF8.GetString(bytes, 3, bytes.Length - 3);
        if (bytes.Length >= 2 && bytes[0] == 0xFF && bytes[1] == 0xFE)
            return Encoding.Unicode.GetString(bytes, 2, bytes.Length - 2);
        if (bytes.Length >= 2 && bytes[0] == 0xFE && bytes[1] == 0xFF)
            return Encoding.BigEndianUnicode.GetString(bytes, 2, bytes.Length - 2);
        return Encoding.UTF8.GetString(bytes);
    }

    private void ShowFallback(string message)
    {
        FallbackText.Text = message;
        FallbackPanel.Visibility = Visibility.Visible;
    }

    private static string FormatSize(long bytes)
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

    private void Window_PreviewKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key == Key.Escape
            || (e.Key == Key.Q && Keyboard.Modifiers == ModifierKeys.Control))
        {
            Close();
            e.Handled = true;
        }
    }

    private void CloseButton_Click(object sender, RoutedEventArgs e) => Close();
}
