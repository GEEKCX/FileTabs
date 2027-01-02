using System.Globalization;
using System.IO;

namespace FileTabs;

internal enum FastTransferKind { Copy, Move }

// 数值顺序同时代表介质从慢到快，Plan 用 Min 取整批最慢的介质。
internal enum FastDiskKind { Unsupported, Hdd, Smb, Usb, Ssd, Nvme }

/// <summary>快速传输的准入规则、排序和文案。全部是纯函数。</summary>
internal static class FastTransferLogic
{
    internal const string ExtensionId = "fast-transfer";

    /// <summary>动态准入：达到这么多项，或包含目录，或总大小达到 MinBytes。</summary>
    internal const int MinItems = 20;

    internal const long MinBytes = 64L << 20;

    /// <summary>达到这个大小的文件先开始复制。</summary>
    internal const long BigFile = 8L << 20;

    /// <summary>达到这个大小的文件才挂进度回调，小文件省掉回调开销。</summary>
    internal const long ProgressFile = 4L << 20;

    /// <summary>达到这个大小的文件启用 COPY_FILE_NO_BUFFERING，失败再回落常规 CopyFile2。</summary>
    internal const long UnbufferedFile = 16L << 20;

    internal static bool UseUnbufferedCopy(long size) => size >= UnbufferedFile;

    internal const uint FileSupportsBlockRefcounting = 0x08000000;

    /// <summary>仅 ReFS / Dev Drive 且卷声明块引用计数、并且同卷时才允许块克隆。</summary>
    internal static bool CanBlockClone(string? fileSystem, uint volumeFlags, bool sameVolume)
        => sameVolume
            && string.Equals(fileSystem, "ReFS", StringComparison.OrdinalIgnoreCase)
            && (volumeFlags & FileSupportsBlockRefcounting) != 0;

    /// <summary>NVMe 并发微调：吞吐上升则加一档，下降则退回上一档。</summary>
    internal static int AdjustNvmeThreads(int current, int cores, double previousRate, double currentRate)
    {
        var min = Math.Clamp(Math.Min(4, cores), 1, 16);
        var max = Math.Clamp(cores, 4, 16);
        if (previousRate <= 0 || currentRate <= 0) return Math.Clamp(current, min, max);
        if (currentRate >= previousRate * 1.05) return Math.Clamp(current + 1, min, max);
        if (currentRate <= previousRate * 0.95) return Math.Clamp(current - 1, min, max);
        return Math.Clamp(current, min, max);
    }

    /// <summary>每个文件除字节数外折算的工作量，让大量小文件的进度也平稳前进。</summary>
    internal const long ItemWork = 64L << 10;

    internal const long ClusterSize = 4096;

    // 重解析点、加密、脱机、云端召回、设备、云端固定/取消固定。
    private const int RejectedAttributes =
        0x400 | 0x4000 | 0x40 | 0x80000 | 0x100000 | CloudFileGuard.PlaceholderMask;

    internal static bool HasRejectedAttributes(int attributes) => (attributes & RejectedAttributes) != 0;

    /// <summary>形如 X:\... 的本地盘符路径。</summary>
    internal static bool IsDrivePath(string? path)
        => path is { Length: >= 3 } && char.IsAsciiLetter(path[0]) && path[1] == ':' && path[2] == '\\';

    /// <summary>去掉结尾分隔符；盘符根目录保留为 X:\。</summary>
    internal static string Normalize(string path)
    {
        var trimmed = path.TrimEnd('\\');
        return trimmed.Length == 2 ? trimmed + "\\" : trimmed;
    }

    internal static bool SameDrive(string left, string right)
        => char.ToUpperInvariant(left[0]) == char.ToUpperInvariant(right[0]);

    internal static bool IsSameOrInside(string inner, string outer)
    {
        inner = inner.TrimEnd('\\');
        outer = outer.TrimEnd('\\');
        if (!inner.StartsWith(outer, StringComparison.OrdinalIgnoreCase)) return false;
        return inner.Length == outer.Length || inner[outer.Length] == '\\';
    }

    /// <summary>Win32 会改写的名字（结尾的点或空格、保留设备名）交给系统处理。</summary>
    internal static bool IsPlainName(ReadOnlySpan<char> name)
    {
        if (name.IsEmpty || name[^1] is '.' or ' ' || name[0] == ' ') return false;
        if (name.IndexOfAny("\\/:*?\"<>|") >= 0) return false;
        foreach (var c in name)
        {
            if (c < 32) return false;
        }
        var dot = name.IndexOf('.');
        var stem = (dot < 0 ? name : name[..dot]).TrimEnd(' ');
        if (stem.Length == 3)
        {
            return !(stem.Equals("CON", StringComparison.OrdinalIgnoreCase)
                || stem.Equals("PRN", StringComparison.OrdinalIgnoreCase)
                || stem.Equals("AUX", StringComparison.OrdinalIgnoreCase)
                || stem.Equals("NUL", StringComparison.OrdinalIgnoreCase));
        }
        if (stem.Length == 4 && (char.IsAsciiDigit(stem[3]) || stem[3] is '¹' or '²' or '³'))
        {
            return !(stem.StartsWith("COM", StringComparison.OrdinalIgnoreCase)
                || stem.StartsWith("LPT", StringComparison.OrdinalIgnoreCase));
        }
        return true;
    }

