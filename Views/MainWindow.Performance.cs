using System.Windows;
using System.Windows.Controls.Primitives;
using System.Windows.Media.Effects;
using Microsoft.WindowsAPICodePack.Controls;

namespace FileTabs;

/// <summary>
/// 「低端电脑 / 性能」设置的窗口侧应用逻辑。单独拆成 partial 文件，避免
/// MainWindow.xaml.cs 超过 1,500 非空行的源码守卫红线。
/// </summary>
public partial class MainWindow
{
    private readonly record struct PerformanceSettingsSnapshot(
        bool DisableThumbnailViews,
        bool AutoFolderSize,
        bool EnableAddressSuggestions,
        bool DeferEverythingProbe,
        bool EnableHoverPrefetch,
        bool DisableEffects,
        bool DisableLayeredPopups);

    private PerformanceSettingsSnapshot CapturePerformanceSnapshot()
    {
        var settings = AppSettings.Current;
        return new PerformanceSettingsSnapshot(
            settings.DisableThumbnailViews,
            settings.AutoFolderSize,
            settings.EnableAddressSuggestions,
            settings.DeferEverythingProbe,
            settings.EnableHoverPrefetch,
            settings.DisableEffects,
            settings.DisableLayeredPopups);
    }

    /// <summary>启动时按已保存设置套用弹窗 / 特效的低端开关。</summary>
    private void ApplyPerformanceVisualSettings()
    {
        var settings = AppSettings.Current;
        ApplyEffectsSetting(settings.DisableEffects, settings.DisableLayeredPopups);
        ApplyThumbnailMenuAvailability(settings.DisableThumbnailViews);
    }

    private void ApplyEffectsSetting(bool disableEffects, bool disableLayeredPopups)
    {
        // 阴影是 DropShadowEffect（像素着色器），关闭时清掉卡片上的 Effect。
        var shadow = disableEffects ? null : FindResource("FavoritesMenuShadow") as Effect;
        FavoritesMenuCard.Effect = shadow;
        FavoritesSubmenuCard.Effect = shadow;

        // 弹窗淡入动画：关闭时直接 None（FavoritesSubmenuPopup 本来就是 None）。
        var animation = disableEffects ? PopupAnimation.None : PopupAnimation.Fade;
        FavoritesMenuPopup.PopupAnimation = animation;
        MenuPopup.PopupAnimation = animation;

        // 分层弹窗（AllowsTransparency=True）走软件合成；关闭时改成不透明普通弹窗。
        Popup[] popups =
        {
            RenamePopup,
            FavoritesMenuPopup,
            FavoritesSubmenuPopup,
            MenuPopup,
            ExtensionSwitchPopup,
            RecentLocationsPopup,
            SearchHintPopup,
            AddressSuggestPopup,
        };
        foreach (var popup in popups)
        {
            popup.AllowsTransparency = !disableLayeredPopups;
        }

        // 收藏夹卡片原本留 10px Margin 给阴影；不透明弹窗下这圈留白会变成
        // 实色边框，所以连圆角与留白一起收掉。
        var corner = disableLayeredPopups ? new CornerRadius(0) : new CornerRadius(10);
        var margin = disableLayeredPopups ? new Thickness(0) : new Thickness(10);
        FavoritesMenuCard.CornerRadius = corner;
        FavoritesMenuCard.Margin = margin;
        FavoritesSubmenuCard.CornerRadius = corner;
        FavoritesSubmenuCard.Margin = margin;
    }

    private void ApplyThumbnailMenuAvailability(bool disableThumbnailViews)
    {
        foreach (var item in ViewMenu.Items.OfType<System.Windows.Controls.MenuItem>())
        {
            if (item.Tag is string tag && PerformanceSettingsLogic.IsThumbnailViewTag(tag))
            {
                item.IsEnabled = !disableThumbnailViews;
            }
        }
    }

    /// <summary>设置窗口点确定后立即套用需要主动触发的性能设置。</summary>
    private void ApplyPerformanceSettingsAfterDialog(PerformanceSettingsSnapshot before)
    {
        var settings = AppSettings.Current;
        ApplyEffectsSetting(settings.DisableEffects, settings.DisableLayeredPopups);
        ApplyThumbnailMenuAvailability(settings.DisableThumbnailViews);
        AddressOmniboxController.ApplyAddressSuggestionSetting();
        if (!settings.EnableHoverPrefetch) TabStripController.CancelHoverPrefetch();
        if (before.DeferEverythingProbe && !settings.DeferEverythingProbe)
        {
            OmniboxSearchCoordinator.EnsureEverythingProbed();
        }

        if (settings.DisableThumbnailViews != before.DisableThumbnailViews)
        {
            foreach (var tab in AllTabs())
            {
                if (!tab.IsMaterialized) continue;
                if (settings.DisableThumbnailViews)
                {
                    tab.SetViewMode(ExplorerBrowserViewMode.Details, null);
                }
                else
                {
                    ApplySavedFolderView(tab);
                }
            }
            SyncViewMenuChecks();
        }

        if (settings.AutoFolderSize != before.AutoFolderSize)
        {
            // 关闭时立刻取消进行中的递归统计并回到只显示数量；开启时按当前选择重算。
            FileCommandCoordinator.UpdateStatusBar();
        }

        // 配额/空闲阈值可能刚改小：按新值立即评估一次，不用等下一个 30 s tick。
        TabStripController.ReevaluateHibernation();
    }
}
