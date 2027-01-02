using System.IO;
using System.Runtime.InteropServices;
using System.Threading;

namespace FileTabs;

/// <summary>
/// Copy/delete through IFileOperation, the shell API Explorer itself uses.
/// Doing the work in the shell keeps overwrite prompts, the progress dialog,
/// the Recycle Bin path and Ctrl+Z undo identical to a native window; plain
/// File.Delete would bypass all of that.
/// </summary>
public static class ShellFileOperations
{
    // FOF_ALLOWUNDO keeps deletes recoverable; FOF_NOCONFIRMMKDIR skips the
    // "destination folder does not exist, create it?" prompt.
    private const uint FOF_ALLOWUNDO = 0x0040;
    private const uint FOF_NOCONFIRMMKDIR = 0x0200;
    // FOFX_RECYCLEONDELETE (Windows 8+) forces the Recycle Bin instead of a
    // permanent delete for items the shell would otherwise unlink directly.
    private const uint FOFX_RECYCLEONDELETE = 0x00080000;

    private static readonly Guid FileOperationClsid =
        new("3AD05575-8857-4850-9277-11B85BDB8E09");

    /// <summary>
    /// 写操作成功后统一失效两个读取缓存。以前这一步只在 MainWindow 的
    /// RunShellOperation 里做，扩展中心（批量重命名 / 目录清理）直接调本类，
    /// 于是改名或删除后地址栏补全还有 5 秒的旧名单、状态栏大小有 30 秒的
    /// 旧数字。放到操作本体上，新增调用点就不会再漏。
    /// </summary>
    internal static void InvalidateReadCaches()
    {
        FolderSizeCache.Invalidate(null);
        DirectoryListingCache.Invalidate(null);
        LocalSearchScanCache.Invalidate();
    }

    internal static FileOperationTracker Tracker { get; } = new();

    // 后台 STA 线程自己没有活动窗口，所属窗口由发起操作的线程传入。
    [ThreadStatic] private static IntPtr? _ownerOverride;

    public static void Copy(IReadOnlyList<string> sources, string destinationFolder)
        => Run(sources, destinationFolder, delete: false, move: false);

    public static Task CopyAsync(IReadOnlyList<string> sources, string destinationFolder)
        => FastTransferService.Current is { } fast && sources.Count > 0
            ? fast.RunAsync(FastTransferKind.Copy, sources, destinationFolder, CaptureOwnerWindow())
            : RunOnStaThread(() => Copy(sources, destinationFolder));

    /// <summary>
    /// 剪切粘贴的"移动"半程。走 IFileOperation.MoveItem 而不是 File.Move，
    /// 让撤销栈和资源管理器行为保持一致；FOF_ALLOWUNDO 保证移动可撤销。
    /// </summary>
    public static void Move(IReadOnlyList<string> sources, string destinationFolder)
        => Run(sources, destinationFolder, delete: false, move: true);

    public static Task MoveAsync(IReadOnlyList<string> sources, string destinationFolder)
        => FastTransferService.Current is { } fast && sources.Count > 0
            ? fast.RunAsync(FastTransferKind.Move, sources, destinationFolder, CaptureOwnerWindow())
            : RunOnStaThread(() => Move(sources, destinationFolder));

    // FOF_WANTNUKEWARNING：放不进回收站、将被永久删除时先警告。
    private const uint FOF_WANTNUKEWARNING = 0x4000;

    /// <summary>快速传输回退用：多个目标目录合进同一次系统操作。</summary>
    internal static Task TransferWithShellAsync(
        FastTransferKind kind, IReadOnlyList<(IReadOnlyList<string> Sources, string Destination)> batches, IntPtr owner)
        => RunOnStaThread(() =>
        {
            var move = kind == FastTransferKind.Move;
            if (batches.Count == 1) Run(batches[0].Sources, batches[0].Destination, delete: false, move, notify: false);
            else RunBatches(batches, move);
        }, owner);

    /// <summary>撤销快速复制：副本进回收站，无法回收时由系统警告。</summary>
    internal static Task RecycleForUndoAsync(IReadOnlyList<string> sources, IntPtr owner)
        => RunOnStaThread(() => Run(sources, null, delete: true, move: false,
            notify: false, extraFlags: FOF_WANTNUKEWARNING), owner);