    /// <summary>可能是 8.3 短名，列目录时对不上。</summary>
    internal static bool LooksLikeShortName(string name)
    {
        var tilde = name.IndexOf('~');
        return tilde >= 0 && tilde + 1 < name.Length && char.IsAsciiDigit(name[tilde + 1])
            && Path.GetFileNameWithoutExtension(name).Length <= 8;
    }

    /// <summary>路径每一段都是普通名字，且不在回收站、卷信息目录里。</summary>
    internal static bool IsPlainPath(string? path)
    {
        if (!IsDrivePath(path)) return false;
        var rest = path!.AsSpan(3).TrimEnd('\\');
        if (rest.IsEmpty) return true;
        var first = true;
        foreach (var range in rest.Split('\\'))
        {
            var segment = rest[range];
            if (!IsPlainName(segment)) return false;
            if (first && (segment.Equals("$Recycle.Bin", StringComparison.OrdinalIgnoreCase)
                || segment.Equals("System Volume Information", StringComparison.OrdinalIgnoreCase)))
            {
                return false;
            }
            first = false;
        }
        return true;
    }

    /// <summary>
    /// 按键时的快速预判：只看路径文字和少量属性。返回 false 时把 Ctrl+V 原样留给原生视图。
    /// </summary>
    internal static bool MayHandlePaste(
        FastTransferKind kind, IReadOnlyList<string> sources, string? destination,
        Func<string, bool> isFixedDrive, Func<string, bool> isDirectory,
        Func<string, long>? sizeOf = null)
    {
        if (sources.Count == 0 || !IsPlainPath(destination) || !isFixedDrive(destination!)) return false;
        var target = Normalize(destination!);
        var checkedDrives = 0;
        var hasDirectory = false;
        long totalBytes = 0;
        foreach (var source in sources)
        {
            if (!IsPlainPath(source)) return false;
            var path = Normalize(source);
            var parent = Path.GetDirectoryName(path);
            if (parent is null) return false;
            if (string.Equals(parent, target, StringComparison.OrdinalIgnoreCase)) return false;
            if (IsSameOrInside(target, path)) return false;
            var bit = 1 << (char.ToUpperInvariant(path[0]) - 'A');
            if ((checkedDrives & bit) == 0)
            {
                checkedDrives |= bit;
                if (!isFixedDrive(path)) return false;
            }
            if (isDirectory(path))
            {
                hasDirectory = true;
            }
            else if (sizeOf is not null)
            {
                try
                {
                    var size = sizeOf(path);
                    if (size > 0) totalBytes += size;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    // 无法读取大小时仍按其余条件判断，计划阶段会再确认。
                }
            }
        }
        return sources.Count >= MinItems || hasDirectory || totalBytes >= MinBytes;
    }

    /// <summary>按介质分级：NVMe、SATA SSD、USB、HDD 分别走不同并发档位。</summary>
    internal static FastDiskKind ClassifyDisk(int busType, bool removable, bool seekPenalty)
    {
        // USB、1394、SD/MMC 以及可移动介质按 USB 档限流。
        if (removable || busType is 0x4 or 0x7 or 0xC or 0xD) return FastDiskKind.Usb;
        return busType switch
        {
            0x11 => FastDiskKind.Nvme,
            // SCSI、ATA、RAID、SAS、SATA、虚拟盘、SCM、存储空间、UFS：有寻道开销就是 HDD。
            0x1 or 0x3 or 0x8 or 0xA or 0xB or 0xE or 0xF or 0x10 or 0x12 or 0x13
                => seekPenalty ? FastDiskKind.Hdd : FastDiskKind.Ssd,
            // iSCSI/光纤等按寻道属性区分，避免误当成高速并行盘。
            0x5 or 0x6 or 0x9 => seekPenalty ? FastDiskKind.Hdd : FastDiskKind.Ssd,
            _ => seekPenalty ? FastDiskKind.Hdd : FastDiskKind.Unsupported,
        };
    }

    internal static int ThreadsFor(FastDiskKind kind, int cores) => kind switch
    {
        FastDiskKind.Nvme => Math.Clamp(cores, 4, 16),
        FastDiskKind.Ssd => Math.Clamp(cores, 4, 8),
        FastDiskKind.Usb or FastDiskKind.Smb => Math.Clamp(cores, 2, 4),
        FastDiskKind.Hdd => Math.Clamp(cores, 1, 2),
        _ => 1,
    };

    /// <summary>HDD 上顺序处理文件，避免多线程随机寻道。</summary>
    internal static bool SequentialOrder(FastDiskKind kind) => kind == FastDiskKind.Hdd;

    internal static long SpaceFor(long bytes) => Math.Max(ClusterSize, (bytes + ClusterSize - 1) / ClusterSize * ClusterSize);

