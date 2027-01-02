using System.Collections.Concurrent;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;

namespace FileTabs;

internal readonly record struct FastFileInfo(int Attributes, long Size, long Created, long Modified)
{
    internal bool IsDirectory => (Attributes & 0x10) != 0;
}

/// <summary>卷序列号加文件编号。同卷移动后保持不变。</summary>
internal readonly record struct FastFileId(uint Volume, ulong Index);

internal sealed record FastVolume(
    string Root, string Guid, FastDiskKind Kind,
    bool BlockRefcounting = false, string FileSystem = "NTFS", uint VolumeFlags = 0);

/// <summary>快速传输用到的 Win32 调用。写入类调用一律不覆盖已有目标。</summary>
internal static class FastTransferNative
{
    private const uint CopyFileFailIfExists = 0x1;
    private const uint CopyFileNoBuffering = 0x1000;
    internal static int UnbufferedAttempts;
    internal static int UnbufferedFallbacks;
    /// <summary>测试用：强制第一次 NO_BUFFERING 失败以覆盖回落路径。</summary>
    internal static bool ForceUnbufferedFailure;
    internal static int CloneAttempts;
    internal static int CloneFallbacks;
    /// <summary>测试用：强制块克隆失败以覆盖回落路径。</summary>
    internal static bool ForceCloneFailure;
    private const uint FsctlDuplicateExtentsToFile = 0x00098344;
    private const uint GenericRead = 0x80000000;
    private const uint GenericWrite = 0x40000000;
    private const uint CreateNew = 1;
    private const uint FileFlagBackupSemantics = 0x02000000;
    private const int ChunkFinished = 1;
    private const int CallbackContinue = 0;
    private const int CallbackCancel = 1;
    private const uint ShareAll = 0x7;
    private const uint OpenExisting = 3;
    private const uint OpenDirectoryNoFollow = 0x02000000 | 0x00200000;
    private const uint FileReadAttributes = 0x80;
    private const uint FileWriteAttributes = 0x100;
    private const uint FileListDirectory = 0x1;
    private const uint IoctlStorageQueryProperty = 0x2D1400;
    private const int FileIdBothDirectoryInfo = 10;
    private const int FileIdBothDirectoryRestartInfo = 11;

    // COPYFILE2_MESSAGE.Info.ChunkFinished.uliTotalBytesTransferred 的偏移。
    private static readonly int TotalBytesOffset = 8 + 8 + 2 * IntPtr.Size + 5 * 8;

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate int CopyProgress(IntPtr message, IntPtr context);

    private static readonly CopyProgress ProgressCallback = OnCopyProgress;
    private static readonly IntPtr ProgressPointer = Marshal.GetFunctionPointerForDelegate(ProgressCallback);

    [ThreadStatic] private static FastTransferJob? _job;
    [ThreadStatic] private static long _reported;

    /// <summary>路径已确认规范，加上前缀后长路径也能直接访问。</summary>
    private static string Native(string path) => path.Length < 240 ? path : @"\\?\" + path;

    internal static bool TryStat(string path, out FastFileInfo info)
    {
        if (GetFileAttributesExW(Native(path), 0, out var data))
        {
            info = new FastFileInfo((int)data.Attributes,
                ((long)data.SizeHigh << 32) | data.SizeLow, data.Created, data.Modified);
            return true;
        }
        info = default;
        return false;
    }

    /// <summary>只有明确不存在才返回 true；无权访问等不确定情况都算存在。</summary>
    internal static bool IsMissing(string path)
    {
        if (GetFileAttributesW(Native(path)) != uint.MaxValue) return false;
        return Marshal.GetLastPInvokeError() is 2 or 3;
    }

    internal static bool IsFixedDrive(string path) => GetDriveTypeW(path[..3]) == 3;

    internal static bool IsDirectory(string path)
    {
        var attributes = GetFileAttributesW(Native(path));
        return attributes != uint.MaxValue && (attributes & 0x10) != 0;
    }

