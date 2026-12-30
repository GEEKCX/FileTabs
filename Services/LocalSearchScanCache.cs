using System.IO;
using Timer = System.Threading.Timer;

namespace FileTabs;

/// <summary>
/// 保留最近一次本地搜索读到的目录树，供接下来的按键和筛选切换复用。
/// 只保留一棵树；被取消或触顶的扫描留下已读完的目录，下一次接着读。
/// 文件系统监视发现增删改名、文件操作、刷新或超时都会让它作废。
/// </summary>
internal static class LocalSearchScanCache
{
    internal const int MaxEntries = 300_000;
    private static readonly TimeSpan Ttl = TimeSpan.FromSeconds(30);

    private static readonly object Gate = new();
    private static Slot? _slot;

    private sealed class Slot
    {
        public required string Root { get; init; }
        public required bool IncludeHidden { get; init; }
        public required LocalDirectorySearchService.ScanTree Tree { get; init; }
        public readonly SemaphoreSlim Owner = new(1, 1);
        public FileSystemWatcher? Watcher;
        public Timer? Expiry;
        public readonly long CreatedAt = Environment.TickCount64;
        public volatile bool Stale;
        private readonly Dictionary<string, bool> _ignored = new(StringComparer.OrdinalIgnoreCase);

        public bool Usable => !Stale && Environment.TickCount64 - CreatedAt < Ttl.TotalMilliseconds;

        public void OnChanged(string? relative)
        {
            if (Stale) return;
            if (!IncludeHidden && relative is not null && IsUnderHiddenTopFolder(relative)) return;
            Stale = true;
        }

        // AppData 这类隐藏目录一直在变，但它们不在搜索范围内。
        private bool IsUnderHiddenTopFolder(string relative)
        {
            var separator = relative.IndexOf(Path.DirectorySeparatorChar);
            if (separator <= 0) return false;
            var top = relative[..separator];
            lock (_ignored)
            {
                if (_ignored.TryGetValue(top, out var hidden)) return hidden;
                try
                {
                    hidden = (File.GetAttributes(Path.Join(Root, top))
                        & (FileAttributes.Hidden | FileAttributes.System)) != 0;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
                {
                    hidden = false;
                }
                _ignored[top] = hidden;
                return hidden;
            }
        }

        public void Close()
        {
            Stale = true;
            Expiry?.Dispose();
            Watcher?.Dispose();
        }
    }

    internal sealed class Lease : IDisposable
    {
        private readonly Action _release;
        private readonly Action _discard;
        private bool _released;

        internal Lease(LocalDirectorySearchService.ScanTree tree, Action release, Action discard)
        {
            Tree = tree;
            _release = release;
            _discard = discard;
        }

        internal LocalDirectorySearchService.ScanTree Tree { get; }

        internal void Discard() => _discard();

        public void Dispose()
        {
            if (_released) return;
            _released = true;
            _release();
        }
    }

    /// <summary>独占取得可复用的目录树；不适合缓存时返回 null。</summary>
    internal static Lease? Acquire(string root, bool includeHidden, CancellationToken token)
    {
        Slot slot;
        lock (Gate)
        {
            if (_slot is { } current && current.Usable && current.IncludeHidden == includeHidden
                && string.Equals(current.Root, root, StringComparison.OrdinalIgnoreCase))
            {
                slot = current;
            }
            else
            {
                DropLocked();
                var created = Create(root, includeHidden);
                if (created is null) return null;
                _slot = slot = created;
            }
        }

        // 上一次按键的扫描刚被取消，通常几毫秒内就会让出。
        try
        {
            if (!slot.Owner.Wait(200, token)) return null;
        }
        catch (OperationCanceledException)
        {
            return null;
        }

        return new Lease(
            slot.Tree,
            () => slot.Owner.Release(),
            () => Drop(slot));
    }

    internal static void Invalidate()
    {
        lock (Gate) DropLocked();
    }

    private static void Drop(Slot slot)
    {
        lock (Gate)
        {
            if (ReferenceEquals(_slot, slot)) DropLocked();
        }
    }

    private static void DropLocked()
    {
        _slot?.Close();
        _slot = null;
    }

    private static Slot? Create(string root, bool includeHidden)
    {
        // 只缓存本地固定磁盘：监视句柄会妨碍弹出移动盘，网络盘的通知也不可靠。
        if (root.StartsWith(@"\\", StringComparison.Ordinal)) return null;
        FileSystemWatcher? watcher = null;
        try
        {
            var drive = Path.GetPathRoot(root);
            if (string.IsNullOrEmpty(drive) || new DriveInfo(drive).DriveType != DriveType.Fixed) return null;

            var slot = new Slot
            {
                Root = root,
                IncludeHidden = includeHidden,
                Tree = new LocalDirectorySearchService.ScanTree(root, includeHidden),
            };
            // 监视句柄开在卷根上：开在子目录上会让它的上级目录无法改名或删除。
            var scope = root[drive.Length..].Trim(Path.DirectorySeparatorChar);
            void Report(string? name)
            {
                if (slot.Stale) return;
                if (name is null) { slot.Stale = true; return; }
                if (scope.Length == 0) { slot.OnChanged(name); return; }
                if (name.Length > scope.Length)
                {
                    if (name[scope.Length] == Path.DirectorySeparatorChar
                        && name.StartsWith(scope, StringComparison.OrdinalIgnoreCase))
                    {
                        slot.OnChanged(name[(scope.Length + 1)..]);
                    }
                }
                else if (scope.StartsWith(name, StringComparison.OrdinalIgnoreCase)
                    && (name.Length == scope.Length || scope[name.Length] == Path.DirectorySeparatorChar))
                {
                    // 根目录本身或它的上级被改动。
                    slot.Stale = true;
                }
            }

            watcher = new FileSystemWatcher(drive)
            {
                IncludeSubdirectories = true,
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName,
                InternalBufferSize = 64 * 1024,
            };
            watcher.Created += (_, e) => Report(e.Name);
            watcher.Deleted += (_, e) => Report(e.Name);
            watcher.Renamed += (_, e) =>
            {
                Report(e.OldName);
                Report(e.Name);
            };
            watcher.Error += (_, _) => slot.Stale = true;
            watcher.EnableRaisingEvents = true;
            slot.Watcher = watcher;
            slot.Expiry = new Timer(_ => Drop(slot), null, Ttl, Timeout.InfiniteTimeSpan);
            return slot;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException
            or ArgumentException or NotSupportedException or System.ComponentModel.Win32Exception)
        {
            watcher?.Dispose();
            return null;
        }
    }
}
