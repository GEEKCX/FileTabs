namespace FileTabs;

/// <summary>
/// Decides which background tabs may release their native shell view.
/// A released tab keeps its path and title; the next activation rebuilds the
/// view (scroll position, selection and navigation history are lost). The
/// policy is pure data so it can be tested without constructing a window.
/// </summary>
public static class TabHibernationPolicy
{
    /// <summary>
    /// Cap on live native views: the most recently used materialized
    /// tabs up to this many always stay alive, so an ordinary tab set ("a few
    /// folders") never pays a rebuild when switching. Only tabs beyond that
    /// quota are candidates. Recreating a released shell view takes noticeably
    /// longer than flipping between live ones (worst after the working set was
    /// trimmed), so small sets must not be released at all.
    /// </summary>
    public const int MaxLiveViews = 8;

    /// <summary>Grace period after a tab stops being active.</summary>
    public static readonly TimeSpan IdleThreshold = TimeSpan.FromMinutes(2);

    public readonly record struct Candidate(
        bool IsActive,
        bool IsMaterialized,
        bool HasCompletedNavigation,
        bool IsDropTarget,
        DateTime LastActivatedUtc);

    /// <summary>
    /// Returns indexes of candidates whose view may be disposed.
    /// </summary>
    public static IReadOnlyList<int> SelectForHibernation(
        IReadOnlyList<Candidate> tabs, DateTime nowUtc)
        => SelectForHibernation(tabs, nowUtc, MaxLiveViews, IdleThreshold);

    /// <summary>
    /// 可配置配额与空闲阈值的版本：低端电脑模式用更小的配额和更短的空闲
    /// 阈值（AppSettings.MaxLiveViews / IdleThresholdSeconds）。
    /// </summary>
    public static IReadOnlyList<int> SelectForHibernation(
        IReadOnlyList<Candidate> tabs, DateTime nowUtc, int maxLiveViews, TimeSpan idleThreshold)
    {
        var keep = new HashSet<int>();
        foreach (var index in Enumerable.Range(0, tabs.Count)
                     .Where(index => tabs[index].IsMaterialized)
                     .OrderByDescending(index => tabs[index].LastActivatedUtc)
                     .Take(Math.Max(1, maxLiveViews)))
        {
            keep.Add(index);
        }

        var selected = new List<int>();
        for (var index = 0; index < tabs.Count; index++)
        {
            var candidate = tabs[index];
            if (!candidate.IsMaterialized || candidate.IsActive) continue;
            // A tab that never finished navigating may still be mid-flight;
            // tearing its view down would drop the navigation.
            if (!candidate.HasCompletedNavigation) continue;
            // A cross-tab drag keeps pointing at the target tab.
            if (candidate.IsDropTarget) continue;
            if (keep.Contains(index)) continue;
            if (nowUtc - candidate.LastActivatedUtc < idleThreshold) continue;
            selected.Add(index);
        }
        return selected;
    }
}