    /// <summary>复制单个文件，目标已存在时失败。返回 HRESULT。</summary>
    internal static int CopyFile(
        string source, string target, FastTransferJob job, bool reportProgress, long size = 0,
        FastVolume? sourceVolume = null, FastVolume? targetVolume = null)
    {
        if (ShouldClone(sourceVolume, targetVolume, size)
            && TryCloneFile(source, target, size))
        {
            return 0;
        }

        var unbuffered = FastTransferLogic.UseUnbufferedCopy(size);
        var hr = CopyFileCore(source, target, job, reportProgress, unbuffered);
        if (hr >= 0 || !unbuffered || job.IsCancelled) return hr;

        Interlocked.Increment(ref UnbufferedFallbacks);
        TryDeletePartial(target);
        return CopyFileCore(source, target, job, reportProgress, unbuffered: false);
    }

    internal static bool ShouldClone(FastVolume? source, FastVolume? target, long size)
    {
        if (source is null || target is null || size <= 0) return false;
        if (!string.Equals(source.Guid, target.Guid, StringComparison.OrdinalIgnoreCase)) return false;
        return FastTransferLogic.CanBlockClone(target.FileSystem, target.VolumeFlags, sameVolume: true)
            && source.BlockRefcounting && target.BlockRefcounting;
    }

    private static bool TryCloneFile(string source, string target, long size)
    {
        Interlocked.Increment(ref CloneAttempts);
        if (ForceCloneFailure)
        {
            ForceCloneFailure = false;
            Interlocked.Increment(ref CloneFallbacks);
            return false;
        }

        // 普通 NTFS 绝不能走到这里；调用方必须先通过 ShouldClone。
        try
        {
            if (!GetDiskFreeSpaceW(Path.GetPathRoot(source)!, out var sectorsPerCluster, out var bytesPerSector, out _, out _))
            {
                Interlocked.Increment(ref CloneFallbacks);
                return false;
            }
            var cluster = (long)sectorsPerCluster * bytesPerSector;
            if (cluster <= 0 || size % cluster != 0)
            {
                Interlocked.Increment(ref CloneFallbacks);
                return false;
            }

            using var sourceHandle = CreateFileW(Native(source), GenericRead, ShareAll, IntPtr.Zero,
                OpenExisting, 0, IntPtr.Zero);
            if (sourceHandle.IsInvalid)
            {
                Interlocked.Increment(ref CloneFallbacks);
                return false;
            }
            using var targetHandle = CreateFileW(Native(target), GenericRead | GenericWrite, ShareAll, IntPtr.Zero,
                CreateNew, 0, IntPtr.Zero);
            if (targetHandle.IsInvalid)
            {
                Interlocked.Increment(ref CloneFallbacks);
                return false;
            }

            if (!SetFilePointerEx(targetHandle, size, out _, 0) || !SetEndOfFile(targetHandle))
            {
                TryDeletePartial(target);
                Interlocked.Increment(ref CloneFallbacks);
                return false;
            }

            const long maxChunk = 1L << 30; // 低于 4 GB 限制
            for (long offset = 0; offset < size; offset += maxChunk)
            {
                var chunk = Math.Min(maxChunk, size - offset);
                chunk -= chunk % cluster;
                if (chunk <= 0) break;
                var data = new DuplicateExtents
                {
                    SourceHandle = sourceHandle.DangerousGetHandle(),
                    SourceOffset = offset,
                    TargetOffset = offset,
                    ByteCount = chunk,
                };
                if (!DeviceIoControlDup(targetHandle, FsctlDuplicateExtentsToFile, ref data,
                        Marshal.SizeOf<DuplicateExtents>(), IntPtr.Zero, 0, out _, IntPtr.Zero))
                {
                    TryDeletePartial(target);
                    Interlocked.Increment(ref CloneFallbacks);
                    return false;
                }
            }

            CopyFileMetadata(source, target);
            return true;
        }
        catch (Exception)
        {
            TryDeletePartial(target);
            Interlocked.Increment(ref CloneFallbacks);
            return false;
        }
    }