    /// <summary>测速对照：不弹界面、不进撤销栈。</summary>
    internal static Task CopySilentlyAsync(string source, string destinationFolder)
    {
        // 机械盘现由快速传输以 1-2 线程顺序策略处理，不再整批回退系统引擎。
        if (Directory.Exists(source)
            && FastTransferNative.ProbeVolume(source) is { Kind: FastDiskKind.Hdd } hdd)
        {
            return CopyHddSilentlyAsync(source, destinationFolder, hdd);
        }
        return RunOnStaThread(() =>
        {
            const uint silent = 0x0004 | 0x0010 | 0x0400;
            var operation = (IFileOperation)Activator.CreateInstance(Type.GetTypeFromCLSID(FileOperationClsid)!)!;
            var from = CreateItem(source);
            var to = CreateItem(destinationFolder);
            try
            {
                ThrowIfFailed(operation.SetOperationFlags(silent | FOF_NOCONFIRMMKDIR));
                ThrowIfFailed(operation.CopyItem(from, to, null, IntPtr.Zero));
                ThrowIfPerformFailed(operation.PerformOperations());
            }
            finally
            {
                Marshal.ReleaseComObject(from);
                Marshal.ReleaseComObject(to);
                Marshal.ReleaseComObject(operation);
            }
        }, IntPtr.Zero);
    }

    private static Task CopyHddSilentlyAsync(string source, string destinationFolder, FastVolume hdd)
    {
        var options = new FastTransferOptions
        {
            Threads = FastTransferLogic.ThreadsFor(hdd.Kind, Environment.ProcessorCount),
            CheckSystemFolders = false,
            ProbeVolume = _ => hdd,
        };
        var job = new FastTransferJob(FastTransferKind.Copy, destinationFolder);
        try
        {
            var plan = FastTransferEngine.TryPlan(
                    FastTransferKind.Copy, [source], destinationFolder, job, options, out var reason)
                ?? throw new IOException($"快速传输未接管机械盘复制：{reason}");
            var result = FastTransferEngine.Execute(plan, job, options);
            if (result.Aborted || result.Cancelled || result.Leftovers.Count > 0
                || result.Completed != plan.ItemCount)
            {
                throw new IOException($"快速传输未完成机械盘复制：{result.Completed}/{plan.ItemCount} 项");
            }
            return Task.CompletedTask;
        }
        finally
        {
            job.Release();
        }
    }

    private static void NoteMutation() => FastTransferService.Current?.NoteOtherMutation();

    private static void RunBatches(
        IReadOnlyList<(IReadOnlyList<string> Sources, string Destination)> batches, bool move)
    {
        var operation = (IFileOperation)Activator.CreateInstance(
            Type.GetTypeFromCLSID(FileOperationClsid)!)!;
        try
        {
            ThrowIfFailed(operation.SetOperationFlags(FOF_ALLOWUNDO | FOF_NOCONFIRMMKDIR));
            ThrowIfFailed(operation.SetOwnerWindow(_ownerOverride ?? GetActiveWindow()));
            foreach (var (sources, folder) in batches)
            {
                var destination = CreateItem(folder);
                try
                {
                    foreach (var source in sources)
                    {
                        var item = CreateItem(source);
                        try
                        {
                            ThrowIfFailed(move
                                ? operation.MoveItem(item, destination, null, IntPtr.Zero)
                                : operation.CopyItem(item, destination, null, IntPtr.Zero));
                        }
                        finally
                        {
                            Marshal.ReleaseComObject(item);
                        }
                    }
                }
                finally
                {
                    Marshal.ReleaseComObject(destination);
                }
            }
            ThrowIfPerformFailed(operation.PerformOperations());
            ThrowIfFailed(operation.GetAnyOperationsAborted(out var aborted));
            if (aborted) throw new OperationCanceledException();
            InvalidateReadCaches();
        }
        finally
        {
            Marshal.ReleaseComObject(operation);
        }
    }

