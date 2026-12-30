using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.IO.Enumeration;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shell;
using System.Windows.Threading;
using System.Diagnostics;
using Microsoft.WindowsAPICodePack.Controls;
using Microsoft.WindowsAPICodePack.Shell;
// WinForms (UseWindowsForms) and WPF both define these names; WPF wins here.
using DataFormats = System.Windows.DataFormats;
using DragDropEffects = System.Windows.DragDropEffects;
using DragEventArgs = System.Windows.DragEventArgs;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;
using MessageBox = System.Windows.MessageBox;
using Point = System.Windows.Point;
using Button = System.Windows.Controls.Button;
using MenuItem = System.Windows.Controls.MenuItem;
using TextBlock = System.Windows.Controls.TextBlock;
using StackPanel = System.Windows.Controls.StackPanel;
using Clipboard = System.Windows.Clipboard;
using ContextMenu = System.Windows.Controls.ContextMenu;
using MessageBoxButton = System.Windows.MessageBoxButton;
using MessageBoxResult = System.Windows.MessageBoxResult;
using Wpf.Ui.Controls;

namespace FileTabs;

/// <summary>地址栏的一条补全建议。</summary>
internal sealed record AddressSuggestion(string Name, string Path, bool IsFolder);

/// <summary>
/// 地址栏自动补全的纯计算部分：已输入的完整路径、上级目录里的前缀匹配、
/// 最近访问、当前路径的各级父目录、盘符根与已知 Shell 位置。全部是静态
/// 函数，不依赖窗口，目录枚举一律在后台线程做（网络目录可能阻塞数秒）。
/// </summary>
internal static class AddressSuggestionBuilder
{
    private const int MaxAddressSuggestions = 14;
    // Suggestions are best-effort: stop scanning unusually large folders
    // instead of stalling the background task on every keystroke.
    private const int MaxAddressDirectoryScan = 5000;
    private const long MaxAddressScanMilliseconds = 150;
    // Listings are reused across keystrokes by DirectoryListingCache, which
    // expires them after a few seconds. Oversized scans are reported as
    // incomplete so a capped listing is never cached as the whole folder.

    private static readonly object DriveRootsGate = new();
    private static string[] _cachedDriveRoots = Array.Empty<string>();
    private static long _cachedDriveRootsTick;

