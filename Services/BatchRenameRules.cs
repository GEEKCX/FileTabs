using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;

namespace FileTabs;

public enum RenameMode
{
    Replace,
    Affix,
    Format,
}

public enum RenameSort
{
    Name,
    Modified,
    Manual,
}

/// <summary>新名称里的一段，Changed 的部分在预览里高亮。</summary>
public readonly record struct RenameSegment(string Text, bool Changed);

/// <summary>待改名项目的一次性快照，预览重算时不再逐项读盘。</summary>
public sealed record RenameSource(string Path, string Name, bool IsDirectory, DateTime ModifiedAt, bool Exists = true)
{
    public string Stem => IsDirectory ? Name : System.IO.Path.GetFileNameWithoutExtension(Name);
    public string Extension => IsDirectory ? "" : System.IO.Path.GetExtension(Name);

    public static RenameSource Read(string path)
    {
        var trimmed = System.IO.Path.TrimEndingDirectorySeparator(path);
        var name = System.IO.Path.GetFileName(trimmed);
        try
        {
            var attributes = File.GetAttributes(trimmed);
            var isDirectory = attributes.HasFlag(FileAttributes.Directory);
            return new RenameSource(trimmed, name, isDirectory, File.GetLastWriteTime(trimmed), name.Length > 0);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException
            or NotSupportedException)
        {
            return new RenameSource(trimmed, name, false, DateTime.MinValue, false);
        }
    }
}

public sealed record RenameRule
{
    public RenameMode Mode { get; init; } = RenameMode.Replace;
    public string Find { get; init; } = "";
    public string ReplaceWith { get; init; } = "";
    public bool MatchCase { get; init; }
    public bool UseRegex { get; init; }
    public string Prefix { get; init; } = "";
    public string Suffix { get; init; } = "";
    public string Template { get; init; } = "{原名}-{序号}";
    public int StartNumber { get; init; } = 1;
    public int Digits { get; init; } = 3;
    public bool PreserveExtension { get; init; } = true;
    /// <summary>替换和前后缀是否作用于扩展名。</summary>
    public bool IncludeExtension { get; init; }

    public string ActivePattern => Mode switch
    {
        RenameMode.Replace => ReplaceWith,
        RenameMode.Affix => Prefix + Suffix,
        _ => Template,
    };

    public bool UsesSequence => ActivePattern.Contains("{序号}", StringComparison.Ordinal);
}

public sealed record RenamePreviewRow(RenamePreviewItem Item, IReadOnlyList<RenameSegment> Segments);

/// <summary>RuleError 非空时整条规则无效（例如正则写错），Rows 为空。</summary>
public sealed record RenamePreview(IReadOnlyList<RenamePreviewRow> Rows, string? RuleError = null)
{
    public int ErrorCount => Rows.Count(row => row.Item.Error is not null);
    public int RenameCount => Rows.Count(row => row.Item.Error is null && row.Item.Changed);
}

