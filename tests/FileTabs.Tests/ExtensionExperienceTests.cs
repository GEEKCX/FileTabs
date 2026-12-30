using System.IO;
using System.Text.Json;
using System.Windows.Input;
using FileTabs;

namespace FileTabs.Tests;

public sealed class ExtensionExperienceTests : IDisposable
{
    private static readonly DateTime Now = new(2026, 12, 30, 10, 0, 0);
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"filetabs-ext-{Guid.NewGuid():N}");

    public ExtensionExperienceTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    // ---------- 公共部分 ----------

    private static ExtensionFeature Feature(string id)
        => new(id, id, "", LucideIconKind.Blocks, ExtensionPresentation.Window,
            DefaultWidth: 800, DefaultHeight: 600, MinWidth: 500, MinHeight: 400);

    [Fact]
    public void OldSettingsKeepEnabledExtensionsPinned()
    {
        var settings = JsonSerializer.Deserialize<ExtensionSettings>(
            """{"Enabled":{"a":true,"b":true},"Unpinned":null,"Options":null}""")!;
        ExtensionFeature[] all = [Feature("a"), Feature("b"), Feature("c")];
        Assert.Equal(2, ExtensionSettingsLogic.PinnedFeatures(all, settings).Count);

        ExtensionSettingsLogic.SetPinned(settings, "a", false);
        Assert.Equal("b", Assert.Single(ExtensionSettingsLogic.PinnedFeatures(all, settings)).Id);
        Assert.Equal(2, ExtensionSettingsLogic.VisibleFeatures(all, settings).Count);
    }

    [Fact]
    public void OptionsAndWindowSizeAreRememberedWithinLimits()
    {
        var settings = new ExtensionSettings();
        ExtensionSettingsLogic.SetOption(settings, "n", 42);
        ExtensionSettingsLogic.SetOption(settings, "b", true);
        Assert.Equal(42, ExtensionSettingsLogic.GetOption(settings, "n", 1, 0, 100));
        Assert.Equal(1, ExtensionSettingsLogic.GetOption(settings, "n", 1, 0, 10));
        Assert.True(ExtensionSettingsLogic.GetOption(settings, "b", false));

        var feature = Feature("a");
        Assert.False(ExtensionSettingsLogic.RememberWindowSize(settings, "a", 800, 600, 800, 600));
        Assert.True(ExtensionSettingsLogic.RememberWindowSize(settings, "a", 1200, 300, 800, 600));
        Assert.Equal((1000d, 400d), ExtensionSettingsLogic.ResolveWindowSize(settings, feature, 1000, 900));
    }

    [Fact]
    public void EveryExtensionHasAShortcutSlot()
    {
        foreach (var feature in ExtensionsRegistry.Snapshot())
        {
            var action = ShortcutDescriber.ActionForExtension(feature.Id);
            Assert.NotNull(action);
            Assert.Equal(feature.Id, ShortcutDescriber.ExtensionForAction(action.Value));
            if (action != ShortcutAction.QuickLook)
                Assert.Equal(Key.None, ShortcutDescriber.Defaults[action.Value].WpfKey);
        }
    }

    [Fact]
    public void SavedLayoutWinsOverNewDefaultZone()
    {
        Assert.Contains("batch-rename", ChromeLayoutLogic.Resolve(null, ["batch-rename"])["before-delete"]);
        var layout = new ChromeLayoutSettings();
        layout.ExtensionZones[ChromeLayoutLogic.DefaultZone] = ["batch-rename"];
        Assert.Contains("batch-rename",
            ChromeLayoutLogic.Resolve(layout, ["batch-rename"])[ChromeLayoutLogic.DefaultZone]);
    }

    [Fact]
    public void SwitchOfferOnlyAppearsWhenTargetDiffers()
    {
        var applied = new ExtensionsContext { CurrentFolder = @"C:\a", SelectedPaths = [@"C:\a\1"] };
        var same = new ExtensionsContext { CurrentFolder = @"c:\A\", SelectedPaths = [@"C:\A\1"] };
        var other = new ExtensionsContext { CurrentFolder = @"C:\b" };
        Assert.Null(ExtensionContextLogic.SwitchLabel(false, @"C:\a", applied, same));
        Assert.NotNull(ExtensionContextLogic.SwitchLabel(false, @"C:\a", applied, other));
        Assert.Null(ExtensionContextLogic.SwitchLabel(true, @"C:\a", applied, same));
        Assert.Null(ExtensionContextLogic.SwitchLabel(true, @"C:\a", applied, other));
        Assert.Equal([@"C:\a"], ExtensionContextLogic.ParentsOf([@"C:\a\1", @"C:\a\2\"]));
    }

    [Fact]
    public void DockedWindowStaysOnScreen()
    {
        var work = (0d, 0d, 1920d, 1040d);
        Assert.Equal((908d, 50d), ExtensionContextLogic.DockBeside((100, 50, 800, 700), work, 800, 600));
        var (left, top) = ExtensionContextLogic.DockBeside((0, 0, 1920, 1040), work, 820, 640);
        Assert.InRange(left, 0, 1920 - 820);
        Assert.InRange(top, 0, 1040 - 640);
        Assert.True(ExtensionContextLogic.IsDriveRoot(@"D:\"));
        Assert.False(ExtensionContextLogic.IsDriveRoot(@"D:\work"));
    }

    [Fact]
    public void TemplateCountsImplicitFolders()
    {
        var template = new FolderTemplate { Name = "t", Folders = [@"a\b\c", @"a\d"] };
        var plan = FolderTemplateService.CreatePlan(_root, template, "p");
        Assert.Equal(5, plan.NewFolderCount);
        Assert.Equal(5, FolderTemplateService.CreateFolders(plan));

        var preview = FolderTemplateService.BuildSamplePreview(template, out var count);
        Assert.Equal(5, count);
        Assert.Equal("示例", Assert.Single(preview).Name);
    }

    // ---------- 批量重命名 ----------

    private static RenameSource[] Sources(params string[] names)
        => names.Select((name, i) => new RenameSource(@"C:\x\" + name, name, false, Now.AddDays(-i))).ToArray();

    private static RenamePreview Build(RenameRule rule, params string[] names)
        => BatchRenameRules.Build(Sources(names), rule, Now, _ => false);

    [Fact]
    public void ReplaceHighlightsOnlyTheChange()
    {
        var row = Build(new RenameRule { Find = "img", ReplaceWith = "旅行$1" }, "IMG_1.img").Rows[0];
        Assert.Equal("旅行$1_1.img", row.Item.NewName);
        Assert.Equal([new RenameSegment("旅行$1", true), new RenameSegment("_1.img", false)], row.Segments);
    }

    [Fact]
    public void RegexAffixAndFormatModes()
    {
        var regex = new RenameRule { Find = @"(\d+)-(\w+)", ReplaceWith = "$2-$1", UseRegex = true };
        Assert.Equal("a-12.txt", Build(regex, "12-a.txt").Rows[0].Item.NewName);
        Assert.NotNull(Build(regex with { Find = "(" }, "a.txt").RuleError);

        var affix = new RenameRule { Mode = RenameMode.Affix, Prefix = "{日期}-", Suffix = "-{序号}", Digits = 2 };
        Assert.Equal("20261230-b-02.txt", Build(affix, "a.txt", "b.txt").Rows[1].Item.NewName);

        var format = new RenameRule { Mode = RenameMode.Format, Template = "照片{序号}", StartNumber = 5 };
        Assert.Equal("照片005.jpg", Build(format, "a.jpg").Rows[0].Item.NewName);
        Assert.NotNull(Build(new RenameRule { Find = "a" }, "a.txt").Rows[0].Item.Error);
    }

    [Fact]
    public void SkippingConflictsLeavesACleanPreview()
    {
        var sources = Sources("a.txt", "b.txt", "c.txt");
        var rule = new RenameRule { Mode = RenameMode.Format, Template = "{序号}", Digits = 1 };
        bool Exists(string path) => path.EndsWith(@"\2.txt");
        var skips = BatchRenameRules.FindSkips(sources, rule, Now, Exists);
        var rest = BatchRenameRules.Build(sources.Where(s => !skips.Contains(s.Path)).ToList(), rule, Now, Exists);
        Assert.Equal(0, rest.ErrorCount);
        Assert.Equal(1, rest.RenameCount);
        Assert.Equal(2, Build(rule with { Template = "same" }, "a.txt", "b.txt").ErrorCount);
    }

    [Fact]
    public void OrderCanBeSortedAndMoved()
    {
        var sources = Sources("10.txt", "2.txt");
        Assert.Equal("2.txt", BatchRenameRules.Sort(sources, s => s, RenameSort.Name)[0].Name);
        Assert.Equal("2.txt", BatchRenameRules.Sort(sources, s => s, RenameSort.Modified)[0].Name);
        var list = new List<int> { 1, 2, 3 };
        BatchRenameRules.Move(list, 0, 3);
        Assert.Equal([2, 3, 1], list);
        BatchRenameRules.Move(list, 2, 0);
        Assert.Equal([1, 2, 3], list);
    }

    // ---------- 目录清理 ----------

    private string MakeFile(string name, int size, DateTime modified)
    {
        var path = Path.Combine(_root, name);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, new byte[size]);
        File.SetLastWriteTime(path, modified);
        return path;
    }

    [Fact]
    public void StaleLimitKeepsTheOldest()
    {
        for (var i = 0; i < 10; i++) MakeFile($"{i}.txt", 1, new DateTime(2020, 1, 20 - i));
        var result = DirectoryCleanupService.Scan(_root, new CleanupOptions(true, false, 5, 30, 3));
        Assert.Equal(10, result.StaleFileCount);
        Assert.Equal(["9.txt", "8.txt", "7.txt"], result.StaleFiles.Select(f => f.RelativePath));
    }

    [Fact]
    public void NestedEmptyFoldersCollapseAndAreRechecked()
    {
        Directory.CreateDirectory(Path.Combine(_root, @"top\mid\leaf"));
        Directory.CreateDirectory(Path.Combine(_root, @"used\empty"));
        MakeFile(@"used\f.txt", 1, DateTime.Now);
        var result = DirectoryCleanupService.Scan(_root, CleanupSelection.CreateOptions(true, false));
        Assert.Equal(["top", @"used\empty"], result.EmptyFolders.Select(f => f.RelativePath));
        var top = result.EmptyFolders[0];
        Assert.Equal(2, top.NestedCount);
        Assert.True(DirectoryCleanupService.IsUnchanged(top, true, false));
        MakeFile(@"top\mid\leaf\new.txt", 1, DateTime.Now);
        Assert.False(DirectoryCleanupService.IsUnchanged(top, true, false));

        var file = result.LargestFiles[0];
        Assert.True(DirectoryCleanupService.IsUnchanged(file, false, false));
        File.AppendAllText(file.Path, "more");
        Assert.False(DirectoryCleanupService.IsUnchanged(file, false, false));
    }

    [Fact]
    public void SelectionSpansCategoriesWithoutDuplicates()
    {
        var big = new CleanupEntry(@"C:\x\sub\big.iso", @"sub\big.iso", CleanupSelection.ToBytes(200), Now.AddDays(-800));
        var old = new CleanupEntry(@"C:\x\old.txt", "old.txt", 10, Now.AddDays(-100));
        var options = CleanupSelection.CreateOptions(true, false);
        var result = new CleanupResult(@"C:\x", Now, [], [big, old], [big, old], 2, 1, big.Size + 10, 0, 2, big.Size + 10)
        {
            SizeTotals = options.SizeThresholds.ToDictionary(t => t, t => big.Size >= t ? new CleanupTotal(1, big.Size) : default),
            AgeTotals = options.AgeThresholds.ToDictionary(t => t,
                t => t == 90 ? new CleanupTotal(2, big.Size + 10) : new CleanupTotal(1, big.Size)),
        };
        var selection = new CleanupSelection(result);
        Assert.Equal(CleanupCategory.Large, selection.FirstNonEmpty(100, 365));
        Assert.Equal(CleanupCategory.Stale, selection.FirstNonEmpty(1024, 365));

        selection.SetSelected(selection.Entries(CleanupCategory.Large, 100, 90)[0], true);
        foreach (var entry in selection.Entries(CleanupCategory.Stale, 100, 90)) selection.SetSelected(entry, true);
        Assert.Equal(new CleanupTotal(2, big.Size + 10), selection.SelectedTotal);
        Assert.Equal(1, selection.HiddenSelectedCount(selection.Entries(CleanupCategory.Large, 100, 90)));

        selection.Remove([big]);
        Assert.Equal(new CleanupTotal(1, 10), selection.Total(CleanupCategory.Stale, 100, 90));
        Assert.Equal(0, selection.Total(CleanupCategory.Large, 100, 90).Count);
        Assert.Equal("sub", CleanupSelection.Location(big));
    }
}
