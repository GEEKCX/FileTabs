namespace FileTabs;

/// <summary>
/// 双栏两栏实际显示时对窗口其它 UI 的临时覆盖判定。纯函数，可脱离 WPF 单测。
/// 双栏（两栏都在屏幕上）会让两个窗格都各弹一棵原生预览/详细信息窗格，书签栏
/// 还会横跨整个窗口——窄窗里这三样一起抢宽度。所以双栏时临时隐藏它们，退出
/// 双栏（或窄窗折叠回单栏）后按用户原来的设置恢复。覆盖只改内存态，绝不写
/// AppSettings 里对应的持久化字段，菜单勾选与设置保持用户原值。
/// </summary>
public static class DualPaneOverridesLogic
{
    /// <summary>
    /// 双栏显示时两个原生窗格都隐藏；书签栏是否隐藏由用户开关
    /// <c>HideBookmarkBarInDualPane</c> 决定。未显示双栏时三者都回到用户的
    /// 设置值，而不是任何强制值。
    /// </summary>
    public static (bool Preview, bool Details, bool Bookmark) Resolve(
        bool dualDisplayed, bool showPreview, bool showDetails, bool showBookmark,
        bool hideBookmarkInDual)
        => (
            !dualDisplayed && showPreview,
            !dualDisplayed && showDetails,
            dualDisplayed ? !hideBookmarkInDual : showBookmark);
}