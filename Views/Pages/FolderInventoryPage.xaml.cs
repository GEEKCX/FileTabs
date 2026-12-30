using System.IO;
using System.Windows;
using System.Windows.Controls;
// WinForms 与 WPF 都定义 UserControl，显式指定 WPF 版本。
using UserControl = System.Windows.Controls.UserControl;

namespace FileTabs;

/// <summary>
/// 目录清单页面：把当前目录（可选递归）导出成 CSV / Markdown / JSON。
/// 扫描与写文件都在后台线程，页面只负责选项、进度和取消。
/// </summary>
public partial class FolderInventoryPage : UserControl, IExtensionPage
{
    private const int PreviewLimit = 1000;

    private readonly IExtensionHost _owner;
    private CancellationTokenSource? _cancellation;
    private bool _isBusy;
    // 当前标签不是普通目录时，允许在窗口内另选一个目录再导出。
    private string? _root;

    public FolderInventoryPage(IExtensionHost owner)
    {
        _owner = owner;
        InitializeComponent();

        _root = owner.Context.CurrentFolder;
        FormatCombo.SelectedIndex = owner.GetOption("format", 0, 0, 2);
        RecursiveCheck.IsChecked = owner.GetOption("recursive", true);
        IncludeFoldersCheck.IsChecked = owner.GetOption("folders", true);
        IncludeFilesCheck.IsChecked = owner.GetOption("files", true);
        IncludeHiddenCheck.IsChecked = owner.GetOption("hidden", false);
        UpdateFolderState();

        // 关掉扩展中心时停止后台扫描，避免窗口已关闭还继续扫盘。
        owner.Closed += (_, _) => _cancellation?.Cancel();
    }

    public bool CanChooseFolder => true;

    public void ApplyContext(ExtensionsContext context) => SetRoot(context.CurrentFolder);

    public void ExecutePrimary()
    {
        if (ExportButton.IsEnabled) Export_Click(this, new RoutedEventArgs());
    }

    public bool HandleEscape()
    {
        if (!_isBusy) return false;
        Cancel_Click(this, new RoutedEventArgs());
        return true;
    }

    public void SaveOptions()
    {
        _owner.SetOption("format", FormatCombo.SelectedIndex);
        _owner.SetOption("recursive", RecursiveCheck.IsChecked == true);
        _owner.SetOption("folders", IncludeFoldersCheck.IsChecked == true);
        _owner.SetOption("files", IncludeFilesCheck.IsChecked == true);
        _owner.SetOption("hidden", IncludeHiddenCheck.IsChecked == true);
    }

    private void UpdateFolderState()
    {
        _owner.SetTarget(_root);
        ExportButton.IsEnabled = _root is not null && !_isBusy;
        FolderText.Text = "当前标签不在普通目录中，点右上角的“更改”选择要导出的目录。";
        FolderText.Visibility = _root is null ? Visibility.Visible : Visibility.Collapsed;
    }

    private void SetRoot(string? root)
    {
        // 换目录时放弃旧目录的导出，结果不会落到新目录名下。
        _cancellation?.Cancel();
        _root = root;
        PreviewList.ItemsSource = null;
        ScanStatusText.Text = "";
        _owner.ClearFeedback();
        UpdateFolderState();
    }

    public void ChooseFolder()
    {
        using var dialog = new System.Windows.Forms.FolderBrowserDialog
        {
            ShowNewFolderButton = false,
            UseDescriptionForTitle = true,
            Description = "选择要导出清单的目录",
        };
        if (_root is { } current && Directory.Exists(current)) dialog.SelectedPath = current;
        if (dialog.ShowDialog() != System.Windows.Forms.DialogResult.OK) return;

        SetRoot(dialog.SelectedPath);
    }

    private async void Export_Click(object sender, RoutedEventArgs e)
    {
        if (_isBusy || _root is not { } root) return;

        var format = SelectedFormat();
        var extension = format switch
        {
            InventoryFormat.Markdown => "md",
            InventoryFormat.Json => "json",
            _ => "csv",
        };
        var dialog = new Microsoft.Win32.SaveFileDialog
        {
            Title = "导出目录清单",
            Filter = format switch
            {
                InventoryFormat.Markdown => "Markdown 文件 (*.md)|*.md",
                InventoryFormat.Json => "JSON 文件 (*.json)|*.json",
                _ => "CSV 文件 (*.csv)|*.csv",
            },
            DefaultExt = extension,
            AddExtension = true,
            FileName = DefaultFileName(root, extension),
        };
        if (dialog.ShowDialog(_owner.OwnerWindow) != true) return;

        var options = new InventoryOptions(
            Recursive: RecursiveCheck.IsChecked == true,
            IncludeFiles: IncludeFilesCheck.IsChecked == true,
            IncludeFolders: IncludeFoldersCheck.IsChecked == true,
            IncludeHidden: IncludeHiddenCheck.IsChecked == true);

        await RunExportAsync(root, dialog.FileName, options, format);
    }

