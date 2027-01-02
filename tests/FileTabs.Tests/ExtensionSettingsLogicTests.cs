using FileTabs;

namespace FileTabs.Tests;

public sealed class ExtensionSettingsLogicTests
{
    private static ExtensionFeature Feature(string id, int index) => new(
        id, id, id, LucideIconKind.Blocks, ExtensionPresentation.Window);

    [Fact]
    public void FreshSettingsHaveEveryExtensionDisabled()
    {
        var settings = new ExtensionSettings();
        foreach (var id in new[]
                 {
                     "folder-template", "batch-rename", "folder-inventory",
                     "folder-cleanup", "nekodrop-send", "droppoint", "quick-look",
                 })
        {
            Assert.False(ExtensionSettingsLogic.IsEnabled(settings, id));
        }
        Assert.True(ExtensionSettingsLogic.IsEnabled(settings, "fast-transfer"));
        Assert.Equal(1, ExtensionSettingsLogic.EnabledCount(settings));
    }

    [Fact]
    public void MissingNodeAndMissingKeyBothMeanDisabled()
    {
        Assert.False(ExtensionSettingsLogic.IsEnabled(null, "quick-look"));
        var settings = new ExtensionSettings();
        settings.Enabled["quick-look"] = false;
        Assert.False(ExtensionSettingsLogic.IsEnabled(settings, "quick-look"));
        Assert.True(ExtensionSettingsLogic.IsEnabled(settings, "not-registered") == false);
    }

    [Fact]
    public void ToggleRoundTripsAndCountsOnlyEnabled()
    {
        var settings = new ExtensionSettings();
        ExtensionSettingsLogic.SetEnabled(settings, "fast-transfer", false);
        ExtensionSettingsLogic.SetEnabled(settings, "quick-look", true);
        ExtensionSettingsLogic.SetEnabled(settings, "droppoint", true);
        ExtensionSettingsLogic.SetEnabled(settings, "droppoint", false);

        Assert.True(ExtensionSettingsLogic.IsEnabled(settings, "quick-look"));
        Assert.False(ExtensionSettingsLogic.IsEnabled(settings, "droppoint"));
        Assert.Equal(1, ExtensionSettingsLogic.EnabledCount(settings));
        // 关闭时不保留 false 值，settings.json 保持干净。
        Assert.DoesNotContain("droppoint", settings.Enabled.Keys);
    }

    [Fact]
    public void LegacyDropPointFlagIsNeverMigratedToEnabled()
    {
        // 硬约束：升级后默认全关，旧 DropPointEnabled=true 不自动开启。
        Assert.False(ExtensionSettingsLogic.ShouldMigrateLegacyDropPoint(true));
        Assert.False(ExtensionSettingsLogic.ShouldMigrateLegacyDropPoint(false));

        var settings = new ExtensionSettings();
        Assert.False(ExtensionSettingsLogic.IsEnabled(settings, "droppoint"));
    }

    [Fact]
    public void OrderNormalizationKeepsRegisteredIdsOnly()
    {
        var settings = new ExtensionSettings();
        settings.Order["quick-look"] = 0;
        settings.Order["ghost"] = 5;

        ExtensionSettingsLogic.NormalizeOrder(
            settings, new[] { "folder-template", "batch-rename", "quick-look" });

        // 用户显式设的自定义序号优先保留，其余按注册顺序补空位。
        Assert.Equal(0, settings.Order["quick-look"]);
        Assert.DoesNotContain("ghost", settings.Order.Keys);
        Assert.Equal(3, settings.Order.Count);
        Assert.Equal(3, settings.Order.Values.Distinct().Count());
    }

    [Fact]
    public void DuplicateOrderValuesFallBackToRegistrationOrder()
    {
        var settings = new ExtensionSettings();
        settings.Order["folder-template"] = 2;
        settings.Order["batch-rename"] = 2;

        ExtensionSettingsLogic.NormalizeOrder(
            settings, new[] { "folder-template", "batch-rename" });

        Assert.NotEqual(settings.Order["folder-template"], settings.Order["batch-rename"]);
        Assert.Equal(2, settings.Order["folder-template"]);
        Assert.Equal(1, settings.Order["batch-rename"]);
    }

    [Fact]
    public void VisibleFeaturesFiltersDisabledAndSortsByOrder()
    {
        var features = new[]
        {
            Feature("folder-template", 0),
            Feature("batch-rename", 1),
            Feature("quick-look", 2),
        };
        var settings = new ExtensionSettings();
        ExtensionSettingsLogic.SetEnabled(settings, "folder-template", true);
        ExtensionSettingsLogic.SetEnabled(settings, "quick-look", true);
        settings.Order["quick-look"] = 0; // 自定义排序：QuickLook 先

        var visible = ExtensionSettingsLogic.VisibleFeatures(features, settings);
        Assert.Equal(new[] { "quick-look", "folder-template" },
            visible.Select(feature => feature.Id));
    }

    [Fact]
    public void NothingEnabledMeansNoToolbarFeatures()
    {
        var features = new[] { Feature("droppoint", 0) };
        Assert.Empty(ExtensionSettingsLogic.VisibleFeatures(features, new ExtensionSettings()));
    }

    [Fact]
    public void RegisteredExtensionIconsAreUniqueAndDistinctFromFixedToolbarIcons()
    {
        var fixedToolbarIcons = new HashSet<LucideIconKind>
        {
            LucideIconKind.List,
            LucideIconKind.LayoutGrid,
            LucideIconKind.ArrowLeftRight,
            LucideIconKind.ChevronsRight,
            LucideIconKind.FolderPlus,
            LucideIconKind.Scissors,
            LucideIconKind.Copy,
            LucideIconKind.ClipboardPaste,
            LucideIconKind.Trash2,
            LucideIconKind.Pencil,
            LucideIconKind.Terminal,
            LucideIconKind.Info,
            LucideIconKind.Columns2,
            LucideIconKind.RefreshCw,
            LucideIconKind.Ellipsis,
            LucideIconKind.History,
            LucideIconKind.Blocks,
        };

        var features = ExtensionsRegistry.Snapshot();
        var icons = features.Select(f => f.Icon).ToList();

        Assert.Equal(icons.Count, icons.Distinct().Count());
        foreach (var feature in features)
        {
            Assert.DoesNotContain(feature.Icon, fixedToolbarIcons);
            Assert.True(LucideIcon.TryGetBounds(feature.Icon, out var bounds),
                $"扩展 {feature.Id} 的图标 {feature.Icon} 无法解析为有效几何图形");
            Assert.True(bounds.Width > 0 && bounds.Height > 0);
        }
    }
}
