using System.IO;
using System.Runtime.InteropServices;

namespace FileTabs;

/// <summary>一次过滤的结果：匹配项（已按展示顺序排好）与清单里可见条目的总数。</summary>
public sealed record DirectoryFilterResult(
    IReadOnlyList<DirectoryListingEntry> Matches,
    int VisibleTotal);

/// <summary>
/// 当前目录实时过滤的纯计算：在一份额定的目录清单（DirectoryListingCache）里
/// 按"空格分隔的每个词都要出现"做不区分大小写的子串匹配。清单只筛不排——
/// 展示顺序由 <see cref="OrderForDisplay"/> 在清单加载时排好一次，过滤保持
/// 这个顺序，所以每次按键都是一次 O(n) 扫描，1,000 项目录远低于 25ms。
///
/// 隐藏与系统文件默认不计入（PRD 4.2 的默认口径），它们与原生视图在默认
/// 设置下看到的条目一致。
/// </summary>
public static class DirectoryFilterLogic
{
    /// <summary>覆盖层一次最多列出的条数；再多就让用户继续输入缩小范围。</summary>
    public const int MaxVisibleMatches = 500;

    private const FileAttributes HiddenOrSystem = FileAttributes.Hidden | FileAttributes.System;

    public static DirectoryFilterResult Filter(
        IReadOnlyList<DirectoryListingEntry> orderedEntries,
        string? query,
        bool foldersOnly = false,
        bool includeHidden = false)
    {
        var tokens = Tokenize(query);
        var visibleTotal = 0;
        List<DirectoryListingEntry>? matches = null;
        foreach (var entry in orderedEntries)
        {
            if (!IsVisible(entry, includeHidden)) continue;
            visibleTotal++;
            if (foldersOnly && !entry.IsFolder) continue;
            if (!Matches(entry.Name, tokens)) continue;
            (matches ??= new List<DirectoryListingEntry>()).Add(entry);
        }
        return new DirectoryFilterResult(
            matches ?? (IReadOnlyList<DirectoryListingEntry>)Array.Empty<DirectoryListingEntry>(),
            visibleTotal);
    }

    /// <summary>
    /// 按原生视图的默认展示顺序排一份清单：文件夹在前，名称用 shell 自己的
    /// 逻辑序（数字按数值比较，与资源管理器的"2"排在"10"之前一致）。
    /// 在后台线程对新清单调用一次即可，之后反复过滤复用同一份。
    /// </summary>
    public static IReadOnlyList<DirectoryListingEntry> OrderForDisplay(
        IReadOnlyList<DirectoryListingEntry> entries)
    {
        var ordered = entries.ToArray();
        Array.Sort(ordered, static (left, right) =>
        {
            if (left.IsFolder != right.IsFolder) return left.IsFolder ? -1 : 1;
            return StrCmpLogicalW(left.Name, right.Name);
        });
        return ordered;
    }

    /// <summary>空格分隔的每个词都要出现在名称里；空关键词匹配一切可见条目。</summary>
    public static bool Matches(string? name, ReadOnlySpan<string> tokens)
    {
        if (tokens.Length == 0) return true;
        if (string.IsNullOrEmpty(name)) return false;
        foreach (var token in tokens)
        {
            if (!name.Contains(token, StringComparison.OrdinalIgnoreCase)) return false;
        }
        return true;
    }

    public static string[] Tokenize(string? query)
        => string.IsNullOrWhiteSpace(query)
            ? Array.Empty<string>()
            : query.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    public static bool IsVisible(DirectoryListingEntry entry, bool includeHidden)
        => includeHidden || (entry.Attributes & HiddenOrSystem) == 0;

    /// <summary>"匹配 7 / 428 项"；清单被截断时总数带 + 号。</summary>
    public static string FormatCount(int matched, int visibleTotal, bool listingComplete)
        => listingComplete
            ? $"匹配 {matched} / {visibleTotal} 项"
            : $"匹配 {matched} / {visibleTotal}+ 项";

    /// <summary>无匹配时的空状态文案（PRD 7.3）。</summary>
    public static string NoMatchHint(string? query)
        => $"当前目录没有包含 \"{query?.Trim()}\" 的项目";

    [DllImport("shlwapi.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int StrCmpLogicalW(string x, string y);
}
