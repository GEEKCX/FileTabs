using System.Globalization;
using System.IO;

namespace FileTabs;

internal enum HistoryGroup { Today, Yesterday, ThisWeek, Earlier }

internal enum HistoryClearRange { LastHour, Today, All }

/// <summary>历史面板里的一条记录，显示名在打开面板时算好。</summary>
internal sealed record HistoryEntry(
    string Path, string Name, string Parent, DateTime VisitedAt, bool IsFileSystem)
{
    public string FullText => IsFileSystem ? Path : Name;
}

/// <summary>
/// 导航历史的纯逻辑：记录与淘汰、常用度、分组、时间文字、搜索与高亮。
/// 列表始终按访问时间从新到旧排列。
/// </summary>
internal static class HistoryLogic
{
    internal const int Capacity = 500;
    // 最近这一段不参与淘汰，刚去过一次的文件夹才留得下来。
    internal const int ProtectedRecent = 100;
    private static readonly TimeSpan RepeatWindow = TimeSpan.FromSeconds(2);
    private static readonly string[] WeekDays = ["周日", "周一", "周二", "周三", "周四", "周五", "周六"];

    internal static string Key(string? path) => (path ?? string.Empty).TrimEnd('\\', '/');

    internal static bool SamePath(string? left, string? right)
        => !string.IsNullOrEmpty(left) && !string.IsNullOrEmpty(right)
            && string.Equals(Key(left), Key(right), StringComparison.OrdinalIgnoreCase);

    internal static int Visits(RecentLocation item) => Math.Max(1, item.VisitCount);

    // ---------- 记录 ----------

    /// <summary>把一次访问记到最前面。返回 false 表示只是同一位置的重复通知。</summary>
    internal static bool Record(List<RecentLocation> list, string path, DateTime now)
    {
        var index = list.FindIndex(item => SamePath(item.Path, path));
        var visits = 1;
        var repeat = false;
        if (index >= 0)
        {
            var previous = list[index];
            // 刷新、重启后恢复、双栏联动都会对同一位置再通知一次，不算新的访问。
            repeat = index == 0 || now - previous.VisitedAt < RepeatWindow;
            visits = Visits(previous) + (repeat ? 0 : 1);
            list.RemoveAt(index);
        }
        list.Insert(0, new RecentLocation { Path = path, VisitedAt = now, VisitCount = visits });
        Trim(list, now);
        return !repeat;
    }