    private static string[] GetReadyDriveRoots()
    {
        var now = Environment.TickCount64;
        lock (DriveRootsGate)
        {
            if (_cachedDriveRoots.Length > 0 && now - _cachedDriveRootsTick < 10_000)
            {
                return _cachedDriveRoots;
            }
        }

        var roots = new List<string>();
        try
        {
            foreach (var drive in DriveInfo.GetDrives())
            {
                if (!drive.IsReady) continue;
                roots.Add(drive.RootDirectory.FullName);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Drive enumeration is optional; keep the rest of the list.
        }

        var snapshot = roots.ToArray();
        lock (DriveRootsGate)
        {
            _cachedDriveRoots = snapshot;
            _cachedDriveRootsTick = now;
        }
        return snapshot;
    }

    internal static List<AddressSuggestion> BuildAddressSuggestions(
        string rawQuery,
        IReadOnlyList<string> recentPaths,
        string? currentPath,
        CancellationToken token)
    {
        var results = new List<AddressSuggestion>();
        var query = rawQuery.Trim();
        var expandedQuery = Environment.ExpandEnvironmentVariables(query);

        token.ThrowIfCancellationRequested();
        if (expandedQuery.Length > 0
            && Path.IsPathFullyQualified(expandedQuery))
        {
            AddSuggestion(results, expandedQuery);
        }

        AddDirectoryMatches(results, expandedQuery, recentPaths, token);

        foreach (var recent in recentPaths)
        {
            if (results.Count >= MaxAddressSuggestions) break;
            if (!IsAddressPathMatch(recent, expandedQuery)) continue;
            AddSuggestion(results, recent);
        }

        var current = currentPath;
        while (!string.IsNullOrEmpty(current) && results.Count < MaxAddressSuggestions)
        {
            if (IsAddressPathMatch(current, expandedQuery))
            {
                AddSuggestion(results, current);
            }
            var parent = Path.GetDirectoryName(current);
            if (string.Equals(parent, current, StringComparison.OrdinalIgnoreCase)) break;
            current = parent;
        }

        foreach (var root in GetReadyDriveRoots())
        {
            if (results.Count >= MaxAddressSuggestions) break;
            if (!IsAddressPathMatch(root, expandedQuery)) continue;
            AddSuggestion(results, root);
        }

        if (expandedQuery.Length > 0)
        {
            foreach (var pair in AddressOmniboxController.ShellFallbackNames)
            {
                if (results.Count >= MaxAddressSuggestions) break;
                if (!pair.Value.Contains(expandedQuery, StringComparison.OrdinalIgnoreCase)) continue;
                AddShellSuggestion(results, pair.Key, pair.Value);
            }
        }

        return results;
    }

    private static void AddDirectoryMatches(
        List<AddressSuggestion> results,
        string query,
        IReadOnlyList<string> recentPaths,
        CancellationToken token)
    {
        if (query.Length == 0) return;
        if (query.Length == 2 && char.IsLetter(query[0]) && query[1] == ':')
        {
            query += Path.DirectorySeparatorChar;
        }

        string? directory;
        string prefix;
        // A trailing separator means the user is picking a folder; files can
        // never match, so skip them entirely.
        var directoriesOnly = EndsWithDirectorySeparator(query);
        if (directoriesOnly)
        {
            directory = query;
            prefix = string.Empty;
        }
        else
        {
            directory = Path.GetDirectoryName(query);
            prefix = Path.GetFileName(query);
        }
        if (string.IsNullOrEmpty(directory) || !Directory.Exists(directory)) return;

        var entries = GetAddressDirectoryEntries(directory, token);
        var directories = new List<string>();
        var files = new List<string>();
        // recentPaths 已按常用度排好；去过的子文件夹排在字母序之前。
        var usage = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < recentPaths.Count; i++) usage.TryAdd(HistoryLogic.Key(recentPaths[i]), i);
        var visited = new List<string>();
        // One pass over the listing: prefix filtering is cheap, and the
        // entries came from a single directory scan that already proved they
        // exist.
        foreach (var entry in entries)
        {
            token.ThrowIfCancellationRequested();
            if (directoriesOnly && !entry.IsFolder) continue;
            if (!entry.Name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) continue;
            if (entry.IsFolder)
            {
                if (usage.Count > 0 && usage.ContainsKey(HistoryLogic.Key(entry.FullName))) visited.Add(entry.FullName);
                else if (directories.Count < MaxAddressSuggestions) directories.Add(entry.FullName);
            }
            else if (files.Count < MaxAddressSuggestions)
            {
                files.Add(entry.FullName);
            }
            if (usage.Count == 0
                && directories.Count >= MaxAddressSuggestions
                && (directoriesOnly || files.Count >= MaxAddressSuggestions))
            {
                break;
            }
        }

        foreach (var path in visited.OrderBy(path => usage[HistoryLogic.Key(path)]))
        {
            if (results.Count >= MaxAddressSuggestions) return;
            AddExistingSuggestion(results, path, isFolder: true);
        }
        foreach (var path in directories.OrderBy(
                     path => Path.GetFileName(path),
                     StringComparer.OrdinalIgnoreCase))
        {
            if (results.Count >= MaxAddressSuggestions) return;
            AddExistingSuggestion(results, path, isFolder: true);
        }
        foreach (var path in files.OrderBy(
                     path => Path.GetFileName(path),
                     StringComparer.OrdinalIgnoreCase))
        {
            if (results.Count >= MaxAddressSuggestions) return;
            AddExistingSuggestion(results, path, isFolder: false);
        }
    }

