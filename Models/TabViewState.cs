namespace FileTabs;

/// <summary>
/// 休眠前从原生视图抓下来的浏览状态。唤醒后在枚举完成时恢复；
/// 选中项若已不存在则只恢复滚动位置。
/// </summary>
internal sealed class TabViewState
{
    public int ScrollPosition { get; init; }
    public IReadOnlyList<string> SelectedPaths { get; init; } = Array.Empty<string>();
    public IReadOnlyList<string> HistoryPaths { get; init; } = Array.Empty<string>();
    public int HistoryIndex { get; init; }
}
