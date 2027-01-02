using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace FileTabs;

/// <summary>
/// "--bench" measures the filesystem paths that make FileTabs feel slow.
/// It runs before any WPF object exists and returns without entering the
/// message loop, so blocking on a dedicated thread here is safe and keeps
/// the UI dispatcher out of the numbers.
/// </summary>
internal static class BenchCommand
{
    // Stalls are long-tail events; a mean alone hides them. Five samples is
    // enough to expose p95 without making the bench run for minutes.
    private const int SampleCount = 5;
    // 系统引擎复制上千个小文件可能要好几秒，规模要给硬超时留足余量。
    private const int CopyFiles = 2_000;
    private const int QuickCopyFiles = 500;

    private const int FullEnumFiles = 100_000;
    private const int ReducedEnumFiles = 50_000;
    private const int FolderSizeFolders = 1_000;
    private const int FolderSizeFilesPerFolder = 3;
    private const int CollisionFolders = 200;
    private const int MetadataFiles = 10_000;

    // Quick mode is the default: every dimension is shrunk so that creating
    // the data, measuring, and cleaning up all finish within seconds. --full
    // restores the original large sizes for a thorough run.
    private const int QuickEnumFiles = 10_000;
    private const int QuickMetadataFiles = 5_000;
    private const int QuickFolderSizeFolders = 200;
    private const int QuickCollisionFolders = 100;

    // ---- 新增基准规模 ----
    private const int MoveItems = 2_000;
    private const int QuickMoveItems = 500;
    private const int MoveSamples = 3;

    private const int LargeFileCount = 2;
    private const long LargeFileBytes = 512L << 20;
    private const long QuickLargeFileBytes = 64L << 20;
    private const int CopyLargeFastSamples = 2;
    private const int CopyLargeShellSamples = 1;

    private const int HddCopyFiles = 500;
    private const int HddFileBytes = 4096;
    private const int HddCopySamples = 3;
    private const int HddCopyFilesPerFolder = 100;

    private const int CleanupFiles = 10_000;
    private const int QuickCleanupFiles = 2_000;
    private const int CleanupTopFolders = 10;
    private const int CleanupSubFolders = 10;
    private const int CleanupSamples = 3;

    private const int RecycleSamples = 3;

    // 目标盘至少留 2 GB，低于这个值直接报错退出，避免把磁盘写满。
    private const long MinTargetFreeBytes = 2L * 1024 * 1024 * 1024;

    // Hard stop so a slow drive can never leave the bench hanging indefinitely.
    // The actual data creation is the slow part, and it polls the token, so the
    // timeout keeps the whole process bounded even on pathological hardware.
    private static readonly TimeSpan FullHardTimeout = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan QuickHardTimeout = TimeSpan.FromMinutes(2);
    private static readonly TimeSpan HddHardTimeout = TimeSpan.FromMinutes(10);

    internal sealed record BenchOptions(
        string Suite, bool WantJson, string? JsonPath, string? OutPath, string? Directory);

    public static int Run(string[] args)
    {
        EnsureConsole();

        if (!TryParseArguments(args, out var options, out var parseError))
        {
            WriteError(parseError!);
            return 2;
        }

        var mode = options.Suite;
        var hardTimeout = mode switch
        {
            "full" => FullHardTimeout,
            "hdd" => HddHardTimeout,
            _ => QuickHardTimeout,
        };

        string runRoot;
        string? explicitDir = null;
        if (options.Directory is not null)
        {
            if (!TryResolveTargetDirectory(options.Directory, out var fullBase, out var dirError))
            {
                WriteError(dirError!);
                return 1;
            }
            try
            {
                PrepareTargetDirectory(fullBase);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException
                or ArgumentException or NotSupportedException
                or System.Security.SecurityException)
            {
                WriteError($"目标目录不可写：{fullBase}（{ex.Message}）");
                return 1;
            }
            explicitDir = fullBase;
            runRoot = Path.Combine(fullBase, $"filetabs-bench-{Guid.NewGuid():N}");
        }
        else
        {
            runRoot = Path.Combine(
                Path.GetTempPath(), $"filetabs-bench-{Guid.NewGuid():N}");
        }

        List<BenchResult> results;
        try
        {
            Directory.CreateDirectory(runRoot);
            // The hard timeout is a guarantee, not a race: on cancellation the
            // token makes data creation bail out, the finally below cleans the
            // temp dir, and we return non-zero instead of hanging.
            using var cts = new CancellationTokenSource(hardTimeout);
            results = Task.Run(() => MeasureAll(runRoot, mode, cts.Token))
                .GetAwaiter().GetResult();
        }
        catch (OperationCanceledException)
        {
            WriteError($"基准测试超过硬超时（{hardTimeout.TotalSeconds:F0}s），已中止");
            return 1;
        }
        catch (AggregateException ex) when (
            ex.InnerException is OperationCanceledException)
        {
            WriteError($"基准测试超过硬超时（{hardTimeout.TotalSeconds:F0}s），已中止");
            return 1;
        }
        catch (Exception ex)
        {
            WriteError($"基准测试失败：{ex}");
            return 1;
        }
        finally
        {
            TryDelete(runRoot);
            if (explicitDir is not null) TryDeleteEmptyDir(explicitDir);
        }

        var report = new BenchReport(
            ProductVersion(), RuntimeLabel(), DateTimeOffset.Now, mode, results);
        var jsonText = report.ToJson();
        var text = options.WantJson ? jsonText : report.ToText();

        var writeFailed = false;
        if (options.JsonPath is not null && !TryWriteOutput(options.JsonPath, jsonText))
        {
            writeFailed = true;
        }
        if (options.OutPath is not null && !TryWriteOutput(options.OutPath, text))
        {
            writeFailed = true;
        }

        Console.Write(text);
        Console.Out.Flush();
        if (writeFailed) return 1;
        return results.Any(result => result.Error is not null) ? 1 : 0;
    }

