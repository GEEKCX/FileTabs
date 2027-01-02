using System.Globalization;
using System.IO;
using System.IO.Enumeration;
using System.Runtime.ExceptionServices;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace FileTabs;

public enum InventoryFormat
{
    Csv,
    Markdown,
    Json,
}

public sealed record InventoryOptions(
    bool Recursive,
    bool IncludeFiles,
    bool IncludeFolders,
    bool IncludeHidden);

public sealed record InventoryEntry(
    string RelativePath,
    string Name,
    bool IsDirectory,
    long Size,
    DateTime ModifiedAt,
    DateTime CreatedAt,
    string Extension);

public sealed record InventoryScanResult(
    string Root,
    DateTime ScannedAt,
    IReadOnlyList<InventoryEntry> Entries,
    int FileCount,
    int FolderCount,
    long TotalSize,
    int SkippedCount);

/// <summary>
/// 目录清单的扫描与序列化。扫描不跟随目录联接（reparse point），
/// 无法读取的子目录计入 SkippedCount 后跳过，不让整次导出失败。
/// 扫描用 FileSystemEnumerable/FileSystemEnumerator 直接从 FileSystemEntry
/// 读取属性、大小与时间，并按兄弟目录并行枚举，不再逐项分配 FileSystemInfo。
/// </summary>
public static class FolderInventoryService
{
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);
    private static readonly UTF8Encoding Utf8Bom = new(encoderShouldEmitUTF8Identifier: true);

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private static readonly EnumerationOptions WalkOptions = new()
    {
        RecurseSubdirectories = false,
        IgnoreInaccessible = false,
        // 隐藏/系统条目也要看到：过滤规则由扫描器按 IncludeHidden 决定，
        // 默认的 AttributesToSkip 会把它们提前吞掉。
        AttributesToSkip = 0,
        ReturnSpecialDirectories = false,
        BufferSize = 64 * 1024,
    };

    public static InventoryScanResult Scan(
        string root,
        InventoryOptions options,
        CancellationToken cancellationToken = default,
        IProgress<int>? progress = null)
    {
        // 整个同步扫描都在后台 IO 线程模式下运行；using 配对恢复
        // 线程池线程原来的优先级。
        using var background = BackgroundIoScope.Enter();
        var rootDirectory = new DirectoryInfo(root);
        if (!rootDirectory.Exists)
        {
            throw new DirectoryNotFoundException($"目录不存在：{root}");
        }

        var state = new ScanState(root, options, cancellationToken, progress);
        ParallelDirectoryRunner.Run(
            rootDirectory.FullName,
            (directory, enqueue) => state.ProcessDirectory(directory, enqueue),
            cancellationToken);

        progress?.Report(state.Scanned);
        state.Entries.Sort(static (left, right) =>
        {
            var compare = StringComparer.OrdinalIgnoreCase.Compare(
                left.RelativePath, right.RelativePath);
            return compare != 0
                ? compare
                : StringComparer.Ordinal.Compare(left.RelativePath, right.RelativePath);
        });

        return new InventoryScanResult(
            root, DateTime.Now, state.Entries,
            state.FileCount, state.FolderCount, state.TotalSize, state.SkippedCount);
    }

    private sealed class ScanState(
        string root,
        InventoryOptions options,
        CancellationToken token,
        IProgress<int>? progress)
    {
        private readonly object _gate = new();
        private int _scanned;

        public List<InventoryEntry> Entries { get; } = new();
        public int FileCount { get; private set; }
        public int FolderCount { get; private set; }
        public int SkippedCount { get; private set; }
        public long TotalSize { get; private set; }
        public int Scanned => Volatile.Read(ref _scanned);

        public void ProcessDirectory(string directory, Action<string> enqueue)
        {
            token.ThrowIfCancellationRequested();
            try
            {
                using var reader = new DirectoryReader(
                    directory, root, options, token, enqueue, this);
                while (reader.MoveNext()) { }
                reader.FlushScanned();

                lock (_gate)
                {
                    Entries.AddRange(reader.Entries);
                    FileCount += reader.Files;
                    FolderCount += reader.Folders;
                    TotalSize += reader.Bytes;
                    SkippedCount += reader.Skipped;
                }
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException
                or System.Security.SecurityException)
            {
                lock (_gate) SkippedCount++;
            }
        }

        internal void AddScanned(int delta)
        {
            if (delta <= 0) return;
            var total = Interlocked.Add(ref _scanned, delta);
            var previous = total - delta;
            for (var mark = (previous / 200 + 1) * 200; mark <= total; mark += 200)
            {
                progress?.Report(mark);
                token.ThrowIfCancellationRequested();
            }
        }
    }

    /// <summary>
    /// 直接遍历一个目录：ShouldIncludeEntry 回调里完成属性过滤、计数与子目录入队，
    /// 不构造任何 FileInfo/DirectoryInfo。
    /// </summary>
    private sealed class DirectoryReader(
        string directory,
        string root,
        InventoryOptions options,
        CancellationToken token,
        Action<string> enqueue,
        ScanState state)
        : FileSystemEnumerator<bool>(directory, WalkOptions)
    {
        private int _seen;
        private int _pendingScanned;

        public List<InventoryEntry> Entries { get; } = new();
        public int Files { get; private set; }
        public int Folders { get; private set; }
        public int Skipped { get; private set; }
        public long Bytes { get; private set; }

        public void FlushScanned()
        {
            if (_pendingScanned == 0) return;
            var delta = _pendingScanned;
            _pendingScanned = 0;
            state.AddScanned(delta);
        }

        protected override bool ShouldIncludeEntry(ref FileSystemEntry entry)
        {
            if ((++_seen & 0x1F) == 0) token.ThrowIfCancellationRequested();
            if (++_pendingScanned >= 128)
            {
                var delta = _pendingScanned;
                _pendingScanned = 0;
                state.AddScanned(delta);
            }

            var attributes = entry.Attributes;
            var isReparsePoint = (attributes & FileAttributes.ReparsePoint) != 0;
            if (!options.IncludeHidden &&
                (attributes & (FileAttributes.Hidden | FileAttributes.System)) != 0)
            {
                return false;
            }

            var fullPath = entry.ToFullPath();
            string relativePath;
            try
            {
                relativePath = Path.GetRelativePath(root, fullPath);
            }
            catch (ArgumentException)
            {
                Skipped++;
                return false;
            }

            var name = entry.FileName.ToString();
            if (entry.IsDirectory)
            {
                Folders++;
                if (options.IncludeFolders)
                {
                    Entries.Add(new InventoryEntry(
                        relativePath, name, true, 0,
                        entry.LastWriteTimeUtc.LocalDateTime,
                        entry.CreationTimeUtc.LocalDateTime,
                        ""));
                }

                // 联接/符号链接可以指向父目录，递归进去会无限循环。
                if (options.Recursive && !isReparsePoint)
                {
                    enqueue(fullPath);
                }
            }
            else
            {
                var size = entry.Length;
                Files++;
                Bytes += size;
                if (options.IncludeFiles)
                {
                    Entries.Add(new InventoryEntry(
                        relativePath, name, false, size,
                        entry.LastWriteTimeUtc.LocalDateTime,
                        entry.CreationTimeUtc.LocalDateTime,
                        Path.GetExtension(name)));
                }
            }
            return false;
        }

        protected override bool TransformEntry(ref FileSystemEntry entry) => true;
    }

    public static string Format(InventoryScanResult result, InventoryFormat format)
        => format switch
        {
            InventoryFormat.Csv => ToCsv(result),
            InventoryFormat.Markdown => ToMarkdown(result),
            InventoryFormat.Json => ToJson(result),
            _ => throw new ArgumentOutOfRangeException(nameof(format)),
        };

    public static Encoding GetEncoding(InventoryFormat format)
        // Excel 只在有 BOM 时才能稳定识别 UTF-8 中文。
        => format == InventoryFormat.Csv ? Utf8Bom : Utf8NoBom;

    public static string FormatSize(long bytes)
    {
        if (bytes < 1024) return $"{bytes} B";
        string[] units = ["KB", "MB", "GB", "TB"];
        var value = bytes / 1024d;
        var unit = 0;
        while (value >= 1024 && unit < units.Length - 1)
        {
            value /= 1024;
            unit++;
        }
        return value.ToString("0.#", CultureInfo.InvariantCulture) + " " + units[unit];
    }

    private static string ToCsv(InventoryScanResult result)
    {
        var builder = new StringBuilder();
        builder.AppendLine("相对路径,类型,大小(字节),修改时间,创建时间");
        foreach (var entry in result.Entries)
        {
            builder
                .Append(CsvField(entry.RelativePath)).Append(',')
                .Append(entry.IsDirectory ? "文件夹" : "文件").Append(',')
                .Append(entry.Size.ToString(CultureInfo.InvariantCulture)).Append(',')
                .Append(entry.ModifiedAt.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture)).Append(',')
                .Append(entry.CreatedAt.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture))
                .AppendLine();
        }
        return builder.ToString();
    }

    private static string ToMarkdown(InventoryScanResult result)
    {
        var builder = new StringBuilder();
        builder.AppendLine($"# 目录清单：{Path.GetFileName(result.Root.TrimEnd('\\', '/'))}");
        builder.AppendLine();
        builder.AppendLine($"- 目录：`{result.Root}`");
        builder.AppendLine($"- 生成时间：{result.ScannedAt:yyyy-MM-dd HH:mm:ss}");
        builder.AppendLine(
            $"- 文件 {result.FileCount} 个，文件夹 {result.FolderCount} 个，总计 {FormatSize(result.TotalSize)}");
        if (result.SkippedCount > 0)
        {
            builder.AppendLine($"- 跳过 {result.SkippedCount} 项（无权限或无法读取）");
        }
        builder.AppendLine();
        builder.AppendLine("| 相对路径 | 类型 | 大小 | 修改时间 |");
        builder.AppendLine("|---|---|---:|---|");
        foreach (var entry in result.Entries)
        {
            builder.Append("| ")
                .Append(MarkdownField(entry.RelativePath)).Append(" | ")
                .Append(entry.IsDirectory ? "文件夹" : "文件").Append(" | ")
                .Append(entry.IsDirectory ? "—" : FormatSize(entry.Size)).Append(" | ")
                .Append(entry.ModifiedAt.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture))
                .AppendLine(" |");
        }
        return builder.ToString();
    }

    private static string ToJson(InventoryScanResult result)
    {
        var payload = new
        {
            root = result.Root,
            scannedAt = result.ScannedAt,
            fileCount = result.FileCount,
            folderCount = result.FolderCount,
            totalSize = result.TotalSize,
            skippedCount = result.SkippedCount,
            entries = result.Entries,
        };
        return JsonSerializer.Serialize(payload, JsonOptions);
    }

    private static string CsvField(string value)
        => value.IndexOfAny([',', '"', '\r', '\n']) >= 0
            ? $"\"{value.Replace("\"", "\"\"")}\""
            : value;

    private static string MarkdownField(string value)
        => value.Replace("|", "\\|").Replace("\r", "").Replace("\n", " ");
}