    /// <summary>合并后台读到的旧记录；启动期间已经记下的访问要累加旧次数。</summary>
    internal static void Merge(List<RecentLocation> list, IEnumerable<RecentLocation> loaded, DateTime now)
    {
        var index = new Dictionary<string, RecentLocation>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in list) index.TryAdd(Key(item.Path), item);
        foreach (var item in loaded)
        {
            if (index.TryGetValue(Key(item.Path), out var current))
            {
                current.VisitCount = Visits(current) + Visits(item);
                continue;
            }
            index[Key(item.Path)] = item;
            list.Add(item);
        }
        SortNewestFirst(list);
        Trim(list, now);
    }

    internal static void SortNewestFirst(List<RecentLocation> list)
        => list.Sort((a, b) => b.VisitedAt.CompareTo(a.VisitedAt));

    /// <summary>超出上限时先淘汰最旧的一次性访问，再淘汰常用度最低的。</summary>
    internal static void Trim(List<RecentLocation> list, DateTime now)
    {
        while (list.Count > Capacity)
        {
            var victim = -1;
            for (var i = list.Count - 1; i >= ProtectedRecent; i--)
            {
                if (Visits(list[i]) > 1) continue;
                victim = i;
                break;
            }
            if (victim < 0)
            {
                victim = list.Count - 1;
                var lowest = Score(list[victim], now);
                for (var i = victim - 1; i >= ProtectedRecent; i--)
                {
                    var score = Score(list[i], now);
                    if (score >= lowest) continue;
                    lowest = score;
                    victim = i;
                }
            }
            list.RemoveAt(victim);
        }
    }

    /// <summary>常用度：访问次数取对数，再按距今远近衰减。</summary>
    internal static double Score(RecentLocation item, DateTime now)
    {
        var days = (now - item.VisitedAt).TotalDays;
        var weight = days switch
        {
            <= 1 => 1.0,
            <= 4 => 0.8,
            <= 14 => 0.6,
            <= 31 => 0.4,
            <= 90 => 0.25,
            _ => 0.15,
        };
        return (1 + Math.Log2(Visits(item))) * weight;
    }

    /// <summary>常用的在前；分数相同保持原来的时间顺序。</summary>
    internal static List<RecentLocation> RankByUsage(IEnumerable<RecentLocation> list, DateTime now)
        => list.OrderByDescending(item => Score(item, now)).ToList();

    internal static bool InRange(DateTime visitedAt, HistoryClearRange range, DateTime now) => range switch
    {
        HistoryClearRange.LastHour => visitedAt >= now.AddHours(-1),
        HistoryClearRange.Today => visitedAt >= now.Date,
        _ => true,
    };

    internal static List<RecentLocation> Remove(List<RecentLocation> list, Func<RecentLocation, bool> match)
    {
        var removed = list.Where(match).ToList();
        if (removed.Count > 0) list.RemoveAll(item => match(item));
        return removed;
    }

    /// <summary>撤销移除。期间又去过的文件夹保留较新的那条。</summary>
    internal static void Restore(List<RecentLocation> list, IEnumerable<RecentLocation> removed, DateTime now)
        => Merge(list, removed, now);

    // ---------- 分组与时间 ----------

    internal static HistoryGroup GroupOf(DateTime visitedAt, DateTime now)
    {
        var today = now.Date;
        var day = visitedAt.Date;
        if (day >= today) return HistoryGroup.Today;
        if (day == today.AddDays(-1)) return HistoryGroup.Yesterday;
        var monday = today.AddDays(-(((int)today.DayOfWeek + 6) % 7));
        return day >= monday ? HistoryGroup.ThisWeek : HistoryGroup.Earlier;
    }

    internal static string GroupTitle(HistoryGroup group) => group switch
    {
        HistoryGroup.Today => "今天",
        HistoryGroup.Yesterday => "昨天",
        HistoryGroup.ThisWeek => "本周",
        _ => "更早",
    };

    internal static string TimeText(DateTime visitedAt, DateTime now, bool standalone = false)
    {
        var clock = visitedAt.ToString("HH:mm", CultureInfo.InvariantCulture);
        return GroupOf(visitedAt, now) switch
        {
            HistoryGroup.Today => standalone ? "今天 " + clock : clock,
            HistoryGroup.Yesterday => standalone ? "昨天 " + clock : clock,
            HistoryGroup.ThisWeek => WeekDays[(int)visitedAt.DayOfWeek],
            _ => visitedAt.Year == now.Year
                ? $"{visitedAt.Month}月{visitedAt.Day}日"
                : $"{visitedAt.Year}年{visitedAt.Month}月{visitedAt.Day}日",
        };
    }

    // ---------- 显示 ----------

    internal static HistoryEntry Describe(string path, DateTime visitedAt, string? shellName = null)
    {
        if (BreadcrumbCollapse.IsFileSystemPath(path))
        {
            var (name, parent) = BreadcrumbCollapse.SplitForHeader(path, path);
            return new HistoryEntry(path, name, parent, visitedAt, true);
        }
        return new HistoryEntry(path, string.IsNullOrWhiteSpace(shellName) ? path : shellName,
            string.Empty, visitedAt, false);
    }

    /// <summary>路径太长时保留盘符和靠近末尾的几级，同名文件夹更容易区分。</summary>
    internal static string ShortenParent(string parent, int budget)
    {
        static int Width(string s)
        {
            var width = s.Length;
            foreach (var c in s) if (c > 0x2E7F) width++;
            return width;
        }
        if (Width(parent) <= budget) return parent;
        var parts = parent.Split('\\', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length < 3) return parent;
        var head = (parent.StartsWith(@"\\", StringComparison.Ordinal) ? @"\\" : string.Empty) + parts[0] + @"\…";
        var tail = string.Empty;
        for (var i = parts.Length - 1; i > 0; i--)
        {
            var next = "\\" + parts[i] + tail;
            if (tail.Length > 0 && Width(head + next) > budget) break;
            tail = next;
        }
        return head + tail;
    }

    // ---------- 搜索 ----------

    internal static string[] Terms(string? query)
        => (query ?? string.Empty).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);

    /// <summary>每个关键词都要出现；命中文件夹名的排在前面，同分保持时间顺序。</summary>
    internal static List<HistoryEntry> Search(IReadOnlyList<HistoryEntry> entries, IReadOnlyList<string> terms)
    {
        if (terms.Count == 0) return entries.ToList();
        var hits = new List<(HistoryEntry Entry, int Score)>();
        foreach (var entry in entries)
        {
            var score = 0;
            var matched = true;
            foreach (var term in terms)
            {
                var text = entry.IsFileSystem ? term.Replace('/', '\\') : term;
                if (entry.Name.StartsWith(text, StringComparison.OrdinalIgnoreCase)) score += 3;
                else if (entry.Name.Contains(text, StringComparison.OrdinalIgnoreCase)) score += 2;
                else if (!entry.FullText.Contains(text, StringComparison.OrdinalIgnoreCase))
                {
                    matched = false;
                    break;
                }
            }
            if (matched) hits.Add((entry, score));
        }
        return hits.OrderByDescending(hit => hit.Score).Select(hit => hit.Entry).ToList();
    }

    /// <summary>把文字切成普通段与命中段，重叠的命中合并。</summary>
    internal static IReadOnlyList<RenameSegment> Highlight(string text, IReadOnlyList<string> terms)
    {
        if (text.Length == 0) return [];
        if (terms.Count == 0) return [new RenameSegment(text, false)];
        var marks = new bool[text.Length];
        foreach (var term in terms)
        {
            if (term.Length == 0) continue;
            var at = text.IndexOf(term, StringComparison.OrdinalIgnoreCase);
            while (at >= 0)
            {
                Array.Fill(marks, true, at, term.Length);
                at = text.IndexOf(term, at + 1, StringComparison.OrdinalIgnoreCase);
            }
        }
        var segments = new List<RenameSegment>();
        var start = 0;
        for (var i = 1; i <= text.Length; i++)
        {
            if (i < text.Length && marks[i] == marks[start]) continue;
            segments.Add(new RenameSegment(text[start..i], marks[start]));
            start = i;
        }
        return segments;
    }

    // ---------- 失效检查 ----------

    /// <summary>只检查本地磁盘里的子文件夹；网络路径、盘符根和系统位置都跳过。</summary>
    internal static bool CanProbe(string path)
        => path.Length > 3 && char.IsAsciiLetter(path[0]) && path[1] == ':' && path[2] == '\\';

    /// <summary>在后台线程找出确定已不存在的本地文件夹。</summary>
    internal static HashSet<string> FindMissing(IEnumerable<string> paths, CancellationToken token)
    {
        var missing = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var drives = new Dictionary<char, bool>();
        foreach (var path in paths)
        {
            if (token.IsCancellationRequested) break;
            if (!CanProbe(path)) continue;
            var letter = char.ToUpperInvariant(path[0]);
            if (!drives.TryGetValue(letter, out var usable)) drives[letter] = usable = IsFixedReadyDrive(letter);
            if (usable && IsMissing(path)) missing.Add(Key(path));
        }
        return missing;
    }

    // 映射的网络盘可能卡住，拔掉的移动硬盘之后还会插回来，都不算失效。
    private static bool IsFixedReadyDrive(char letter)
    {
        try
        {
            var drive = new DriveInfo(letter + ":\\");
            return drive.DriveType == DriveType.Fixed && drive.IsReady;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return false;
        }
    }

    private static bool IsMissing(string path)
    {
        var current = path;
        while (!string.IsNullOrEmpty(current))
        {
            try
            {
                var attributes = File.GetAttributes(current);
                // 压缩包内部的路径在文件系统里查不到，最近的上级是个文件。
                return !ReferenceEquals(current, path) && attributes.HasFlag(FileAttributes.Directory);
            }
            catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
            {
                current = Path.GetDirectoryName(current);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException
                or ArgumentException or NotSupportedException)
            {
                return false;
            }
        }
        return false;
    }
}