/// <summary>批量重命名窗口用的规则计算：替换、前后缀、格式三种方式。</summary>
public static class BatchRenameRules
{
    private static readonly Regex Placeholder = new(
        @"\{(原文件名|原名|扩展名|序号|日期)\}", RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly TimeSpan RegexTimeout = TimeSpan.FromMilliseconds(200);

    public static IReadOnlyList<string> Variables { get; } = ["原名", "序号", "日期", "扩展名", "原文件名"];

    /// <param name="exists">目标路径是否已被占用；默认直接查磁盘。</param>
    public static RenamePreview Build(
        IReadOnlyList<RenameSource> sources, RenameRule rule, DateTime now,
        Func<string, bool>? exists = null, CancellationToken token = default)
    {
        exists ??= Path.Exists;
        if (rule.Mode == RenameMode.Format && string.IsNullOrWhiteSpace(rule.Template))
        {
            return new RenamePreview([], "请输入命名格式");
        }

        Regex? regex = null;
        if (rule.Mode == RenameMode.Replace && rule.Find.Length > 0)
        {
            var options = RegexOptions.CultureInvariant | (rule.MatchCase ? RegexOptions.None : RegexOptions.IgnoreCase);
            try
            {
                regex = new Regex(rule.UseRegex ? rule.Find : Regex.Escape(rule.Find), options, RegexTimeout);
            }
            catch (ArgumentException ex)
            {
                return new RenamePreview([], "正则表达式有误：" + DescribeRegexError(ex));
            }
        }

        var digits = Math.Clamp(rule.Digits, 1, 6);
        var start = Math.Max(rule.StartNumber, 0);
        var date = now.ToString("yyyyMMdd", CultureInfo.InvariantCulture);
        var rows = new List<RenamePreviewRow>(sources.Count);

        try
        {
            for (var index = 0; index < sources.Count; index++)
            {
                token.ThrowIfCancellationRequested();
                var source = sources[index];
                if (!source.Exists)
                {
                    rows.Add(new RenamePreviewRow(new RenamePreviewItem(source.Path, source.Name, "", false,
                        source.Name.Length == 0 ? "不能重命名这个位置" : "项目已不存在"), []));
                    continue;
                }

                var sequence = ((long)start + index).ToString($"D{digits}", CultureInfo.InvariantCulture);
                string Expand(string text) => Placeholder.Replace(text, m => Value(m.Groups[1].Value, source, sequence, date));

                var segments = new List<RenameSegment>();
                void Add(string text, bool changed)
                {
                    if (text.Length == 0) return;
                    if (segments.Count > 0 && segments[^1].Changed == changed)
                        segments[^1] = new RenameSegment(segments[^1].Text + text, changed);
                    else segments.Add(new RenameSegment(text, changed));
                }

                var target = rule.IncludeExtension ? source.Name : source.Stem;
                var kept = rule.IncludeExtension ? "" : source.Extension;
                string? error = null;

                switch (rule.Mode)
                {
                    case RenameMode.Replace:
                        var cursor = 0;
                        if (regex is not null)
                        {
                            var replacement = Expand(rule.ReplaceWith);
                            foreach (Match match in regex.Matches(target))
                            {
                                Add(target[cursor..match.Index], false);
                                Add(rule.UseRegex ? match.Result(replacement) : replacement, true);
                                cursor = match.Index + match.Length;
                            }
                        }
                        Add(target[cursor..], false);
                        break;
                    case RenameMode.Affix:
                        Add(Expand(rule.Prefix), true);
                        Add(target, false);
                        Add(Expand(rule.Suffix), true);
                        break;
                    default:
                        var position = 0;
                        foreach (Match match in Placeholder.Matches(rule.Template))
                        {
                            Add(rule.Template[position..match.Index], true);
                            var name = match.Groups[1].Value;
                            Add(Value(name, source, sequence, date), name is "序号" or "日期");
                            position = match.Index + match.Length;
                        }
                        Add(rule.Template[position..], true);
                        kept = rule.PreserveExtension
                               && !rule.Template.Contains("{原文件名}", StringComparison.Ordinal)
                               && !rule.Template.Contains("{扩展名}", StringComparison.Ordinal)
                            ? source.Extension : "";
                        break;
                }

                if (kept.Length > 0 && string.IsNullOrWhiteSpace(Join(segments))) error = "新名称为空";
                Add(kept, false);
                var newName = Join(segments);
                error ??= BatchRenameService.ValidateName(newName);

                var changed = !string.Equals(newName, source.Name, StringComparison.Ordinal);
                if (!changed) segments = [new RenameSegment(newName, false)];
                if (error is null && changed)
                {
                    var targetPath = TargetOf(source.Path, newName);
                    if (!string.Equals(targetPath, source.Path, StringComparison.OrdinalIgnoreCase) && exists(targetPath))
                        error = "目标名称已存在";
                }
                rows.Add(new RenamePreviewRow(
                    new RenamePreviewItem(source.Path, source.Name, newName, changed, error), segments));
            }
        }
        catch (RegexMatchTimeoutException)
        {
            return new RenamePreview([], "正则表达式计算超时，请简化写法");
        }

        var duplicates = rows
            .Where(row => row.Item is { Error: null, Changed: true })
            .GroupBy(row => TargetOf(row.Item.SourcePath, row.Item.NewName), StringComparer.OrdinalIgnoreCase)
            .Where(group => group.Count() > 1)
            .Select(group => group.Key)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (duplicates.Count > 0)
        {
            for (var i = 0; i < rows.Count; i++)
            {
                var item = rows[i].Item;
                if (item is { Error: null, Changed: true } && duplicates.Contains(TargetOf(item.SourcePath, item.NewName)))
                    rows[i] = rows[i] with { Item = item with { Error = "与其他项目重名" } };
            }
        }
        return new RenamePreview(rows);
    }

    /// <summary>
    /// 一键跳过冲突项。跳过后编号会前移，可能冒出新的冲突，所以反复计算直到干净。
    /// 返回要取消勾选的路径。
    /// </summary>
    public static HashSet<string> FindSkips(
        IReadOnlyList<RenameSource> sources, RenameRule rule, DateTime now, Func<string, bool>? exists = null)
    {
        var skipped = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var remaining = sources.ToList();
        while (remaining.Count > 0)
        {
            var preview = Build(remaining, rule, now, exists);
            var bad = preview.Rows.Where(row => row.Item.Error is not null).Select(row => row.Item.SourcePath).ToList();
            if (bad.Count == 0) break;
            skipped.UnionWith(bad);
            remaining.RemoveAll(source => skipped.Contains(source.Path));
        }
        return skipped;
    }

    public static List<T> Sort<T>(IEnumerable<T> items, Func<T, RenameSource> source, RenameSort sort) => sort switch
    {
        RenameSort.Name => items.OrderBy(item => source(item).Name, NaturalComparer.Instance).ToList(),
        RenameSort.Modified => items.OrderBy(item => source(item).ModifiedAt)
            .ThenBy(item => source(item).Name, NaturalComparer.Instance).ToList(),
        _ => items.ToList(),
    };

    /// <summary>把 from 处的项移到 insertBefore 之前（按移动前的下标）。</summary>
    public static void Move<T>(IList<T> items, int from, int insertBefore)
    {
        if (from < 0 || from >= items.Count) return;
        insertBefore = Math.Clamp(insertBefore, 0, items.Count);
        var item = items[from];
        items.RemoveAt(from);
        items.Insert(insertBefore > from ? insertBefore - 1 : insertBefore, item);
    }

    /// <summary>子项先改、父目录后改，否则子项的路径会失效。</summary>
    public static List<RenamePreviewItem> ExecutionOrder(IEnumerable<RenamePreviewItem> items)
        => items.OrderByDescending(item => item.SourcePath.Count(c => c == '\\')).ToList();

    /// <summary>每个目录只枚举一次，供一轮预览里的占用检查使用。</summary>
    public static Func<string, bool> SnapshotLookup()
    {
        var folders = new Dictionary<string, HashSet<string>?>(StringComparer.OrdinalIgnoreCase);
        return path =>
        {
            var folder = Path.GetDirectoryName(path) ?? "";
            if (!folders.TryGetValue(folder, out var names))
            {
                try
                {
                    names = new HashSet<string>(
                        Directory.EnumerateFileSystemEntries(folder).Select(entry => Path.GetFileName(entry)),
                        StringComparer.OrdinalIgnoreCase);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
                {
                    names = null;
                }
                folders[folder] = names;
            }
            return names?.Contains(Path.GetFileName(path)) ?? Path.Exists(path);
        };
    }

    private static string TargetOf(string source, string name)
        => Path.Combine(Path.GetDirectoryName(source) ?? "", name);

    private static string Join(List<RenameSegment> segments)
    {
        if (segments.Count == 1) return segments[0].Text;
        var builder = new StringBuilder();
        foreach (var segment in segments) builder.Append(segment.Text);
        return builder.ToString();
    }

    private static string Value(string name, RenameSource source, string sequence, string date) => name switch
    {
        "原文件名" => source.Name,
        "原名" => source.Stem,
        "扩展名" => source.Extension.TrimStart('.'),
        "序号" => sequence,
        "日期" => date,
        _ => "",
    };

    private static string DescribeRegexError(ArgumentException ex) => (ex as RegexParseException)?.Error switch
    {
        RegexParseError.InsufficientClosingParentheses => "缺少右括号",
        RegexParseError.InsufficientOpeningParentheses => "多了右括号",
        RegexParseError.UnterminatedBracket => "缺少右方括号",
        RegexParseError.QuantifierAfterNothing => "* + ? 前面缺少内容",
        RegexParseError.UnescapedEndingBackslash => "结尾多了反斜杠",
        _ => $"第 {(ex as RegexParseException)?.Offset ?? 0} 个字符附近无法识别",
    };

    /// <summary>与资源管理器一致的自然排序：2 排在 10 前面。</summary>
    private sealed class NaturalComparer : IComparer<string>
    {
        public static readonly NaturalComparer Instance = new();
        public int Compare(string? x, string? y) => StrCmpLogicalW(x ?? "", y ?? "");

        [DllImport("shlwapi.dll", CharSet = CharSet.Unicode)]
        private static extern int StrCmpLogicalW(string x, string y);
    }
}