    private static IReadOnlyList<DirectoryListingEntry> GetAddressDirectoryEntries(
        string directory, CancellationToken token)
    {
        string key;
        try
        {
            key = Path.GetFullPath(directory);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            key = directory;
        }

        // GetOrScan reuses a fresh listing across keystrokes and coalesces
        // concurrent scans of the same parent; incomplete scans are returned
        // to this caller but never stored for the next one.
        // 共享扫描不能捕获本次请求的 token：调用方在下一次按键时取消旧请求，
        // 会把正共享同一份扫描的其它调用方一起取消。扫描有 5000 项/150ms 上限。
        return DirectoryListingCache.GetOrScan(
            key, () => ScanAddressDirectory(directory, CancellationToken.None)).Entries;
    }

    private static DirectoryListingScan ScanAddressDirectory(string directory, CancellationToken token)
        // 地址栏补全只看目录开头的一小段；更大的目录留给当前目录过滤自己的扫描
        // （上限更高）。两者共用同一份扫描实现与 DirectoryListingCache。
        => DirectoryListingScanner.Scan(
            directory, MaxAddressDirectoryScan, MaxAddressScanMilliseconds, token);

    private static bool EndsWithDirectorySeparator(string path)
    {
        return path.EndsWith(Path.DirectorySeparatorChar)
            || path.EndsWith(Path.AltDirectorySeparatorChar);
    }

    private static bool IsAddressPathMatch(string path, string query)
    {
        if (query.Length == 0) return true;
        if (path.Contains(query, StringComparison.OrdinalIgnoreCase)) return true;
        var name = Path.GetFileName(path.TrimEnd(
            Path.DirectorySeparatorChar,
            Path.AltDirectorySeparatorChar));
        return name.StartsWith(query, StringComparison.OrdinalIgnoreCase);
    }

    private static void AddSuggestion(List<AddressSuggestion> results, string path)
    {
        if (results.Count >= MaxAddressSuggestions || string.IsNullOrWhiteSpace(path)) return;
        string normalized;
        try
        {
            normalized = Path.GetFullPath(path);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return;
        }
        if (results.Any(s => string.Equals(s.Path, normalized, StringComparison.OrdinalIgnoreCase))) return;
        var isFolder = Directory.Exists(normalized);
        if (!isFolder && !File.Exists(normalized)) return;

        var trimmed = normalized.TrimEnd(Path.DirectorySeparatorChar);
        var name = Path.GetFileName(trimmed);
        results.Add(new AddressSuggestion(
            string.IsNullOrEmpty(name) ? normalized : name,
            normalized,
            isFolder));
    }

    // Path came from a directory listing, so it is known to exist; the extra
    // Exists calls AddSuggestion makes would be redundant filesystem hits.
    private static void AddExistingSuggestion(
        List<AddressSuggestion> results,
        string path,
        bool isFolder)
    {
        if (results.Count >= MaxAddressSuggestions || string.IsNullOrEmpty(path)) return;
        string normalized;
        try
        {
            normalized = Path.GetFullPath(path);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return;
        }
        if (results.Any(s => string.Equals(s.Path, normalized, StringComparison.OrdinalIgnoreCase))) return;

        var trimmed = normalized.TrimEnd(Path.DirectorySeparatorChar);
        var name = Path.GetFileName(trimmed);
        results.Add(new AddressSuggestion(
            string.IsNullOrEmpty(name) ? normalized : name,
            normalized,
            isFolder));
    }

    private static void AddShellSuggestion(
        List<AddressSuggestion> results,
        string path,
        string name)
    {
        if (results.Count >= MaxAddressSuggestions) return;
        if (results.Any(item =>
                string.Equals(item.Path, path, StringComparison.OrdinalIgnoreCase)))
        {
            return;
        }
        results.Add(new AddressSuggestion(name, path, true));
    }
}