    /// <summary>
    /// 删除到回收站。开着快速回收站时逐个尝试本地固定 NTFS 快路径，
    /// 成功的不再交给 shell；不满足条件、回收站满/策略禁用或任何异常
    /// 的项原样留在 sources，继续走 IFileOperation 的原有交互。绝不把
    /// 已经搬走的项再当原路径删除。
    ///
    /// 快速回收的目录统计/回收站配额扫描放在后台线程（TryRecycleAsync），
    /// 删除大目录时 UI 线程不会被阻塞；回退的 IFileOperation 在独立 STA
    /// 线程上执行。
    /// </summary>
    public static async Task DeleteToRecycleBinAsync(
        IReadOnlyList<string> sources, CancellationToken cancellationToken = default)
    {
        if (sources.Count == 0) return;
        NoteMutation();
        if (!AppSettings.Current.FastRecycleEnabled)
        {
            Run(sources, null, delete: true, move: false);
            return;
        }

        var owner = CaptureOwnerWindow();
        Tracker.Begin();
        try
        {
            // 整批共用一次回收站校验；写 $I 或搬移失败的项仍在原位，回退 shell。
            var remaining = await FastRecycleBin.RecycleBatchAsync(sources, cancellationToken)
                .ConfigureAwait(true);
            if (remaining.Count > 0)
            {
                await RunOnStaThread(() => Run(remaining, null, delete: true, move: false), owner)
                    .ConfigureAwait(true);
            }
        }
        finally
        {
            Tracker.End();
        }
    }

    /// <summary>同 <see cref="DeleteToRecycleBinAsync"/>，但任何情况下都不占用调用线程。</summary>
    internal static Task DeleteToRecycleBinInBackgroundAsync(IReadOnlyList<string> sources, IntPtr owner)
        => AppSettings.Current.FastRecycleEnabled
            ? DeleteToRecycleBinAsync(sources)
            : RunOnStaThread(() => Run(sources, null, delete: true, move: false), owner);

    /// <summary>
    /// 判断剪贴板 "Preferred DropEffect" 的整数值是否表示剪切。
    /// 只有 MOVE(2) 算剪切；COPY(1)、LINK(4) 及组合值(5) 都按复制处理。
    /// 粘贴端必须读回这个值，否则剪切永远退化成复制、源文件不删。
    /// </summary>
    public static bool IsCutDropEffect(int dropEffect)
        => (dropEffect & 2) == 2 && (dropEffect & 1) == 0;