    /// <summary>留 64 MB 余量，空间不够时交给系统引擎去提示。</summary>
    internal static bool HasRoom(long needed, long free) => free - (64L << 20) >= needed;

    /// <summary>
    /// 大文件按从大到小排在前面；小文件从各个目录轮流取，
    /// 避免多个线程同时写同一个目录而互相等待。
    /// </summary>
    internal static List<T> OrderSequential<T>(IReadOnlyList<List<T>> groups)
    {
        var total = groups.Sum(group => group.Count);
        var result = new List<T>(total);
        foreach (var group in groups) result.AddRange(group);
        return result;
    }

    internal static List<T> Order<T>(IReadOnlyList<List<T>> groups, Func<T, long> sizeOf)
    {
        var total = groups.Sum(group => group.Count);
        var result = new List<T>(total);
        var small = new List<List<T>>(groups.Count);
        foreach (var group in groups)
        {
            var rest = new List<T>(group.Count);
            foreach (var item in group)
            {
                if (sizeOf(item) >= BigFile) result.Add(item);
                else rest.Add(item);
            }
            if (rest.Count > 0) small.Add(rest);
        }
        result.Sort((a, b) => sizeOf(b).CompareTo(sizeOf(a)));

        for (var round = 0; small.Count > 0; round++)
        {
            var kept = 0;
            for (var i = 0; i < small.Count; i++)
            {
                var group = small[i];
                result.Add(group[round]);
                if (round + 1 < group.Count) small[kept++] = group;
            }
            small.RemoveRange(kept, small.Count - kept);
        }
        return result;
    }

    /// <summary>
    /// 资源管理器会把网页和它的附件目录（page.htm + page_files）一起复制。
    /// 返回可能配对的名字，存在配对项时交给系统。
    /// </summary>
    internal static IEnumerable<string> ConnectedNames(string name, bool isDirectory)
    {
        string[] suffixes = ["_files", ".files", "-Dateien", "_fichiers", "_bestanden", "_archivos", "_arquivos", "_файлы"];
        string[] pages = [".htm", ".html"];
        if (isDirectory)
        {
            foreach (var suffix in suffixes)
            {
                if (name.Length > suffix.Length && name.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
                {
                    foreach (var page in pages) yield return name[..^suffix.Length] + page;
                }
            }
            yield break;
        }
        var extension = Path.GetExtension(name);
        if (!pages.Contains(extension, StringComparer.OrdinalIgnoreCase)) yield break;
        var stem = name[..^extension.Length];
        foreach (var suffix in suffixes) yield return stem + suffix;
    }

    internal static string Verb(FastTransferKind kind) => kind == FastTransferKind.Move ? "移动" : "复制";

    internal static string FormatBytes(long bytes)
    {
        if (bytes < 1024) return $"{bytes} B";
        if (bytes < 1L << 20) return (bytes / 1024.0).ToString("0.#", CultureInfo.InvariantCulture) + " KB";
        if (bytes < 1L << 30) return (bytes / 1048576.0).ToString("0.#", CultureInfo.InvariantCulture) + " MB";
        return (bytes / 1073741824.0).ToString("0.##", CultureInfo.InvariantCulture) + " GB";
    }

    internal static int Percent(long done, long total)
        => total <= 0 ? 0 : (int)Math.Clamp(done * 100.0 / total, 0, 100);

    internal static string ProgressText(
        FastTransferKind kind, FastTransferPhase phase, bool paused,
        int doneItems, int totalItems, long doneWork, long totalWork, double bytesPerSecond)
    {
        var verb = Verb(kind);
        switch (phase)
        {
            case FastTransferPhase.Queued: return $"等待{verb}…";
            case FastTransferPhase.Scanning: return $"正在准备{verb}…";
            case FastTransferPhase.Fallback: return "剩余项目交给系统处理…";
            case FastTransferPhase.Cancelling: return $"正在取消{verb}…";
        }
        var head = paused ? $"已暂停{verb}" : $"正在{verb}";
        var text = $"{head} {Percent(doneWork, totalWork)}% · {doneItems:N0}/{totalItems:N0} 项";
        if (!paused && kind == FastTransferKind.Copy && bytesPerSecond >= 1 << 20)
        {
            text += $" · {FormatBytes((long)bytesPerSecond)}/s";
        }
        return text;
    }

    internal static string DoneText(FastTransferKind kind, int items, bool cancelled, TimeSpan elapsed)
    {
        var verb = Verb(kind);
        if (cancelled) return $"已取消{verb}，完成了 {items:N0} 项";
        return $"已{verb} {items:N0} 项，用时 {elapsed.TotalSeconds.ToString("0.0", CultureInfo.InvariantCulture)} 秒";
    }

    internal static string FolderName(string path)
    {
        var name = Path.GetFileName(path.TrimEnd('\\'));
        return string.IsNullOrEmpty(name) ? path : name;
    }
}

internal enum FastTransferPhase { Queued, Scanning, Running, Fallback, Cancelling }