/// <summary>
/// 按目录并行遍历的公共骨架，沿用 FolderSizeCache 的同步工作线程模式：
/// 根目录先在调用线程串行展开，剩余兄弟目录由少量工作线程（每线程用 using
/// 成对进出 BackgroundIoScope，绝不跨 await）并行消费。遇到取消或异常时
/// 所有工作线程停止并等待汇合，再把原始异常抛回调用方。
/// </summary>
internal static class ParallelDirectoryRunner
{
    internal static readonly int MaxWorkers = Math.Clamp(Environment.ProcessorCount, 1, 12);

    internal static void Run<T>(
        T root,
        Action<T, Action<T>> process,
        CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var pending = new Queue<T>();
        var gate = new object();
        var active = 0;
        Exception? failure = null;

        // 根目录串行展开；小目录不必为并行付调度开销。
        process(root, item => { lock (gate) pending.Enqueue(item); });
        token.ThrowIfCancellationRequested();

        int initialCount;
        lock (gate) initialCount = pending.Count;
        if (initialCount == 0) return;

        var workerCount = Math.Min(
            MaxWorkers, initialCount >= 8 ? MaxWorkers : initialCount);
        if (workerCount < 1) workerCount = 1;

        void Worker()
        {
            while (true)
            {
                T item;
                lock (gate)
                {
                    while (pending.Count == 0 && active > 0
                        && failure is null && !token.IsCancellationRequested)
                    {
                        Monitor.Wait(gate);
                    }
                    if (failure is not null || token.IsCancellationRequested
                        || pending.Count == 0)
                    {
                        return;
                    }
                    item = pending.Dequeue();
                    active++;
                }

                try
                {
                    process(item, child =>
                    {
                        lock (gate)
                        {
                            pending.Enqueue(child);
                            Monitor.PulseAll(gate);
                        }
                    });
                }
                catch (Exception ex)
                {
                    lock (gate)
                    {
                        failure ??= ex;
                        Monitor.PulseAll(gate);
                    }
                }
                finally
                {
                    lock (gate)
                    {
                        active--;
                        Monitor.PulseAll(gate);
                    }
                }
            }
        }

        if (workerCount == 1)
        {
            Worker();
        }
        else
        {
            var helpers = new Task[workerCount - 1];
            for (var index = 0; index < helpers.Length; index++)
            {
                helpers[index] = Task.Run(() =>
                {
                    using var background = BackgroundIoScope.Enter();
                    Worker();
                });
            }
            Worker();
            Task.WaitAll(helpers);
        }

        Exception? captured;
        lock (gate) captured = failure;
        if (captured is not null) ExceptionDispatchInfo.Capture(captured).Throw();
        token.ThrowIfCancellationRequested();
    }
}