    /// <summary>
    /// 同一路径判断（大小写不敏感、忽略结尾分隔符），用于"剪切后把文件
    /// 移动回它所在目录"这类无意义操作的早退判断。
    /// </summary>
    public static bool IsSamePath(string? left, string? right)
        => string.Equals(
            left?.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar),
            right?.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar),
            StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Rename a single shell item. Going through IFileOperation instead of
    /// File.Move keeps collision prompts, the undo stack and shell change
    /// notifications identical to a native Explorer rename.
    /// </summary>
    public static Task RenameAsync(string source, string newName)
        => RunOnStaThread(() => Rename(source, newName));

    public static void Rename(string source, string newName)
    {
        NoteMutation();
        var operation = (IFileOperation)Activator.CreateInstance(
            Type.GetTypeFromCLSID(FileOperationClsid)!)!;
        try
        {
            ThrowIfFailed(operation.SetOperationFlags(FOF_ALLOWUNDO));
            ThrowIfFailed(operation.SetOwnerWindow(_ownerOverride ?? GetActiveWindow()));
            var item = CreateItem(source);
            try
            {
                ThrowIfFailed(operation.RenameItem(item, newName, IntPtr.Zero));
                ThrowIfPerformFailed(operation.PerformOperations());
                ThrowIfFailed(operation.GetAnyOperationsAborted(out var aborted));
                if (aborted) throw new OperationCanceledException();
                InvalidateReadCaches();
            }
            finally
            {
                Marshal.ReleaseComObject(item);
            }
        }
        finally
        {
            Marshal.ReleaseComObject(operation);
        }
    }

    /// <summary>
    /// 批量重命名：互不依赖的项放进同一个 IFileOperation，只提交一次。
    /// 返回与 <paramref name="renames"/> 一一对应的结果，null 表示成功。
    /// 必须在 STA 线程上调用。
    /// </summary>
    public static Exception?[] RenameBatch(IReadOnlyList<(string Source, string NewName)> renames)
    {
        var outcomes = new Exception?[renames.Count];
        if (renames.Count == 0) return outcomes;

        if (renames.Count == 1 || !AreIndependentRenames(renames))
        {
            for (var index = 0; index < renames.Count; index++)
            {
                outcomes[index] = TryRename(renames[index].Source, renames[index].NewName);
            }
            return outcomes;
        }

        NoteMutation();
        var queued = new List<int>(renames.Count);
        Exception? failure = null;
        var operation = (IFileOperation)Activator.CreateInstance(
            Type.GetTypeFromCLSID(FileOperationClsid)!)!;
        try
        {
            ThrowIfFailed(operation.SetOperationFlags(FOF_ALLOWUNDO));
            ThrowIfFailed(operation.SetOwnerWindow(_ownerOverride ?? GetActiveWindow()));
            for (var index = 0; index < renames.Count; index++)
            {
                try
                {
                    var item = CreateItem(renames[index].Source);
                    try
                    {
                        ThrowIfFailed(operation.RenameItem(item, renames[index].NewName, IntPtr.Zero));
                        queued.Add(index);
                    }
                    finally
                    {
                        Marshal.ReleaseComObject(item);
                    }
                }
                catch (Exception ex) when (IsRenameFailure(ex))
                {
                    outcomes[index] = ex;
                }
            }

            if (queued.Count > 0)
            {
                try
                {
                    ThrowIfPerformFailed(operation.PerformOperations());
                    ThrowIfFailed(operation.GetAnyOperationsAborted(out var aborted));
                    if (aborted) failure = new OperationCanceledException();
                }
                catch (Exception ex) when (IsRenameFailure(ex))
                {
                    failure = ex;
                }
            }
        }
        finally
        {
            Marshal.ReleaseComObject(operation);
            // 部分成功时磁盘同样变了，缓存一律失效。
            InvalidateReadCaches();
        }

        // 整批提交只给一个总结果；各项互不依赖，按磁盘上的实际名称逐项核对。
        foreach (var index in queued)
        {
            var (source, newName) = renames[index];
            if (WasRenamed(source, newName)) continue;
            outcomes[index] = failure ?? new IOException("未能完成重命名");
        }
        return outcomes;
    }

    private static Exception? TryRename(string source, string newName)
    {
        try
        {
            Rename(source, newName);
            return null;
        }
        catch (Exception ex) when (IsRenameFailure(ex))
        {
            return ex;
        }
    }

    private static bool IsRenameFailure(Exception ex)
        => ex is IOException or UnauthorizedAccessException
            or COMException or OperationCanceledException or InvalidOperationException;

    /// <summary>
    /// 合并提交要求各项互不影响：目标不与任何源或其他目标重合，
    /// 也没有某一项位于另一项之内。否则按原顺序逐项执行。
    /// </summary>
    internal static bool AreIndependentRenames(IReadOnlyList<(string Source, string NewName)> renames)
    {
        var sources = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var targets = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var parents = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (source, newName) in renames)
        {
            var parent = Path.GetDirectoryName(source);
            if (string.IsNullOrEmpty(parent) || !sources.Add(source)) return false;
            var target = Path.Combine(parent, newName);
            if (!targets.Add(target)) return false;
            parents.Add(parent);
        }

        foreach (var (source, newName) in renames)
        {
            var target = Path.Combine(Path.GetDirectoryName(source)!, newName);
            if (sources.Contains(target) && !string.Equals(source, target, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }
        }

        foreach (var parent in parents)
        {
            for (var current = parent; !string.IsNullOrEmpty(current); current = Path.GetDirectoryName(current))
            {
                if (sources.Contains(current) || targets.Contains(current)) return false;
            }
        }
        return true;
    }

    private static bool WasRenamed(string source, string newName)
    {
        var parent = Path.GetDirectoryName(source) ?? "";
        var target = Path.Combine(parent, newName);
        if (!string.Equals(source, target, StringComparison.OrdinalIgnoreCase))
        {
            return Path.Exists(target) && !Path.Exists(source);
        }

        // 仅大小写变化：两个路径都"存在"，要看磁盘上的实际写法。
        try
        {
            var actual = Directory.EnumerateFileSystemEntries(parent, newName).FirstOrDefault();
            return actual is not null
                && string.Equals(Path.GetFileName(actual), newName, StringComparison.Ordinal);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return false;
        }
    }

    /// <summary>
    /// IFileOperation 需要 STA。放到独立 STA 线程上执行，UI 线程在等待期间
    /// 仍能切换标签、拖动窗口；系统自己的进度框与覆盖确认保持不变。
    /// </summary>
    internal static Task RunOnStaThread(Action action, IntPtr? owner = null)
    {
        var ownerWindow = owner ?? CaptureOwnerWindow();
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            Exception? failure = null;
            _ownerOverride = ownerWindow;
            try
            {
                action();
            }
            catch (Exception ex)
            {
                failure = ex;
            }
            Tracker.End();
            if (failure is null) completion.SetResult();
            else completion.SetException(failure);
        })
        {
            // 退出前由 MainWindow 根据 Tracker 询问用户，避免静默中断。
            IsBackground = true,
            Name = "FileTabs.ShellFileOperation",
        };
        thread.SetApartmentState(ApartmentState.STA);
        Tracker.Begin();
        try
        {
            thread.Start();
        }
        catch
        {
            Tracker.End();
            throw;
        }
        return completion.Task;
    }

    /// <summary>在发起操作的线程上取所属窗口；没有活动窗口时退回主窗口。</summary>
    private static IntPtr CaptureOwnerWindow()
    {
        var active = GetActiveWindow();
        if (active != IntPtr.Zero) return active;
        var app = System.Windows.Application.Current;
        if (app is null || !app.Dispatcher.CheckAccess()) return IntPtr.Zero;
        return app.MainWindow is { IsVisible: true } main
            ? new System.Windows.Interop.WindowInteropHelper(main).Handle
            : IntPtr.Zero;
    }

    private static void Run(IReadOnlyList<string> sources, string? destinationFolder,
        bool delete, bool move, bool notify = true, uint extraFlags = 0)
    {
        if (sources.Count == 0) return;
        if (notify) NoteMutation();

        var operation = (IFileOperation)Activator.CreateInstance(
            Type.GetTypeFromCLSID(FileOperationClsid)!)!;
        try
        {
            var flags = FOF_ALLOWUNDO | FOF_NOCONFIRMMKDIR | extraFlags;
            if (delete) flags |= FOFX_RECYCLEONDELETE;
            ThrowIfFailed(operation.SetOperationFlags(flags));
            ThrowIfFailed(operation.SetOwnerWindow(_ownerOverride ?? GetActiveWindow()));

            var destination = destinationFolder is null ? null : CreateItem(destinationFolder);
            try
            {
                foreach (var source in sources)
                {
                    var item = CreateItem(source);
                    try
                    {
                        // Skipping the omitted "advise" sink (null) is valid:
                        // the shell then uses its standard progress UI.
                        // move 与 copy 共用同一条提交路径，只在入队这一处分叉。
                        ThrowIfFailed(delete
                            ? operation.DeleteItem(item, IntPtr.Zero)
                            : move
                                ? operation.MoveItem(item, destination!, null, IntPtr.Zero)
                                : operation.CopyItem(item, destination!, null, IntPtr.Zero));
                    }
                    finally
                    {
                        Marshal.ReleaseComObject(item);
                    }
                }

                ThrowIfPerformFailed(operation.PerformOperations());
                ThrowIfFailed(operation.GetAnyOperationsAborted(out var aborted));
                // A dismissed overwrite prompt is a normal outcome, not a
                // crash: the caller must not claim success.
                if (aborted) throw new OperationCanceledException();
                InvalidateReadCaches();
            }
            finally
            {
                if (destination is not null) Marshal.ReleaseComObject(destination);
            }
        }
        finally
        {
            Marshal.ReleaseComObject(operation);
        }
    }

    private const int CopyEngineUserCancelled = unchecked((int)0x80270000);
    private const int ErrorCancelled = unchecked((int)0x800704C7);

    /// <summary>用户在覆盖确认或进度框里取消时，PerformOperations 会直接返回取消码。</summary>
    internal static void ThrowIfPerformFailed(int hr)
    {
        if (hr is CopyEngineUserCancelled or ErrorCancelled) throw new OperationCanceledException();
        ThrowIfFailed(hr);
    }

    private static void ThrowIfFailed(int hr)
    {
        if (hr < 0) Marshal.ThrowExceptionForHR(hr);
    }

    private static IShellItem CreateItem(string path)
    {
        var iid = typeof(IShellItem).GUID;
        ThrowIfFailed(SHCreateItemFromParsingName(path, IntPtr.Zero, ref iid, out var item));
        return item!;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = true)]
    private static extern int SHCreateItemFromParsingName(
        string path, IntPtr bindContext, ref Guid riid, out IShellItem? shellItem);

    [DllImport("user32.dll")]
    private static extern IntPtr GetActiveWindow();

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
}