    internal static bool TryParseArguments(
        string[] args, out BenchOptions options, out string? error)
    {
        options = new BenchOptions("quick", false, null, null, null);
        error = null;
        var wantJson = false;
        string? jsonPath = null;
        string? outPath = null;
        string? directory = null;
        string? suite = null;
        var full = false;

        for (var i = 1; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--json":
                    wantJson = true;
                    // 兼容旧用法：--json 单独出现只把 JSON 打到 stdout；
                    // 后面跟非选项参数时把它当作输出路径。
                    if (i + 1 < args.Length
                        && !args[i + 1].StartsWith("--", StringComparison.Ordinal))
                    {
                        jsonPath = args[++i];
                    }
                    break;
                case "--out":
                    if (i + 1 >= args.Length)
                    {
                        error = "--out 缺少输出路径";
                        return false;
                    }
                    outPath = args[++i];
                    break;
                case "--dir":
                    if (i + 1 >= args.Length)
                    {
                        error = "--dir 缺少目标目录";
                        return false;
                    }
                    directory = args[++i];
                    break;
                case "--suite":
                    if (i + 1 >= args.Length)
                    {
                        error = "--suite 缺配套件名（quick | full | hdd）";
                        return false;
                    }
                    var value = args[++i];
                    if (value is not ("quick" or "full" or "hdd"))
                    {
                        error = $"未知套件：{value}（可选 quick | full | hdd）";
                        return false;
                    }
                    suite = value;
                    break;
                case "--full":
                    full = true;
                    break;
                default:
                    error = $"未知参数：{args[i]}";
                    return false;
            }
        }

