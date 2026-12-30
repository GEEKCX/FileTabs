using System.IO;

namespace FileTabs;

/// <summary>
/// 把搜索框文字、类型筛选和范围拼成 Everything 查询。
/// 不依赖 WPF 控件，筛选组合可以直接用单测覆盖。
/// 类型筛选的扩展名表同时供本地搜索判定命中，保证两种后端对
/// "文档 / 图片 / …" 的理解一致。
/// </summary>
public static class SearchQueryBuilder
{
    public static string Build(string text, string typeTag, string? scopePath)
    {
        var parts = new List<string>();
        if (!string.IsNullOrWhiteSpace(text)) parts.Add(text.Trim());

        if (TypeClause(typeTag) is { } typeClause)
        {
            parts.Add(typeClause);
        }

        if (!string.IsNullOrWhiteSpace(scopePath))
        {
            parts.Add($"path:\"{scopePath}\"");
        }

        return string.Join(" ", parts);
    }

    /// <summary>没有类型筛选（全部）时用的标签。</summary>
    public const string AllTypes = "all";

    public static string? TypeClause(string tag) => tag switch
    {
        "folder" => "folder:",
        _ => TypeExtensions.TryGetValue(tag, out var extensions)
            ? "ext:" + string.Join(';', extensions)
            : null,
    };

    /// <summary>
    /// 本地搜索的类型判定：文件夹只受"文件夹"筛选影响，文件按扩展名归入
    /// 各类型。未知标签等同"全部"。
    /// </summary>
    public static bool MatchesType(string fileName, bool isFolder, string? typeTag)
    {
        if (string.IsNullOrWhiteSpace(typeTag)
            || string.Equals(typeTag, AllTypes, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }
        if (string.Equals(typeTag, "folder", StringComparison.OrdinalIgnoreCase))
        {
            return isFolder;
        }
        // 类型表里没有的标签在 Everything 查询里不会生成子句，也就等于"全部"。
        if (!TypeExtensions.TryGetValue(typeTag, out var extensions)) return true;
        if (isFolder) return false;

        // GetExtension 带着前导点（".pdf"），扩展名表里没有点，逐段比较时跳过它。
        var extension = Path.GetExtension(fileName.AsSpan());
        foreach (var candidate in extensions)
        {
            if (extension.Length == candidate.Length + 1
                && extension[0] == '.'
                && extension.Slice(1).Equals(candidate, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }
        return false;
    }

    /// <summary>预先解析好的类型筛选，逐项判定时不再查表，也不需要分配字符串。</summary>
    internal sealed class TypeFilter
    {
        private readonly bool _foldersOnly;
        private readonly HashSet<string>.AlternateLookup<ReadOnlySpan<char>> _extensions;

        internal TypeFilter(bool foldersOnly, string[] extensions)
        {
            _foldersOnly = foldersOnly;
            _extensions = new HashSet<string>(extensions, StringComparer.OrdinalIgnoreCase)
                .GetAlternateLookup<ReadOnlySpan<char>>();
        }

        internal bool Matches(ReadOnlySpan<char> fileName, bool isFolder)
        {
            if (_foldersOnly) return isFolder;
            if (isFolder) return false;
            var extension = Path.GetExtension(fileName);
            return extension.Length > 1 && _extensions.Contains(extension[1..]);
        }
    }

    /// <summary>null 表示不筛选（"全部"或未知标签）。</summary>
    internal static TypeFilter? CreateTypeFilter(string? typeTag)
    {
        if (string.IsNullOrWhiteSpace(typeTag)
            || string.Equals(typeTag, AllTypes, StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }
        if (string.Equals(typeTag, "folder", StringComparison.OrdinalIgnoreCase))
        {
            return new TypeFilter(true, []);
        }
        return TypeExtensions.TryGetValue(typeTag, out var extensions)
            ? new TypeFilter(false, extensions)
            : null;
    }

    // 顺序即 Everything 查询子句里的顺序，改动前先看 SearchQueryBuilderTests。
    private static readonly Dictionary<string, string[]> TypeExtensions =
        new(StringComparer.OrdinalIgnoreCase)
        {
            ["document"] = ["doc", "docx", "xls", "xlsx", "ppt", "pptx", "pdf", "txt", "md", "rtf", "csv"],
            ["image"] = ["jpg", "jpeg", "png", "gif", "bmp", "webp", "ico", "tif", "tiff", "svg"],
            ["video"] = ["mp4", "mkv", "avi", "mov", "wmv", "flv", "webm", "m4v"],
            ["audio"] = ["mp3", "flac", "wav", "aac", "m4a", "ogg", "wma"],
            ["archive"] = ["zip", "rar", "7z", "tar", "gz", "bz2", "xz", "iso"],
            ["executable"] = ["bat", "cmd", "exe", "msi", "msp", "scr"],
        };
}
