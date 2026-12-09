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
    /// The most recently activated materialized tabs always stay alive, so a
    /// user flipping between a few folders never pays a rebuild.
    /// </summary>
    public const int KeepRecentCount = 3;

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
    {
        var keep = new HashSet<int>();
        foreach (var index in Enumerable.Range(0, tabs.Count)
                     .Where(index => tabs[index].IsMaterialized)
                     .OrderByDescending(index => tabs[index].LastActivatedUtc)
                     .Take(KeepRecentCount))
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
            if (nowUtc - candidate.LastActivatedUtc < IdleThreshold) continue;
            selected.Add(index);
        }
        return selected;
    }
}
