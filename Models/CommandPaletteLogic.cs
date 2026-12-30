namespace FileTabs;

/// <summary>命令面板里一行的来源，决定执行时的分发路径。</summary>
public enum CommandPaletteKind
{
    WindowCommand,
    Extension,
    Workspace,
    Tab,
    Recent,
    Bookmark,
}

/// <summary>
/// 命令面板的一行。Target 的含义按 Kind 解释：窗口命令是命令 Id，
/// 扩展是功能 Id，工作区是名称，标签与最近访问是路径。
/// </summary>
public sealed record CommandPaletteItem(
    CommandPaletteKind Kind,
    string Title,
    string Subtitle,
    string Target)
{
    /// <summary>最近访问的常用度，同类同档时高的在前。</summary>
    public double Weight { get; init; }

    public string KindLabel => Kind switch
    {
        CommandPaletteKind.WindowCommand => "命令",
        CommandPaletteKind.Extension => "扩展",
        CommandPaletteKind.Workspace => "工作区",
        CommandPaletteKind.Tab => "标签",
        CommandPaletteKind.Recent => "最近",
        CommandPaletteKind.Bookmark => "书签",
        _ => "其他",
    };
}

/// <summary>命令面板被重复触发时该做什么。</summary>
public enum CommandPaletteOpenAction
{
    /// <summary>当前没有面板：新建唯一的那一个。</summary>
    Create,
    /// <summary>已有面板且已加载：直接激活，不再新建。</summary>
    ActivateNow,
    /// <summary>已有面板但还没 Loaded：复用它，等加载完再激活。</summary>
    ActivateWhenLoaded,
}

/// <summary>
/// 命令面板的纯逻辑：过滤与排序不依赖任何 WPF 窗口，便于单测。
/// 匹配规则是"空格分隔的每个词都要在标题或副标题里出现"（不区分大小写），
/// 这样"刷新 当前"这类词序不同的输入也能命中。排序优先标题前缀命中，
/// 然后按标题、来源、副标题稳定排序，保证同一份输入每次顺序一致。
/// </summary>
public static class CommandPaletteLogic
{
    /// <summary>结果上限：面板是"随手跳转"，不是完整索引。</summary>
    public const int MaxResults = 60;

    public static IReadOnlyList<CommandPaletteItem> Filter(
        IEnumerable<CommandPaletteItem> items, string? query, bool keepOrder = false)
    {
        var normalized = Normalize(query);
        var tokens = normalized.Length == 0
            ? Array.Empty<string>()
            : normalized.Split(' ', StringSplitOptions.RemoveEmptyEntries);

        var matches = new List<CommandPaletteItem>();
        foreach (var item in items)
        {
            if (!MatchesAllTokens(item, tokens)) continue;
            matches.Add(item);
        }

        // 标签搜索、书签搜索沿用标签栏和书签栏里的顺序。
        if (keepOrder) return matches;

        // 最近访问之间按常用度排。先把它们排好，再依次填回按标题排出的位置，
        // 这样比较规则保持一致，其它条目的相对顺序也不变。
        var recent = new Queue<CommandPaletteItem>(matches
            .Where(item => item.Kind == CommandPaletteKind.Recent)
            .OrderByDescending(item => item.Weight));

        matches.Sort((left, right) =>
        {
            var rank = Rank(left, normalized) - Rank(right, normalized);
            if (rank != 0) return rank;
            var byTitle = string.Compare(left.Title, right.Title, StringComparison.OrdinalIgnoreCase);
            if (byTitle != 0) return byTitle;
            var byKind = left.Kind.CompareTo(right.Kind);
            if (byKind != 0) return byKind;
            return string.Compare(left.Subtitle, right.Subtitle, StringComparison.OrdinalIgnoreCase);
        });

        if (recent.Count > 1)
        {
            var byRank = recent.GroupBy(item => Rank(item, normalized))
                .ToDictionary(group => group.Key, group => new Queue<CommandPaletteItem>(group));
            for (var i = 0; i < matches.Count; i++)
            {
                if (matches[i].Kind == CommandPaletteKind.Recent)
                    matches[i] = byRank[Rank(matches[i], normalized)].Dequeue();
            }
        }

        return matches.Count <= MaxResults
            ? matches
            : matches.GetRange(0, MaxResults);
    }

    public static bool Matches(CommandPaletteItem item, string? query)
    {
        var normalized = Normalize(query);
        if (normalized.Length == 0) return true;
        var tokens = normalized.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return MatchesAllTokens(item, tokens);
    }

    public static string Normalize(string? query)
        => (query ?? string.Empty).Trim();

    /// <summary>
    /// 面板是非模态窗口，重复触发只能存在一个。Show 返回早于 Loaded，
    /// 所以"有实例但未加载"也必须复用（挂一次性 Loaded 再激活），
    /// 不能因为它还没加载就新建第二个。
    /// </summary>
    public static CommandPaletteOpenAction DecideOpen(bool hasInstance, bool isLoaded)
    {
        if (!hasInstance) return CommandPaletteOpenAction.Create;
        return isLoaded
            ? CommandPaletteOpenAction.ActivateNow
            : CommandPaletteOpenAction.ActivateWhenLoaded;
    }

    private static bool MatchesAllTokens(CommandPaletteItem item, string[] tokens)
    {
        foreach (var token in tokens)
        {
            if (!Contains(item.Title, token) && !Contains(item.Subtitle, token))
            {
                return false;
            }
        }
        return true;
    }

    private static bool Contains(string text, string token)
        => text.Contains(token, StringComparison.OrdinalIgnoreCase);

    // 0 = 标题以整段输入开头（最贴近用户所想的那个），1 = 标题包含，2 = 仅副标题命中。
    private static int Rank(CommandPaletteItem item, string normalized)
    {
        if (normalized.Length == 0) return item.Kind == CommandPaletteKind.WindowCommand ? 0 : 1;
        if (item.Title.StartsWith(normalized, StringComparison.OrdinalIgnoreCase)) return 0;
        if (Contains(item.Title, normalized)) return 1;
        return 2;
    }
}