        options = new BenchOptions(
            suite ?? (full ? "full" : "quick"),
            wantJson || jsonPath is not null,
            jsonPath,
            outPath,
            directory);
        return true;
    }

    /// <summary>
    /// 校验 --dir 指向的基准目标：禁止 C 盘、必须是本地固定磁盘、剩余空间
    /// 不少于 2 GB。校验本身不写任何文件。
    /// </summary>
    internal static bool TryResolveTargetDirectory(
        string path, out string fullPath, out string? error)
    {
        fullPath = "";
        error = null;
        string resolved;
        try
        {
            resolved = Path.GetFullPath(path);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException
            or PathTooLongException or System.Security.SecurityException)
        {
            error = $"无效的目标目录：{path}（{ex.Message}）";
            return false;
        }

        var root = Path.GetPathRoot(resolved);
        if (string.IsNullOrEmpty(root))
        {
            error = $"无效的目标目录：{path}";
            return false;
        }

        var rootName = root.TrimEnd('\\', '/');
        var systemDrive = Environment.GetEnvironmentVariable("SystemDrive")?.TrimEnd('\\');
        if (string.Equals(rootName, "C:", StringComparison.OrdinalIgnoreCase)
            || (!string.IsNullOrEmpty(systemDrive)
                && string.Equals(rootName, systemDrive, StringComparison.OrdinalIgnoreCase)))
        {
            error = $"禁止在 C 盘写入基准临时文件：{resolved}";
            return false;
        }

        DriveInfo drive;
        try
        {
            drive = new DriveInfo(root);
            if (!drive.IsReady)
            {
                error = $"目标盘未就绪：{root}";
                return false;
            }
            if (drive.DriveType != DriveType.Fixed)
            {
                error = $"目标盘不是本地固定磁盘：{root}";
                return false;
            }
            if (drive.AvailableFreeSpace < MinTargetFreeBytes)
            {
                error = $"目标盘剩余空间不足 2 GB：{root} 可用 "
                    + $"{drive.AvailableFreeSpace / (1024.0 * 1024 * 1024):F2} GB";
                return false;
            }
        }
        catch (Exception ex) when (ex is ArgumentException or IOException
            or UnauthorizedAccessException or System.Security.SecurityException)
        {
            error = $"无法读取目标盘信息：{root}（{ex.Message}）";
            return false;
        }

        fullPath = resolved;
        return true;
    }

    private static void PrepareTargetDirectory(string path)
    {
        Directory.CreateDirectory(path);
        var probe = Path.Combine(path, $".filetabs-write-{Guid.NewGuid():N}.tmp");
        using var stream = new FileStream(
            probe, FileMode.CreateNew, FileAccess.Write, FileShare.None,
            1, FileOptions.DeleteOnClose);
        stream.WriteByte(0);
    }

    private static bool TryWriteOutput(string path, string content)
    {
        try
        {
            var full = Path.GetFullPath(path);
            var parent = Path.GetDirectoryName(full);
            if (!string.IsNullOrEmpty(parent)) Directory.CreateDirectory(parent);
            File.WriteAllText(full, content, new UTF8Encoding(false));
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException
            or ArgumentException or NotSupportedException
            or System.Security.SecurityException)
        {
            WriteError($"无法写入 {path}：{ex.Message}");
            return false;
        }
    }

    private static List<BenchResult> MeasureAll(
        string runRoot, string suite, CancellationToken token)
    {
        ThreadGuard.AssertBackground(nameof(MeasureAll));

        var full = suite == "full";
        var hdd = suite == "hdd";
        var items = new List<(string Name, Action<BenchResult> Body)>();

        if (!hdd)
        {
            // The two enumeration items share one backing directory: build it once
            // so we don't pay to create the same files twice. The setup cost is
            // charged to the first item; the cached item reports setup=0 honestly
            // because its data was already on disk.
            var enumCount = full ? ChooseEnumFileCount(runRoot) : QuickEnumFiles;
            var enumDir = NewTempDir(runRoot, "enum");
            var enumSetupMs = 0d;
            {
                var setupSw = Stopwatch.StartNew();
                CreateEmptyFiles(enumDir, enumCount, token);
                enumSetupMs = setupSw.Elapsed.TotalMilliseconds;
            }

            items.Add(($"dir_enum_{CompactCount(enumCount)}",
                r => MeasureDirEnum(enumDir, enumCount, enumSetupMs, r, token)));
            items.Add(($"dir_enum_{CompactCount(enumCount)}_cached",
                r => MeasureDirEnumCached(enumDir, enumCount, r, token)));

            var sizeFolders = full ? FolderSizeFolders : QuickFolderSizeFolders;
            items.Add(($"folder_size_{CompactCount(sizeFolders)}",
                r => MeasureFolderSize(runRoot, sizeFolders, r, token)));

            var collisionCount = full ? CollisionFolders : QuickCollisionFolders;
            items.Add(($"newfolder_collision_{CompactCount(collisionCount)}",
                r => MeasureNewFolderCollision(runRoot, collisionCount, r, token)));

            var metaCount = full ? MetadataFiles : QuickMetadataFiles;
            items.Add(($"fs_meta_stat_{CompactCount(metaCount)}",
                r => MeasureMetadata(runRoot, metaCount, r, token)));

            var copyCount = full ? CopyFiles : QuickCopyFiles;
            var copySource = Path.Combine(runRoot, "copy", "data");
            items.Add(($"copy_fast_{CompactCount(copyCount)}",
                r => MeasureCopy(copySource, copyCount, fast: true, r, token)));
            items.Add(($"copy_shell_{CompactCount(copyCount)}",
                r => MeasureCopy(copySource, copyCount, fast: false, r, token)));
        }

        // 同盘批量移动：系统引擎 IFileOperation 对比快速传输 MoveFileEx。
        var moveCount = full || hdd ? MoveItems : QuickMoveItems;
        var moveSource = Path.Combine(runRoot, "move", "src");
        var moveSetup = new SharedSource();
        items.Add(("move_fast", r =>
        {
            moveSetup.Ensure(r, () => CreateMoveFiles(moveSource, moveCount, token), token);
            MeasureMove(moveSource, moveCount, fast: true, r, token);
        }));
        items.Add(("move_shell", r =>
        {
            moveSetup.Ensure(r, () => CreateMoveFiles(moveSource, moveCount, token), token);
            MeasureMove(moveSource, moveCount, fast: false, r, token);
        }));

        if (!hdd)
        {
            // 单大文件复制：2 × 512 MB（quick 缩到 2 × 64 MB）。
            var largeBytes = full ? LargeFileBytes : QuickLargeFileBytes;
            var largeSource = Path.Combine(runRoot, "copylarge", "src");
            var largeSetup = new SharedSource();
            items.Add(("copy_large_fast", r =>
            {
                largeSetup.Ensure(r,
                    () => CreateLargeFiles(largeSource, LargeFileCount, largeBytes, token), token);
                MeasureCopyLarge(largeSource, LargeFileCount, largeBytes, fast: true, r, token);
            }));
            items.Add(("copy_large_shell", r =>
            {
                largeSetup.Ensure(r,
                    () => CreateLargeFiles(largeSource, LargeFileCount, largeBytes, token), token);
                MeasureCopyLarge(largeSource, LargeFileCount, largeBytes, fast: false, r, token);
            }));
        }

        // 机械盘复制：500 × 4 KB，走系统引擎（快速传输在机械盘上会整批回退）。
        var hddSource = Path.Combine(runRoot, "copyhdd", "data");
        var hddSetup = new SharedSource();
        items.Add(("copy_hdd", r =>
        {
            hddSetup.Ensure(r, () => CreateHddCopyFiles(hddSource, HddCopyFiles, token), token);
            MeasureHddCopy(hddSource, HddCopyFiles, r, token);
        }));

        // 目录清理扫描：多层目录里的一万个文件。
        var cleanupFiles = full || hdd ? CleanupFiles : QuickCleanupFiles;
        var cleanupDir = Path.Combine(runRoot, "cleanup");
        var cleanupSetup = new SharedSource();
        items.Add(("dir_cleanup_scan", r =>
        {
            cleanupSetup.Ensure(r,
                () => CreateCleanupTree(cleanupDir, cleanupFiles, token), token);
            MeasureCleanupScan(cleanupDir, cleanupFiles, r, token);
        }));

        // 回收站配额校验：只读查询目标卷配额与 $I 元数据。
        var volumeRoot = Path.GetPathRoot(Path.GetFullPath(runRoot))!;
        items.Add(("recycle_quota_check",
            r => MeasureRecycleQuota(volumeRoot, r, token)));

        var results = new List<BenchResult>(items.Count);
        for (var i = 0; i < items.Count; i++)
        {
            RunItem(results, i + 1, items.Count, items[i].Name, items[i].Body);
        }
        return results;
    }

    /// <summary>同一批 4 KB 小文件，分别用快速传输和系统引擎复制。</summary>
    private static void MeasureCopy(string source, int files, bool fast, BenchResult result, CancellationToken token)
    {
        result.Count = files;
        result.SetupMs = 0;
        if (!Directory.Exists(source))
        {
            var setup = Stopwatch.StartNew();
            var payload = new byte[4096];
            new Random(1).NextBytes(payload);
            const int perFolder = 100;
            for (var i = 0; i < files; i++)
            {
                token.ThrowIfCancellationRequested();
                var folder = Path.Combine(source, $"d{i / perFolder:D3}");
                if (i % perFolder == 0) Directory.CreateDirectory(folder);
                File.WriteAllBytes(Path.Combine(folder, $"f{i:D5}.bin"), payload);
            }
            result.SetupMs = setup.Elapsed.TotalMilliseconds;
        }

        var disk = FastTransferNative.ProbeVolume(source);
        var options = FastOptions(disk, out var threads);
        var root = Path.GetDirectoryName(source)!;
        // 系统引擎慢得多，只测一次。
        var samples = fast ? 3 : 1;
        for (var i = 0; i < samples; i++)
        {
            token.ThrowIfCancellationRequested();
            var target = NewTempDir(root, $"{(fast ? "fast" : "shell")}{i}");
            if (fast)
            {
                var job = new FastTransferJob(FastTransferKind.Copy, target);
                using var registration = token.Register(job.Cancel);
                try
                {
                    result.Add(Measure(() =>
                    {
                        var plan = FastTransferEngine.TryPlan(FastTransferKind.Copy, [source], target, job, options, out var reason)
                            ?? throw new InvalidOperationException($"快速传输未接管：{reason}");
                        var copied = FastTransferEngine.Execute(plan, job, options);
                        token.ThrowIfCancellationRequested();
                        if (copied.Completed != plan.ItemCount) throw new InvalidOperationException("有文件没有复制成功");
                    }));
                }
                finally
                {
                    job.Release();
                }
            }
            else
            {
                result.Add(Measure(() => ShellFileOperations.CopySilentlyAsync(source, target).GetAwaiter().GetResult()));
            }
        }
        result.Note = fast
            ? $"{threads} 线程，磁盘类型 {DiskLabel(disk)}"
            : "IFileOperation，单次采样";
    }

    /// <summary>同盘批量移动：系统引擎 MoveItem 与快速传输 MoveFileEx。</summary>
    private static void MeasureMove(
        string source, int files, bool fast, BenchResult result, CancellationToken token)
    {
        result.Count = files;
        var disk = FastTransferNative.ProbeVolume(source);
        var options = FastOptions(disk, out _);
        var root = Path.GetDirectoryName(source)!;
        for (var i = 0; i < MoveSamples; i++)
        {
            token.ThrowIfCancellationRequested();
            var target = NewTempDir(root, $"{(fast ? "fast" : "shell")}{i}");
            var sources = Directory.GetFiles(source);
            if (sources.Length != files)
            {
                throw new InvalidOperationException(
                    $"移动源文件数 {sources.Length} 与预期 {files} 不一致");
            }
            try
            {
                result.Add(Measure(() =>
                {
                    if (fast)
                    {
                        var job = new FastTransferJob(FastTransferKind.Move, target);
                        using var registration = token.Register(job.Cancel);
                        try
                        {
                            var plan = FastTransferEngine.TryPlan(
                                    FastTransferKind.Move, sources, target, job, options, out var reason)
                                ?? throw new InvalidOperationException($"快速传输未接管：{reason}");
                            var moved = FastTransferEngine.Execute(plan, job, options);
                            token.ThrowIfCancellationRequested();
                            if (moved.Completed != files || moved.Leftovers.Count > 0)
                            {
                                throw new InvalidOperationException(
                                    $"快速移动完成 {moved.Completed}/{files} 项，剩余 {moved.Leftovers.Count}");
                            }
                        }
                        finally
                        {
                            job.Release();
                        }
                    }
                    else
                    {
                        MoveSilentlyAsync(sources, target).GetAwaiter().GetResult();
                    }

                    if (Directory.GetFiles(target).Length != files)
                    {
                        throw new InvalidOperationException("移动后目标文件数与源文件数不一致");
                    }
                }));
            }
            finally
            {
                RestoreMovedFiles(source, target, files);
            }
        }
        result.Note = fast
            ? $"MoveFileEx 逐项，{MoveSamples} 次采样，磁盘类型 {DiskLabel(disk)}"
            : $"IFileOperation，{MoveSamples} 次采样";
    }

    private static void RestoreMovedFiles(string source, string target, int expected)
    {
        if (!Directory.Exists(target)) return;
        Directory.CreateDirectory(source);
        foreach (var file in Directory.GetFiles(target))
        {
            File.Move(file, Path.Combine(source, Path.GetFileName(file)));
        }
        if (Directory.GetFiles(source).Length != expected)
        {
            throw new InvalidOperationException("移动基准的数据未能还原到源目录");
        }
        TryDeleteEmptyDir(target);
    }

    /// <summary>单大文件复制：2 × 512 MB（quick 缩到 2 × 64 MB）。</summary>
    private static void MeasureCopyLarge(
        string source, int files, long bytesPerFile, bool fast, BenchResult result, CancellationToken token)
    {
        result.Count = files;
        var disk = FastTransferNative.ProbeVolume(source);
        // 单大文件基准只有极少的项，不能套用批量粘贴的 50 项门槛。
        var options = FastOptions(disk, out var threads, minItems: 1);
        var root = Path.GetDirectoryName(source)!;
        var samples = fast ? CopyLargeFastSamples : CopyLargeShellSamples;
        for (var i = 0; i < samples; i++)
        {
            token.ThrowIfCancellationRequested();
            var target = NewTempDir(root, $"{(fast ? "fast" : "shell")}{i}");
            try
            {
                result.Add(Measure(() =>
                {
                    if (fast)
                    {
                        var job = new FastTransferJob(FastTransferKind.Copy, target);
                        using var registration = token.Register(job.Cancel);
                        try
                        {
                            var plan = FastTransferEngine.TryPlan(
                                    FastTransferKind.Copy, [source], target, job, options, out var reason)
                                ?? throw new InvalidOperationException($"快速传输未接管：{reason}");
                            var copied = FastTransferEngine.Execute(plan, job, options);
                            token.ThrowIfCancellationRequested();
                            if (copied.Completed != plan.ItemCount || copied.Leftovers.Count > 0)
                            {
                                throw new InvalidOperationException(
                                    $"快速复制完成 {copied.Completed}/{plan.ItemCount} 项，剩余 {copied.Leftovers.Count}");
                            }
                        }
                        finally
                        {
                            job.Release();
                        }
                    }
                    else
                    {
                        ShellFileOperations.CopySilentlyAsync(source, target).GetAwaiter().GetResult();
                    }
                    VerifyCopiedTree(target, Path.GetFileName(source), files, bytesPerFile);
                }));
            }
            finally
            {
                TryDelete(target);
            }
        }
        var mb = bytesPerFile / (1024 * 1024);
        result.Note = fast
            ? $"{files} × {mb} MB，{threads} 线程，{samples} 次采样，磁盘类型 {DiskLabel(disk)}"
            : $"{files} × {mb} MB，IFileOperation，{samples} 次采样";
    }

    /// <summary>机械盘复制：500 × 4 KB，系统引擎复制（机械盘上快速传输会回退）。</summary>
    private static void MeasureHddCopy(
        string source, int files, BenchResult result, CancellationToken token)
    {
        result.Count = files;
        var disk = FastTransferNative.ProbeVolume(source);
        var root = Path.GetDirectoryName(source)!;
        for (var i = 0; i < HddCopySamples; i++)
        {
            token.ThrowIfCancellationRequested();
            var target = NewTempDir(root, $"shell{i}");
            try
            {
                result.Add(Measure(() =>
                {
                    ShellFileOperations.CopySilentlyAsync(source, target).GetAwaiter().GetResult();
                    VerifyCopiedTree(target, Path.GetFileName(source), files, HddFileBytes);
                }));
            }
            finally
            {
                TryDelete(target);
            }
        }
        result.Note = $"系统引擎 IFileOperation（机械盘快速传输回退路径），"
            + $"{HddCopySamples} 次采样，磁盘类型 {DiskLabel(disk)}";
    }

    /// <summary>目录清理扫描：多层目录里 10,000 个文件。</summary>
    private static void MeasureCleanupScan(
        string dir, int files, BenchResult result, CancellationToken token)
    {
        result.Count = files;
        var options = CleanupSelection.CreateOptions(recursive: true, includeHidden: false);
        for (var i = 0; i < CleanupSamples; i++)
        {
            token.ThrowIfCancellationRequested();
            result.Add(Measure(() =>
            {
                var scan = DirectoryCleanupService.Scan(dir, options, token);
                if (scan.FileCount != files)
                {
                    throw new InvalidOperationException(
                        $"清理扫描文件数 {scan.FileCount} 与预期 {files} 不一致");
                }
            }));
        }
        result.Note = $"{files:N0} 个文件的多层目录，{CleanupSamples} 次采样";
    }

    /// <summary>回收站配额校验：只读检查目标卷的 BitBucket 配额、$I 元数据与占用。</summary>
    private static void MeasureRecycleQuota(
        string volumeRoot, BenchResult result, CancellationToken token)
    {
        result.Count = 1;
        string? summary = null;
        for (var i = 0; i < RecycleSamples; i++)
        {
            token.ThrowIfCancellationRequested();
            string? local = null;
            result.Add(Measure(() =>
            {
                var batch = new FastRecycleBin.Batch();
                var volume = batch.GetVolume(volumeRoot);
                if (volume is null)
                {
                    local = "该卷无法读取快速回收站配额（非固定 NTFS 或策略不满足）";
                    return;
                }
                var bin = batch.GetBin(volume.RecycleRoot, token);
                local = $"配额 {volume.QuotaBytes / (1024 * 1024)} MB，"
                    + $"已用 {bin.Usage / (1024 * 1024)} MB，"
                    + $"$I {bin.MetadataCount} 个，可用={bin.Eligible}";
            }));
            summary ??= local;
        }
        result.Note = $"只读校验目标卷回收站配额与 $I 元数据，{RecycleSamples} 次采样；{summary}";
    }

    private static FastTransferOptions FastOptions(
        FastVolume? disk, out int threads, int minItems = FastTransferLogic.MinItems)
    {
        var kind = disk?.Kind ?? FastDiskKind.Ssd;
        threads = FastTransferLogic.ThreadsFor(kind, Environment.ProcessorCount);
        return new FastTransferOptions
        {
            MinItems = minItems,
            Threads = threads,
            CheckSystemFolders = false,
            // 机械盘上 FileTabs 会整批回退系统引擎；基准仍然强制测快速路径，
            // 以便得到两条路径的真实耗时对比。
            ProbeVolume = path => disk ?? new FastVolume(path[..3], "bench", FastDiskKind.Ssd),
        };
    }

    private static string DiskLabel(FastVolume? disk)
        => disk?.Kind.ToString() ?? "机械盘/不在加速范围";

    /// <summary>
    /// Runs one bench item with progress to stderr (visible even in --json,
    /// since JSON goes to stdout) and an all-or-nothing failure mode: an item
    /// failing alone must not abort the rest of the run, but a timeout must
    /// stop everything and let the caller clean up.
    /// </summary>
    private static void RunItem(
        List<BenchResult> results,
        int index,
        int total,
        string name,
        Action<BenchResult> body)
    {
        WriteError($"[{index}/{total}] {name} ...");
        var result = new BenchResult(name);
        try
        {
            body(result);
        }
        catch (OperationCanceledException)
        {
            // Hard timeout: stop the whole run, not just this item.
            throw;
        }
        catch (Exception ex)
        {
            result.Error = $"{ex.GetType().Name}: {ex.Message}";
        }
        results.Add(result);
        var setup = result.SetupMs is { } sm ? $"{sm:F0}ms" : "-";
        var measure = result.Mean is { } m ? $"measure {m:F0}ms" : "measure -";
        WriteError($"[{index}/{total}] {name} ... done (setup {setup}, {measure})");
    }

    /// <summary>Compacts large numbers for item names: 100000 → 100k, 5000 → 5k.</summary>
    private static string CompactCount(int value)
    {
        return value >= 1_000 && value % 1_000 == 0
            ? $"{value / 1_000}k"
            : value.ToString(CultureInfo.InvariantCulture);
    }

    private static void MeasureDirEnum(
        string dir, int count, double setupMs, BenchResult result, CancellationToken token)
    {
        // The data was created once in MeasureAll and shared with the cached
        // item; charge the creation time to this item.
        result.SetupMs = setupMs;
        result.Count = count;

        for (var i = 0; i < SampleCount; i++)
        {
            token.ThrowIfCancellationRequested();
            result.Add(Measure(() => CountEntries(dir)));
        }
    }

    private static void MeasureDirEnumCached(
        string dir, int count, BenchResult result, CancellationToken token)
    {
        // Reuses the same directory MeasureDirEnum already built, so setup is 0
        // and the cached item measures only the cache-hit path.
        result.SetupMs = 0;
        result.Count = count;

        var key = Path.GetFullPath(dir);
        DirectoryListingCache.Invalidate(key);
        try
        {
            // Populate through the same entry point the address bar uses.
            var scan = DirectoryListingCache.GetOrScan(
                key,
                () => new DirectoryListingScan(EnumerateEntries(dir), Complete: true));
            if (scan.Entries.Count != count)
            {
                throw new InvalidOperationException(
                    $"缓存条目数 {scan.Entries.Count} 与文件数 {count} 不一致");
            }

            for (var i = 0; i < SampleCount; i++)
            {
                result.Add(Measure(() =>
                {
                    var cached = DirectoryListingCache.TryGet(key)
                        ?? throw new InvalidOperationException("缓存条目提前过期");
                    if (cached.Count != count)
                    {
                        throw new InvalidOperationException(
                            $"缓存条目数 {cached.Count} 与文件数 {count} 不一致");
                    }
                }));
            }
            var hitNote = $"{count:N0} 条列表命中缓存";
            result.Note = result.Note is null ? hitNote : $"{result.Note}；{hitNote}";
        }
        finally
        {
            DirectoryListingCache.Invalidate(key);
        }
    }

    private static void MeasureFolderSize(
        string runRoot, int folders, BenchResult result, CancellationToken token)
    {
        var dir = NewTempDir(runRoot, "sizes");
        var payload = new byte[1024];
        {
            var setup = Stopwatch.StartNew();
            for (var i = 0; i < folders; i++)
            {
                token.ThrowIfCancellationRequested();
                var sub = Path.Combine(dir, $"folder-{i:D4}");
                Directory.CreateDirectory(sub);
                for (var j = 0; j < FolderSizeFilesPerFolder; j++)
                {
                    File.WriteAllBytes(Path.Combine(sub, $"f{j}.bin"), payload);
                }
            }
            result.SetupMs = setup.Elapsed.TotalMilliseconds;
        }
        result.Count = folders;

        for (var i = 0; i < SampleCount; i++)
        {
            // Same recursive enumeration FolderSizeCache uses for the status bar.
            result.Add(Measure(() => FolderSizeCache.ComputeSize(dir)));
        }
    }

    private static void MeasureNewFolderCollision(
        string runRoot, int folders, BenchResult result, CancellationToken token)
    {
        var dir = NewTempDir(runRoot, "collision");
        // The base name plus (2)..(N) leaves N taken names, so the probe has to
        // walk the whole sequence before finding a free suffix.
        {
            var setup = Stopwatch.StartNew();
            Directory.CreateDirectory(Path.Combine(dir, "新建文件夹"));
            for (var i = 2; i <= folders; i++)
            {
                token.ThrowIfCancellationRequested();
                Directory.CreateDirectory(Path.Combine(dir, $"新建文件夹 ({i})"));
            }
            result.SetupMs = setup.Elapsed.TotalMilliseconds;
        }
        result.Count = folders;

        for (var i = 0; i < SampleCount; i++)
        {
            result.Add(Measure(() =>
            {
                var candidate = NewFolderProbe.FindAvailableName(dir);
                if (Directory.Exists(candidate) || File.Exists(candidate))
                {
                    throw new InvalidOperationException($"探测返回了已存在的路径：{candidate}");
                }
            }));
        }
    }

    private static void MeasureMetadata(
        string runRoot, int files, BenchResult result, CancellationToken token)
    {
        var dir = NewTempDir(runRoot, "meta");
        double setupMs;
        {
            var setup = Stopwatch.StartNew();
            CreateEmptyFiles(dir, files, token);
            setupMs = setup.Elapsed.TotalMilliseconds;
        }
        result.SetupMs = setupMs;
        var paths = Directory.GetFiles(dir);
        if (paths.Length != files)
        {
            throw new InvalidOperationException(
                $"文件数 {paths.Length} 与预期 {files} 不一致");
        }
        result.Count = files;

        for (var i = 0; i < SampleCount; i++)
        {
            result.Add(Measure(() =>
            {
                long total = 0;
                var newest = DateTime.MinValue;
                foreach (var path in paths)
                {
                    // A fresh FileInfo per sample: reusing instances would
                    // serve cached properties from memory instead of disk.
                    var info = new FileInfo(path);
                    total += info.Length;
                    if (info.LastWriteTimeUtc > newest) newest = info.LastWriteTimeUtc;
                }
                GC.KeepAlive(newest);
                if (total < 0) throw new InvalidOperationException();
            }));
        }
    }

    private static double Measure(Action action)
    {
        var stopwatch = Stopwatch.StartNew();
        action();
        stopwatch.Stop();
        return stopwatch.Elapsed.TotalMilliseconds;
    }

    private static long CountEntries(string dir)
    {
        ThreadGuard.AssertBackground(nameof(CountEntries));
        long count = 0;
        foreach (var _ in new DirectoryInfo(dir).EnumerateFileSystemInfos())
        {
            count++;
        }
        return count;
    }

    private static List<DirectoryListingEntry> EnumerateEntries(string dir)
    {
        ThreadGuard.AssertBackground(nameof(EnumerateEntries));
        var entries = new List<DirectoryListingEntry>();
        foreach (var info in new DirectoryInfo(dir).EnumerateFileSystemInfos())
        {
            entries.Add(new DirectoryListingEntry(
                info.FullName, info.Name, info is DirectoryInfo));
        }
        return entries;
    }

    private static int ChooseEnumFileCount(string runRoot)
    {
        try
        {
            var root = Path.GetPathRoot(Path.GetFullPath(runRoot));
            if (root is null) return FullEnumFiles;
            var drive = new DriveInfo(root);
            // Empty files consume almost no data blocks, but NTFS still needs
            // metadata space; keep a wide margin so the bench never fills the
            // disk. Report the reduced count instead of silently doing less.
            return drive.AvailableFreeSpace < 2L * 1024 * 1024 * 1024
                ? ReducedEnumFiles
                : FullEnumFiles;
        }
        catch (Exception ex) when (ex is ArgumentException
            or IOException
            or UnauthorizedAccessException)
        {
            return ReducedEnumFiles;
        }
    }

    private static void CreateEmptyFiles(string dir, int count, CancellationToken token)
    {
        for (var i = 0; i < count; i++)
        {
            token.ThrowIfCancellationRequested();
            // File.Create truncates, so a retry after a failed item is safe.
            using var _ = File.Create(Path.Combine(dir, $"f{i:D6}.tmp"));
        }
    }

    private static void CreateMoveFiles(string dir, int count, CancellationToken token)
    {
        Directory.CreateDirectory(dir);
        var payload = new byte[4096];
        new Random(2).NextBytes(payload);
        for (var i = 0; i < count; i++)
        {
            token.ThrowIfCancellationRequested();
            File.WriteAllBytes(Path.Combine(dir, $"m{i:D5}.bin"), payload);
        }
    }

    private static void CreateLargeFiles(
        string dir, int count, long bytesPerFile, CancellationToken token)
    {
        Directory.CreateDirectory(dir);
        const int block = 1 << 20;
        var buffer = new byte[block];
        new Random(42).NextBytes(buffer);
        for (var i = 0; i < count; i++)
        {
            token.ThrowIfCancellationRequested();
            using var stream = new FileStream(
                Path.Combine(dir, $"large{i}.bin"),
                FileMode.Create, FileAccess.Write, FileShare.None, block);
            long written = 0;
            while (written < bytesPerFile)
            {
                token.ThrowIfCancellationRequested();
                var chunk = (int)Math.Min(block, bytesPerFile - written);
                stream.Write(buffer, 0, chunk);
                written += chunk;
            }
        }
    }

    private static void CreateHddCopyFiles(string dir, int files, CancellationToken token)
    {
        Directory.CreateDirectory(dir);
        var payload = new byte[HddFileBytes];
        new Random(3).NextBytes(payload);
        for (var i = 0; i < files; i++)
        {
            token.ThrowIfCancellationRequested();
            var folder = Path.Combine(dir, $"d{i / HddCopyFilesPerFolder:D2}");
            if (i % HddCopyFilesPerFolder == 0) Directory.CreateDirectory(folder);
            File.WriteAllBytes(Path.Combine(folder, $"f{i:D4}.bin"), payload);
        }
    }

    private static void CreateCleanupTree(string dir, int files, CancellationToken token)
    {
        if (files % (CleanupTopFolders * CleanupSubFolders) != 0)
        {
            throw new InvalidOperationException("清理基准文件数不能被目录数整除");
        }
        var perSub = files / (CleanupTopFolders * CleanupSubFolders);
        var written = 0;
        for (var top = 0; top < CleanupTopFolders; top++)
        {
            for (var sub = 0; sub < CleanupSubFolders; sub++)
            {
                token.ThrowIfCancellationRequested();
                var folder = Path.Combine(dir, $"t{top:D2}", $"s{sub:D2}");
                Directory.CreateDirectory(folder);
                for (var f = 0; f < perSub; f++)
                {
                    if ((written++ & 0xFF) == 0) token.ThrowIfCancellationRequested();
                    var payload = new byte[64 + (top * 7 + sub * 3 + f) % 128];
                    File.WriteAllBytes(Path.Combine(folder, $"f{f:D4}.tmp"), payload);
                }
            }
        }
        if (written != files)
        {
            throw new InvalidOperationException($"清理基准创建 {written} 个文件，预期 {files}");
        }
    }

    private static void VerifyCopiedTree(
        string target, string topName, int files, long bytesPerFile)
    {
        var copiedDir = Path.Combine(target, topName);
        if (!Directory.Exists(copiedDir))
        {
            throw new InvalidOperationException($"复制后缺少目录：{copiedDir}");
        }
        var copied = Directory.GetFiles(copiedDir, "*", SearchOption.AllDirectories);
        if (copied.Length != files)
        {
            throw new InvalidOperationException(
                $"复制后文件数 {copied.Length} 与预期 {files} 不一致");
        }
        foreach (var file in copied)
        {
            if (new FileInfo(file).Length != bytesPerFile)
            {
                throw new InvalidOperationException($"复制后文件大小不正确：{file}");
            }
        }
    }

    private static string NewTempDir(string runRoot, string name)
    {
        var dir = Path.Combine(runRoot, name);
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static void TryDelete(string root)
    {
        try
        {
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            WriteError($"临时目录未能清理：{root}（{ex.Message}）");
        }
    }

    private static void TryDeleteEmptyDir(string dir)
    {
        try
        {
            if (!Directory.Exists(dir)) return;
            var full = Path.GetFullPath(dir).TrimEnd('\\', '/');
            if (full.Length <= 2) return;
            if (Directory.EnumerateFileSystemEntries(dir).Any()) return;
            Directory.Delete(dir, recursive: false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // 清理尽力而为，不覆盖基准结果。
        }
    }

    private static string ProductVersion()
    {
        var informational = typeof(BenchCommand).Assembly
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?
            .InformationalVersion;
        if (!string.IsNullOrEmpty(informational))
        {
            // SDK builds append "+<commit>"; that is noise in a report header.
            var plus = informational.IndexOf('+');
            return plus >= 0 ? informational[..plus] : informational;
        }
        var version = typeof(BenchCommand).Assembly.GetName().Version;
        return version is null
            ? "unknown"
            : $"{version.Major}.{version.Minor}.{version.Build}";
    }

    private static string RuntimeLabel()
    {
        var rid = RuntimeInformation.RuntimeIdentifier;
        return string.IsNullOrEmpty(rid)
            ? $"win-{RuntimeInformation.ProcessArchitecture.ToString().ToLowerInvariant()}"
            : rid;
    }

    // WinExe has no console of its own: attach to the launching shell so
    // `FileTabs.exe --bench` prints, or allocate one when started from
    // Explorer. Redirected stdout keeps working either way.
    private const uint AttachParentProcess = 0xFFFFFFFF;

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool AttachConsole(uint dwProcessId);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool AllocConsole();

    [DllImport("kernel32.dll")]
    private static extern IntPtr GetConsoleWindow();

    private static void EnsureConsole()
    {
        try
        {
            // 输出被重定向（管道、CI、测试）时不要 AllocConsole，否则 GUI
            // 进程会闪出一个控制台窗口；直接写重定向的句柄即可。
            if (Console.IsOutputRedirected && Console.IsErrorRedirected)
            {
                Console.OutputEncoding = new UTF8Encoding(false);
                return;
            }
            if (GetConsoleWindow() == IntPtr.Zero)
            {
                if (!AttachConsole(AttachParentProcess)) AllocConsole();
            }
            Console.OutputEncoding = new UTF8Encoding(false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // No usable console; --out still produces the report.
        }
    }

    private static void WriteError(string message)
    {
        Console.Error.WriteLine(message);
    }

    // ---------- 静默系统引擎移动（基准用） ----------

    private static readonly Guid FileOperationClsid =
        new("3AD05575-8857-4850-9277-11B85BDB8E09");

    private static Task MoveSilentlyAsync(
        IReadOnlyList<string> sources, string destinationFolder)
        => ShellFileOperations.RunOnStaThread(() =>
        {
            // 与 ShellFileOperations.CopySilentlyAsync 相同的静默标志：
            // FOF_SILENT | FOF_NOCONFIRMATION | FOF_NOERRORUI | FOF_NOCONFIRMMKDIR。
            const uint silent = 0x0004 | 0x0010 | 0x0400 | 0x0200;
            var operation = (IFileOperation)Activator.CreateInstance(
                Type.GetTypeFromCLSID(FileOperationClsid)!)!;
            var to = CreateShellItem(destinationFolder);
            try
            {
                ThrowIfShellFailed(operation.SetOperationFlags(silent));
                ThrowIfShellFailed(operation.SetOwnerWindow(IntPtr.Zero));
                foreach (var source in sources)
                {
                    var from = CreateShellItem(source);
                    try
                    {
                        ThrowIfShellFailed(operation.MoveItem(from, to, null, IntPtr.Zero));
                    }
                    finally
                    {
                        Marshal.ReleaseComObject(from);
                    }
                }
                ShellFileOperations.ThrowIfPerformFailed(operation.PerformOperations());
                ThrowIfShellFailed(operation.GetAnyOperationsAborted(out var aborted));
                if (aborted) throw new OperationCanceledException();
            }
            finally
            {
                Marshal.ReleaseComObject(to);
                Marshal.ReleaseComObject(operation);
            }
        }, IntPtr.Zero);

    private static IShellItem CreateShellItem(string path)
    {
        var iid = typeof(IShellItem).GUID;
        ThrowIfShellFailed(SHCreateItemFromParsingName(
            path, IntPtr.Zero, ref iid, out var item));
        return item!;
    }

    private static void ThrowIfShellFailed(int hr)
    {
        if (hr < 0) Marshal.ThrowExceptionForHR(hr);
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = true)]
    private static extern int SHCreateItemFromParsingName(
        string path, IntPtr bindContext, ref Guid riid, out IShellItem? shellItem);

    // Vtable order matches shobjidl_core.h: every slot must be declared even
    // when unused, or later calls land on the wrong method.
    [ComImport, Guid("43826D1E-E718-42EE-BC55-A1E261C37BFE"),
     InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellItem
    {
        [PreserveSig] int BindToHandler(IntPtr bindContext, ref Guid bhid, ref Guid riid,
            out IntPtr result);
        [PreserveSig] int GetParent(out IShellItem parent);
        [PreserveSig] int GetDisplayName(uint nameType, out IntPtr name);
        [PreserveSig] int GetAttributes(uint mask, out uint attributes);
        [PreserveSig] int Compare(IShellItem other, uint hint, out int order);
    }

    [ComImport, Guid("947AAB5F-0A5C-4C13-B4D6-4BF7836FC9F8"),
     InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IFileOperation
    {
        [PreserveSig] int Advise(IntPtr sink, out uint cookie);
        [PreserveSig] int Unadvise(uint cookie);
        [PreserveSig] int SetOperationFlags(uint operationFlags);
        [PreserveSig] int SetProgressMessage([MarshalAs(UnmanagedType.LPWStr)] string message);
        [PreserveSig] int SetProgressDialog(IntPtr progressDialog);
        [PreserveSig] int SetProperties(IntPtr propertyChangeArray);
        [PreserveSig] int SetOwnerWindow(IntPtr owner);
        [PreserveSig] int ApplyPropertiesToItem(IShellItem item);
        [PreserveSig] int ApplyPropertiesToItems(IntPtr items);
        [PreserveSig] int RenameItem(IShellItem item,
            [MarshalAs(UnmanagedType.LPWStr)] string newName, IntPtr sink);
        [PreserveSig] int RenameItems(IntPtr items);
        [PreserveSig] int MoveItem(IShellItem item, IShellItem destination,
            [MarshalAs(UnmanagedType.LPWStr)] string? newName, IntPtr sink);
        [PreserveSig] int MoveItems(IntPtr items, IShellItem destination);
        [PreserveSig] int CopyItem(IShellItem item, IShellItem destination,
            [MarshalAs(UnmanagedType.LPWStr)] string? copyName, IntPtr sink);
        [PreserveSig] int CopyItems(IntPtr items, IShellItem destination);
        [PreserveSig] int DeleteItem(IShellItem item, IntPtr sink);
        [PreserveSig] int DeleteItems(IntPtr items);
        [PreserveSig] int NewItem(IShellItem destination, uint fileAttributes,
            [MarshalAs(UnmanagedType.LPWStr)] string name,
            [MarshalAs(UnmanagedType.LPWStr)] string templateName, IntPtr sink);
        [PreserveSig] int PerformOperations();
        [PreserveSig] int GetAnyOperationsAborted([MarshalAs(UnmanagedType.Bool)] out bool aborted);
    }

    private sealed class SharedSource
    {
        private bool _created;

        public void Ensure(BenchResult result, Action create, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            if (_created)
            {
                result.SetupMs = 0;
                return;
            }
            var setup = Stopwatch.StartNew();
            create();
            setup.Stop();
            _created = true;
            result.SetupMs = setup.Elapsed.TotalMilliseconds;
        }
    }

    internal sealed class BenchResult
    {
        private readonly List<double> _samples = new();

        public BenchResult(string name) => Name = name;

        public string Name { get; }
        public int? Count { get; set; }
        public double? SetupMs { get; set; }
        public string? Note { get; set; }
        public string? Error { get; set; }
        public IReadOnlyList<double> Samples => _samples;

        public double? Mean => _samples.Count == 0 ? null : _samples.Average();
        public double? Median
        {
            get
            {
                if (_samples.Count == 0) return null;
                var sorted = _samples.OrderBy(value => value).ToArray();
                var mid = sorted.Length / 2;
                return sorted.Length % 2 == 1
                    ? sorted[mid]
                    : (sorted[mid - 1] + sorted[mid]) / 2.0;
            }
        }
        public double? P50 => Percentile(50);
        public double? P95 => Percentile(95);
        public double? Min => _samples.Count == 0 ? null : _samples.Min();
        public double? Max => _samples.Count == 0 ? null : _samples.Max();

        public void Add(double milliseconds) => _samples.Add(milliseconds);

        private double? Percentile(double percent)
        {
            if (_samples.Count == 0) return null;
            // Nearest-rank: p95 of five samples is the largest one, which is
            // exactly the tail we want visible rather than smoothed away.
            var sorted = _samples.OrderBy(value => value).ToArray();
            var rank = (int)Math.Ceiling(percent / 100.0 * sorted.Length);
            return sorted[Math.Clamp(rank - 1, 0, sorted.Length - 1)];
        }
    }

    internal sealed record BenchReport(
        string Version,
        string Runtime,
        DateTimeOffset Timestamp,
        string Mode,
        IReadOnlyList<BenchResult> Results)
    {
        public string ToText()
        {
            var builder = new StringBuilder();
            builder.AppendLine(
                $"FileTabs benchmark  ({Version}, {Runtime}, mode={Mode}, {Timestamp:yyyy-MM-dd HH:mm:ss})");
            builder.AppendLine(new string('-', 72));
            builder.AppendLine(string.Format(
                CultureInfo.InvariantCulture,
                "{0,-24}{1,10}{2,9}{3,9}{4,9}{5,9}{6,9}",
                "item", "setup", "mean", "p50", "p95", "min", "max"));
            // setup is the time to build the test data; measure columns are
            // purely the sampled operation. A big setup next to a small mean is
            // expected on slow drives — the two must never be conflated.

            foreach (var result in Results)
            {
                if (result.Error is not null)
                {
                    builder.AppendLine($"{result.Name,-24}ERROR: {result.Error}");
                    continue;
                }
                builder.AppendLine(string.Format(
                    CultureInfo.InvariantCulture,
                    "{0,-24}{1,10}{2,9}{3,9}{4,9}{5,9}{6,9}",
                    result.Name,
                    FormatMs(result.SetupMs),
                    FormatMs(result.Mean),
                    FormatMs(result.P50),
                    FormatMs(result.P95),
                    FormatMs(result.Min),
                    FormatMs(result.Max)));
                if (result.Note is not null)
                {
                    builder.AppendLine($"{"",-24}note: {result.Note}");
                }
            }
            return builder.ToString();
        }

        public string ToJson()
        {
            var payload = new
            {
                tool = "FileTabs",
                version = Version,
                runtime = Runtime,
                mode = Mode,
                timestamp = Timestamp.ToString(
                    "yyyy-MM-dd'T'HH:mm:sszzz", CultureInfo.InvariantCulture),
                items = Results.Select(result => new
                {
                    name = result.Name,
                    count = result.Count,
                    setup_ms = Round(result.SetupMs),
                    samples = result.Samples.Count,
                    samplesMs = result.Samples
                        .Select(value => Math.Round(value, 1))
                        .ToArray(),
                    mean = Round(result.Mean),
                    medianMs = Round(result.Median),
                    p50 = Round(result.P50),
                    p95 = Round(result.P95),
                    min = Round(result.Min),
                    max = Round(result.Max),
                    note = result.Note,
                    error = result.Error,
                }),
            };
            return JsonSerializer.Serialize(payload, new JsonSerializerOptions
            {
                WriteIndented = true,
                DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
                // Chinese notes must stay readable in the report.
                Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
            }) + Environment.NewLine;
        }

        private static string FormatMs(double? value)
        {
            return value is { } ms
                ? ms.ToString("F1", CultureInfo.InvariantCulture) + "ms"
                : "-";
        }

        private static double? Round(double? value)
        {
            return value is { } ms ? Math.Round(ms, 1) : null;
        }
    }
}