    private static void CopyFileMetadata(string source, string target)
    {
        try
        {
            File.SetAttributes(target, File.GetAttributes(source));
            File.SetCreationTimeUtc(target, File.GetCreationTimeUtc(source));
            File.SetLastWriteTimeUtc(target, File.GetLastWriteTimeUtc(source));
            File.SetLastAccessTimeUtc(target, File.GetLastAccessTimeUtc(source));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    private static int CopyFileCore(
        string source, string target, FastTransferJob job, bool reportProgress, bool unbuffered)
    {
        if (unbuffered)
        {
            Interlocked.Increment(ref UnbufferedAttempts);
            if (ForceUnbufferedFailure)
            {
                ForceUnbufferedFailure = false;
                return unchecked((int)0x80070057); // E_INVALIDARG：模拟对齐或卷不支持
            }
        }

        var parameters = new CopyParameters
        {
            Size = (uint)Marshal.SizeOf<CopyParameters>(),
            Flags = CopyFileFailIfExists | (unbuffered ? CopyFileNoBuffering : 0),
            Cancel = job.CancelFlag,
            Progress = reportProgress ? ProgressPointer : IntPtr.Zero,
        };
        if (!reportProgress) return CopyFile2(Native(source), Native(target), ref parameters);

        _job = job;
        _reported = 0;
        try
        {
            return CopyFile2(Native(source), Native(target), ref parameters);
        }
        finally
        {
            job.AddBytes(-_reported);
            _job = null;
            _reported = 0;
        }
    }

    private static void TryDeletePartial(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.SetAttributes(path, FileAttributes.Normal);
                File.Delete(path);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    private static int OnCopyProgress(IntPtr message, IntPtr context)
    {
        try
        {
            if (_job is not { } job) return CallbackContinue;
            if (Marshal.ReadInt32(message) == ChunkFinished)
            {
                var total = Marshal.ReadInt64(message, TotalBytesOffset);
                if (total > _reported)
                {
                    job.AddBytes(total - _reported);
                    _reported = total;
                }
            }
            return job.WaitWhilePaused() ? CallbackContinue : CallbackCancel;
        }
        catch (Exception)
        {
            // 异常不能穿过原生栈。
            return CallbackContinue;
        }
    }

    /// <summary>同卷改名。不带 REPLACE_EXISTING 和 COPY_ALLOWED。</summary>
    internal static bool Move(string source, string target) => MoveFileExW(Native(source), Native(target), 0);

    internal static bool CreateFolder(string template, string target)
        => CreateDirectoryExW(Native(template), Native(target), IntPtr.Zero);

    internal static bool RemoveEmptyFolder(string path) => RemoveDirectoryW(Native(path));

    internal static void SetFolderModified(string path, long modified)
    {
        using var handle = CreateFileW(Native(path), FileWriteAttributes, ShareAll, IntPtr.Zero,
            OpenExisting, OpenDirectoryNoFollow, IntPtr.Zero);
        if (!handle.IsInvalid) SetFileTime(handle, IntPtr.Zero, IntPtr.Zero, ref modified);
    }

    internal static long FreeSpace(string folder)
        => GetDiskFreeSpaceExW(folder.EndsWith('\\') ? folder : folder + "\\", out var free, out _, out _)
            ? (long)Math.Min(free, long.MaxValue)
            : -1;

    /// <summary>解析后的真实路径（展开 8.3 短名）和文件编号。</summary>
    internal static bool TryResolve(string path, out string resolved, out FastFileId id)
    {
        resolved = "";
        id = default;
        using var handle = Open(path, FileReadAttributes);
        if (handle.IsInvalid || !GetFileInformationByHandle(handle, out var info)) return false;
        id = new FastFileId(info.Volume, ((ulong)info.IndexHigh << 32) | info.IndexLow);
        var buffer = new StringBuilder(512);
        var length = GetFinalPathNameByHandleW(handle, buffer, (uint)buffer.Capacity, 0);
        if (length >= buffer.Capacity)
        {
            buffer = new StringBuilder((int)length + 1);
            length = GetFinalPathNameByHandleW(handle, buffer, (uint)buffer.Capacity, 0);
        }
        if (length == 0 || length >= buffer.Capacity) return false;
        var text = buffer.ToString();
        if (!text.StartsWith(@"\\?\", StringComparison.Ordinal)) return false;
        text = text[4..];
        if (!FastTransferLogic.IsDrivePath(text)) return false;
        resolved = FastTransferLogic.Normalize(text);
        return true;
    }

    internal static FastFileId? IdOf(string path)
    {
        using var handle = Open(path, FileReadAttributes);
        if (handle.IsInvalid || !GetFileInformationByHandle(handle, out var info)) return null;
        return new FastFileId(info.Volume, ((ulong)info.IndexHigh << 32) | info.IndexLow);
    }

    /// <summary>一次列目录拿到所需条目的文件编号，避免逐个打开文件。</summary>
    internal static Dictionary<string, FastFileId> IdsIn(string folder, HashSet<string> names)
    {
        var result = new Dictionary<string, FastFileId>(names.Count, StringComparer.OrdinalIgnoreCase);
        using var handle = Open(folder, FileListDirectory | FileReadAttributes);
        if (handle.IsInvalid || !GetFileInformationByHandle(handle, out var info)) return result;

        var buffer = Marshal.AllocHGlobal(64 * 1024);
        try
        {
            var infoClass = FileIdBothDirectoryRestartInfo;
            while (result.Count < names.Count
                && GetFileInformationByHandleEx(handle, infoClass, buffer, 64 * 1024))
            {
                infoClass = FileIdBothDirectoryInfo;
                var offset = 0;
                while (true)
                {
                    var entry = buffer + offset;
                    var nameBytes = Marshal.ReadInt32(entry, 60);
                    var name = Marshal.PtrToStringUni(entry + 104, nameBytes / 2);
                    if (names.Contains(name))
                    {
                        result[name] = new FastFileId(info.Volume, (ulong)Marshal.ReadInt64(entry, 96));
                    }
                    var next = Marshal.ReadInt32(entry, 0);
                    if (next == 0) break;
                    offset += next;
                }
            }
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
        return result;
    }

    private static SafeFileHandle Open(string path, uint access)
        => CreateFileW(Native(path), access, ShareAll, IntPtr.Zero, OpenExisting, OpenDirectoryNoFollow, IntPtr.Zero);

    internal static void NotifyFolderChanged(string folder) => SHChangeNotify(0x1000, 0x0005, folder, IntPtr.Zero);

    // ---------- 磁盘 ----------

    private static readonly ConcurrentDictionary<string, FastDiskKind> DiskKinds = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>本地固定 NTFS 固态盘。subst、USB、机械盘和识别不了的盘都返回 null。</summary>
    internal static FastVolume? ProbeVolume(string path)
    {
        var root = char.ToUpperInvariant(path[0]) + @":\";
        if (!IsFixedDrive(root)) return null;

        var buffer = new StringBuilder(1024);
        if (QueryDosDeviceW(root[..2], buffer, buffer.Capacity) == 0) return null;
        var device = buffer.ToString();
        if (!device.StartsWith(@"\Device\", StringComparison.OrdinalIgnoreCase)) return null;

        buffer.Clear();
        if (!GetVolumeNameForVolumeMountPointW(root, buffer, buffer.Capacity)) return null;
        var guid = buffer.ToString();

        var fileSystem = new StringBuilder(64);
        if (!GetVolumeInformationW(root, null, 0, out _, out _, out var flags, fileSystem, fileSystem.Capacity)) return null;
        var fs = fileSystem.ToString();
        var refs = string.Equals(fs, "ReFS", StringComparison.OrdinalIgnoreCase);
        if (!refs && !string.Equals(fs, "NTFS", StringComparison.OrdinalIgnoreCase)) return null;

        var kind = DiskKinds.GetOrAdd(guid, static (_, drive) => ProbeDisk(drive), root[..2]);
        if (kind == FastDiskKind.Unsupported) return null;
        var clone = refs && FastTransferLogic.CanBlockClone(fs, flags, sameVolume: true);
        return new FastVolume(root, guid, kind, clone, fs, flags);
    }

    private static FastDiskKind ProbeDisk(string drive)
    {
        using var handle = CreateFileW(@"\\.\" + drive, 0, ShareAll, IntPtr.Zero, OpenExisting, 0, IntPtr.Zero);
        if (handle.IsInvalid) return FastDiskKind.Unsupported;

        var output = new byte[1024];
        // StorageDeviceProperty
        if (!QueryStorage(handle, 0, output, out var returned) || returned < 32) return FastDiskKind.Unsupported;
        var removable = output[10] != 0;
        var bus = BitConverter.ToInt32(output, 28);
        Array.Clear(output);
        // StorageDeviceSeekPenaltyProperty
        if (!QueryStorage(handle, 7, output, out returned) || returned < 9) return FastDiskKind.Unsupported;
        return FastTransferLogic.ClassifyDisk(bus, removable, output[8] != 0);
    }

    private static bool QueryStorage(SafeFileHandle handle, int property, byte[] output, out int returned)
    {
        var query = new byte[12];
        BitConverter.TryWriteBytes(query, property);
        return DeviceIoControl(handle, IoctlStorageQueryProperty, query, query.Length,
            output, output.Length, out returned, IntPtr.Zero);
    }

    /// <summary>OneDrive 等同步盘的根目录。系统会对普通进程隐藏这些目录的重解析属性。</summary>
    internal static List<string> CloudRoots()
    {
        var roots = new List<string>();
        foreach (var name in new[] { "OneDrive", "OneDriveConsumer", "OneDriveCommercial" })
        {
            if (Environment.GetEnvironmentVariable(name) is { Length: > 3 } value) roots.Add(value);
        }
        try
        {
            using var manager = Registry.LocalMachine.OpenSubKey(
                @"SOFTWARE\Microsoft\Windows\CurrentVersion\Explorer\SyncRootManager");
            if (manager is null) return roots;
            foreach (var provider in manager.GetSubKeyNames())
            {
                using var users = manager.OpenSubKey(provider + @"\UserSyncRoots");
                if (users is null) continue;
                foreach (var user in users.GetValueNames())
                {
                    if (users.GetValue(user) is string { Length: > 3 } value) roots.Add(value);
                }
            }
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException)
        {
        }
        return roots;
    }

    /// <summary>Windows、Program Files 和已知的用户文件夹。</summary>
    internal static (List<string> Protected, List<string> Known) SystemFolders()
    {
        var guarded = new List<string>();
        var known = new List<string>();
        void Add(List<string> list, Environment.SpecialFolder folder)
        {
            var path = Environment.GetFolderPath(folder, Environment.SpecialFolderOption.DoNotVerify);
            if (path.Length > 3) list.Add(path);
        }
        Add(guarded, Environment.SpecialFolder.Windows);
        Add(guarded, Environment.SpecialFolder.ProgramFiles);
        Add(guarded, Environment.SpecialFolder.ProgramFilesX86);
        Add(guarded, Environment.SpecialFolder.CommonApplicationData);
        Add(known, Environment.SpecialFolder.UserProfile);
        Add(known, Environment.SpecialFolder.DesktopDirectory);
        Add(known, Environment.SpecialFolder.MyDocuments);
        Add(known, Environment.SpecialFolder.MyMusic);
        Add(known, Environment.SpecialFolder.MyPictures);
        Add(known, Environment.SpecialFolder.MyVideos);
        Add(known, Environment.SpecialFolder.ApplicationData);
        Add(known, Environment.SpecialFolder.LocalApplicationData);
        var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (profile.Length > 3) known.Add(Path.Combine(profile, "Downloads"));
        return (guarded, known);
    }

    // ---------- interop ----------

    [StructLayout(LayoutKind.Sequential)]
    private struct CopyParameters
    {
        public uint Size;
        public uint Flags;
        public IntPtr Cancel;
        public IntPtr Progress;
        public IntPtr Context;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DuplicateExtents
    {
        public IntPtr SourceHandle;
        public long SourceOffset;
        public long TargetOffset;
        public long ByteCount;
    }

    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    private struct AttributeData
    {
        public uint Attributes;
        public long Created;
        public long Accessed;
        public long Modified;
        public uint SizeHigh;
        public uint SizeLow;
    }

    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    private struct HandleInfo
    {
        public uint Attributes;
        public long Created;
        public long Accessed;
        public long Modified;
        public uint Volume;
        public uint SizeHigh;
        public uint SizeLow;
        public uint Links;
        public uint IndexHigh;
        public uint IndexLow;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int CopyFile2(string source, string target, ref CopyParameters parameters);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern bool MoveFileExW(string source, string target, uint flags);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern bool CreateDirectoryExW(string template, string target, IntPtr security);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern bool RemoveDirectoryW(string path);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern bool GetFileAttributesExW(string path, int level, out AttributeData data);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern uint GetFileAttributesW(string path);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern uint GetDriveTypeW(string root);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern bool GetDiskFreeSpaceExW(string path, out ulong free, out ulong total, out ulong totalFree);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern bool GetDiskFreeSpaceW(
        string root, out uint sectorsPerCluster, out uint bytesPerSector,
        out uint freeClusters, out uint totalClusters);

    [DllImport("kernel32.dll")]
    private static extern bool SetFilePointerEx(SafeFileHandle handle, long distance, out long newPointer, uint method);

    [DllImport("kernel32.dll")]
    private static extern bool SetEndOfFile(SafeFileHandle handle);

    [DllImport("kernel32.dll", EntryPoint = "DeviceIoControl")]
    private static extern bool DeviceIoControlDup(
        SafeFileHandle handle, uint code, ref DuplicateExtents input, int inputSize,
        IntPtr output, int outputSize, out int returned, IntPtr overlapped);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern SafeFileHandle CreateFileW(
        string path, uint access, uint share, IntPtr security, uint disposition, uint flags, IntPtr template);

    [DllImport("kernel32.dll")]
    private static extern bool SetFileTime(SafeFileHandle handle, IntPtr created, IntPtr accessed, ref long modified);

    [DllImport("kernel32.dll")]
    private static extern bool GetFileInformationByHandle(SafeFileHandle handle, out HandleInfo info);

    [DllImport("kernel32.dll")]
    private static extern bool GetFileInformationByHandleEx(SafeFileHandle handle, int infoClass, IntPtr buffer, int size);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern uint GetFinalPathNameByHandleW(SafeFileHandle handle, StringBuilder buffer, uint length, uint flags);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern uint QueryDosDeviceW(string device, StringBuilder target, int length);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern bool GetVolumeNameForVolumeMountPointW(string root, StringBuilder name, int length);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern bool GetVolumeInformationW(
        string root, StringBuilder? name, int nameLength, out uint serial, out uint maxComponent,
        out uint flags, StringBuilder fileSystem, int fileSystemLength);

    [DllImport("kernel32.dll")]
    private static extern bool DeviceIoControl(
        SafeFileHandle handle, uint code, byte[] input, int inputSize,
        byte[] output, int outputSize, out int returned, IntPtr overlapped);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern void SHChangeNotify(int eventId, uint flags, string item1, IntPtr item2);
}