    private async Task RunExportAsync(
        string root, string destinationPath, InventoryOptions options, InventoryFormat format)
    {
        var cancellation = _cancellation = new CancellationTokenSource();
        var token = cancellation.Token;
        _owner.ClearFeedback();
        SetBusy(true);

        try
        {
            var progress = new Progress<int>(scanned =>
            {
                if (_isBusy && !token.IsCancellationRequested) ScanStatusText.Text = $"已扫描 {scanned:N0} 项…";
            });

            var result = await Task.Run(() =>
            {
                var scan = FolderInventoryService.Scan(root, options, token, progress);
                var text = FolderInventoryService.Format(scan, format);
                token.ThrowIfCancellationRequested();
                File.WriteAllText(destinationPath, text,
                    FolderInventoryService.GetEncoding(format));
                return scan;
            }, token);

            _owner.RequestRefresh(ExtensionContextLogic.ParentsOf([destinationPath]));
            if (root != _root) return;
            ShowPreview(result);
            _owner.ShowFeedback($"已导出到 {Path.GetFileName(destinationPath)}",
                ExtensionFeedbackKind.Success, "定位", () => _owner.RequestReveal(destinationPath));
            ScanStatusText.Text =
                $"已导出 {result.FileCount:N0} 个文件、{result.FolderCount:N0} 个文件夹，" +
                $"共 {FolderInventoryService.FormatSize(result.TotalSize)}" +
                (result.SkippedCount > 0 ? $"，跳过 {result.SkippedCount:N0} 项" : "") +
                (result.Entries.Count > PreviewLimit
                    ? $"；预览仅显示前 {PreviewLimit:N0} 项"
                    : "") + "。";
        }
        catch (OperationCanceledException)
        {
            if (root == _root) ScanStatusText.Text = "已取消扫描，未写入文件。";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException
            or ArgumentException)
        {
            ScanStatusText.Text = "";
            _owner.ShowFeedback($"导出失败：{ex.Message}", ExtensionFeedbackKind.Error);
        }
        finally
        {
            cancellation.Dispose();
            _cancellation = null;
            SetBusy(false);
        }
    }

    private void ShowPreview(InventoryScanResult result)
    {
        var rows = result.Entries
            .Take(PreviewLimit)
            .Select(entry => new PreviewRow(
                entry.RelativePath,
                entry.IsDirectory ? "—" : FolderInventoryService.FormatSize(entry.Size),
                entry.ModifiedAt == DateTime.MinValue
                    ? ""
                    : entry.ModifiedAt.ToString("yyyy-MM-dd HH:mm")))
            .ToList();
        PreviewList.ItemsSource = rows;
    }

    private void Cancel_Click(object sender, RoutedEventArgs e)
    {
        _cancellation?.Cancel();
        ScanStatusText.Text = "正在取消…";
    }

    private void SetBusy(bool busy)
    {
        _isBusy = busy;
        ExportButton.IsEnabled = !busy && _root is not null;
        CancelButton.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
        ScanProgress.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
        FormatCombo.IsEnabled = !busy;
        RecursiveCheck.IsEnabled = !busy;
        IncludeFoldersCheck.IsEnabled = !busy;
        IncludeFilesCheck.IsEnabled = !busy;
        IncludeHiddenCheck.IsEnabled = !busy;
        if (busy)
        {
            PreviewList.ItemsSource = null;
            ScanStatusText.Text = "准备扫描…";
        }
    }

    private InventoryFormat SelectedFormat()
    {
        if (FormatCombo.SelectedItem is ComboBoxItem { Tag: string tag })
        {
            return tag switch
            {
                "md" => InventoryFormat.Markdown,
                "json" => InventoryFormat.Json,
                _ => InventoryFormat.Csv,
            };
        }
        return InventoryFormat.Csv;
    }

    private static string DefaultFileName(string root, string extension)
    {
        var trimmed = root.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var folderName = Path.GetFileName(trimmed);
        if (string.IsNullOrWhiteSpace(folderName)) folderName = "目录";
        var invalid = Path.GetInvalidFileNameChars();
        folderName = string.Concat(folderName.Where(character => !invalid.Contains(character)));
        if (string.IsNullOrWhiteSpace(folderName)) folderName = "目录";
        return $"清单-{folderName}-{DateTime.Now:yyyyMMdd-HHmm}.{extension}";
    }

    private sealed record PreviewRow(string Path, string SizeText, string ModifiedText);
}
