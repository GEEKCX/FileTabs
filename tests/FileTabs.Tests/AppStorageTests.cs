using System.IO;
using System.Windows.Input;
using FileTabs;

namespace FileTabs.Tests;

/// <summary>
/// AppStorage fixes its data directory on first use, so the fixture must set
/// FILETABS_DATA_DIR before any test touches the type.
/// </summary>
public sealed class AppStorageFixture : IDisposable
{
    public string Root { get; } =
        Path.Combine(Path.GetTempPath(), $"filetabs-tests-{Guid.NewGuid():N}");

    public AppStorageFixture()
    {
        Directory.CreateDirectory(Root);
        Environment.SetEnvironmentVariable("FILETABS_DATA_DIR", Root);
    }

    public void Dispose()
    {
        Environment.SetEnvironmentVariable("FILETABS_DATA_DIR", null);
        try
        {
            Directory.Delete(Root, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // A leftover temp directory is harmless.
        }
    }
}

public sealed class AppStorageTests : IClassFixture<AppStorageFixture>
{
    private readonly AppStorageFixture _fixture;

    public AppStorageTests(AppStorageFixture fixture) => _fixture = fixture;

    // AppStorage owns fixed file names and the fixture is shared by the whole
    // class, so each test starts from an empty data directory.
    private static void ClearDataDirectory()
    {
        foreach (var path in Directory.EnumerateFileSystemEntries(AppStorage.DataDirectory))
        {
            if (Directory.Exists(path)) Directory.Delete(path, recursive: true);
            else File.Delete(path);
        }
    }

    [Fact]
    public void SessionRoundTripsAndUsesCompactJson()
    {
        ClearDataDirectory();

        // Guard: a fixture-ordering mistake must not write into the real
        // signed-in user's profile.
        Assert.Equal(
            Path.GetFullPath(_fixture.Root),
            AppStorage.DataDirectory);

        var session = new SessionData
        {
            Tabs = [@"C:\Windows", @"C:\Users"],
            ActiveIndex = 1,
            RecentlyClosed = [@"C:\Temp"],
            Pinned = [true, false],
            Titles = ["Windows", "Users"],
        };

        AppStorage.SaveSession(session);

        var text = File.ReadAllText(Path.Combine(AppStorage.DataDirectory, "session.json"));
        Assert.DoesNotContain("\n", text);

        var loaded = Assert.IsType<SessionData>(AppStorage.LoadSession());
        Assert.Equal(session.Tabs, loaded.Tabs);
        Assert.Equal(1, loaded.ActiveIndex);
        Assert.Equal(session.RecentlyClosed, loaded.RecentlyClosed);
        Assert.Equal(session.Pinned, loaded.Pinned);
        Assert.Equal(session.Titles, loaded.Titles);
    }

    [Fact]
    public void RecentLocationsRoundTrip()
    {
        ClearDataDirectory();

        var visited = new DateTime(2026, 11, 10, 12, 0, 0, DateTimeKind.Local);
        var locations = new List<RecentLocation>
        {
            new() { Path = @"C:\Windows", VisitedAt = visited },
            new() { Path = @"C:\Users", VisitedAt = visited.AddMinutes(-5) },
        };

        AppStorage.SaveRecentLocations(locations);

        var loaded = AppStorage.LoadRecentLocations();
        Assert.Equal(locations.Count, loaded.Count);
        Assert.Equal(@"C:\Windows", loaded[0].Path);
        Assert.Equal(visited, loaded[0].VisitedAt);
        Assert.Equal(@"C:\Users", loaded[1].Path);
    }

    [Fact]
    public void CorruptSessionIsArchivedAndIgnored()
    {
        ClearDataDirectory();

        var file = Path.Combine(AppStorage.DataDirectory, "session.json");
        File.WriteAllText(file, "{ not json");

        Assert.Null(AppStorage.LoadSession());
        Assert.True(File.Exists(file + ".bad"));
    }

    [Fact]
    public void SaveKeepsPreviousVersionAsBackup()
    {
        ClearDataDirectory();
        var file = Path.Combine(AppStorage.DataDirectory, "session.json");

        AppStorage.SaveSession(new SessionData { Tabs = ["old"] });
        AppStorage.SaveSession(new SessionData { Tabs = ["new"] });

        var backup = File.ReadAllText(file + ".bak");
        Assert.Contains("\"old\"", backup);
        var loaded = Assert.IsType<SessionData>(AppStorage.LoadSession());
        Assert.Equal(new[] { "new" }, loaded.Tabs);
    }

    [Fact]
    public void CorruptPrimaryIsRestoredFromBackup()
    {
        ClearDataDirectory();
        var file = Path.Combine(AppStorage.DataDirectory, "session.json");
        AppStorage.SaveSession(new SessionData { Tabs = ["old"] });
        AppStorage.SaveSession(new SessionData { Tabs = ["new"] });
        File.WriteAllText(file, "{ not json");

        var loaded = Assert.IsType<SessionData>(AppStorage.LoadSession());

        Assert.Equal(new[] { "old" }, loaded.Tabs);
        Assert.True(File.Exists(file + ".bad"));
        // The backup is promoted back to the primary path, so the next save
        // rotates from a known-good file instead of backing up the corruption.
        Assert.IsType<SessionData>(AppStorage.LoadSession());
    }

    [Fact]
    public void MissingPrimaryIsRestoredFromBackup()
    {
        ClearDataDirectory();
        var file = Path.Combine(AppStorage.DataDirectory, "session.json");
        AppStorage.SaveSession(new SessionData { Tabs = ["old"] });
        AppStorage.SaveSession(new SessionData { Tabs = ["new"] });
        File.Delete(file);

        var loaded = Assert.IsType<SessionData>(AppStorage.LoadSession());

        Assert.Equal(new[] { "old" }, loaded.Tabs);
        Assert.True(File.Exists(file));
    }

    [Fact]
    public void CorruptPrimaryAndBackupReturnNoSession()
    {
        ClearDataDirectory();
        var file = Path.Combine(AppStorage.DataDirectory, "session.json");
        AppStorage.SaveSession(new SessionData { Tabs = ["old"] });
        AppStorage.SaveSession(new SessionData { Tabs = ["new"] });
        File.WriteAllText(file, "{ not json");
        File.WriteAllText(file + ".bak", "{ not json");

        Assert.Null(AppStorage.LoadSession());
        Assert.True(File.Exists(file + ".bad"));
    }

    [Fact]
    public void FailedBackupKeepsPrimaryUnchanged()
    {
        ClearDataDirectory();
        var file = Path.Combine(AppStorage.DataDirectory, "session.json");
        AppStorage.SaveSession(new SessionData { Tabs = ["old"] });

        // Hold the backup path so both File.Replace and the copy fallback
        // fail. The save must leave the primary file untouched.
        using (var lockedBackup = new FileStream(
            file + ".bak", FileMode.Create, FileAccess.ReadWrite, FileShare.None))
        {
            AppStorage.SaveSession(new SessionData { Tabs = ["new"] });
        }

        var loaded = Assert.IsType<SessionData>(AppStorage.LoadSession());
        Assert.Equal(new[] { "old" }, loaded.Tabs);
    }

    [Fact]
    public void ClearingRenameHistoryRemovesBackup()
    {
        ClearDataDirectory();
        AppStorage.SaveRenameHistory(new RenameHistory
        {
            Items = [new RenameHistoryItem { OldPath = "a", NewPath = "b" }],
        });
        AppStorage.SaveRenameHistory(new RenameHistory
        {
            Items = [new RenameHistoryItem { OldPath = "c", NewPath = "d" }],
        });
        Assert.True(File.Exists(AppStorage.RenameHistoryPath + ".bak"));

        AppStorage.ClearRenameHistory();

        Assert.Null(AppStorage.LoadRenameHistory());
        Assert.False(File.Exists(AppStorage.RenameHistoryPath + ".bak"));
    }

    [Fact]
    public void RestoreLatestBackupsRestoresPreviousVersion()
    {
        ClearDataDirectory();
        var file = Path.Combine(AppStorage.DataDirectory, "session.json");
        AppStorage.SaveSession(new SessionData { Tabs = ["old"] });
        AppStorage.SaveSession(new SessionData { Tabs = ["new"] });

        var restored = AppStorage.RestoreLatestBackups();

        Assert.Equal(1, restored);
        var loaded = Assert.IsType<SessionData>(AppStorage.LoadSession());
        Assert.Equal(new[] { "old" }, loaded.Tabs);
        Assert.True(File.Exists(file + ".bak"));
    }

    [Fact]
    public void RestoreLatestBackupsSkipsCorruptBackup()
    {
        ClearDataDirectory();
        var file = Path.Combine(AppStorage.DataDirectory, "session.json");
        AppStorage.SaveSession(new SessionData { Tabs = ["old"] });
        AppStorage.SaveSession(new SessionData { Tabs = ["new"] });
        File.WriteAllText(file + ".bak", "{ not json");

        var restored = AppStorage.RestoreLatestBackups();

        Assert.Equal(0, restored);
        var loaded = Assert.IsType<SessionData>(AppStorage.LoadSession());
        Assert.Equal(new[] { "new" }, loaded.Tabs);
    }

    [Fact]
    public void LogCrashWritesSeparateLog()
    {
        ClearDataDirectory();

        AppStorage.LogCrash("test crash", new InvalidOperationException("boom"));

        var text = File.ReadAllText(
            Path.Combine(AppStorage.DataDirectory, "crash.log"));
        Assert.Contains("test crash", text);
        Assert.Contains("boom", text);
    }

    [Fact]
    public void OversizedLogIsRotated()
    {
        ClearDataDirectory();
        var file = Path.Combine(AppStorage.DataDirectory, "app.log");
        File.WriteAllText(file, new string('x', 1024 * 1024));

        AppStorage.Log("after rotation");

        Assert.True(File.Exists(file + ".1"));
        Assert.True(new FileInfo(file).Length < 1024 * 1024);
    }

    // ---------- 双栏视图设置（任务二） ----------

    [Fact]
    public void PerformanceSettingsRoundTripAndRestoreDefaults()
    {
        ClearDataDirectory();

        // 旧 settings.json 没有这些字段时保持普通模式默认值。
        Assert.True(new AppSettings().ShowDetailsPane);
        Assert.True(new AppSettings().AutoFolderSize);
        Assert.False(new AppSettings().DisableThumbnailViews);
        Assert.Equal(PerformanceSettingsLogic.ProfileDefault, new AppSettings().PerformanceProfile);

        // 一键低端预设写入后落盘，再读回逐项一致。
        var preset = new AppSettings();
        PerformanceSettingsLogic.ApplyLowEndPreset(preset);
        AppStorage.SaveSettings(preset);

        var loaded = Assert.IsType<AppSettings>(AppStorage.LoadSettings());
        Assert.Equal(PerformanceSettingsLogic.ProfileLowEnd, loaded.PerformanceProfile);
        Assert.False(loaded.ShowDetailsPane);
        Assert.False(loaded.ShowNativeSidebar);
        Assert.False(loaded.ShowBookmarkBar);
        Assert.False(loaded.AutoFolderSize);
        Assert.Equal(3, loaded.MaxLiveViews);
        Assert.Equal(30, loaded.IdleThresholdSeconds);
        Assert.True(loaded.DisableThumbnailViews);
        Assert.False(loaded.EnableHoverPrefetch);
        Assert.False(loaded.EnableAddressSuggestions);
        Assert.False(loaded.EnableWheelViewSwitch);
        Assert.True(loaded.DisableEffects);
        Assert.True(loaded.DisableLayeredPopups);
        Assert.True(loaded.DeferEverythingProbe);
        Assert.Equal(500, loaded.LocalSearchMaxResults);
        Assert.Equal(2_000, loaded.LocalSearchTimeBudgetMs);
        Assert.Equal(300, loaded.LocalSearchProgressIntervalMs);
        Assert.False(loaded.ShellThemeOnNavigate);
        Assert.Equal(PerformanceSettingsLogic.ShellRedrawInvalidate, loaded.ShellRedrawMode);

        // 恢复默认再落盘，读回回到普通模式。
        PerformanceSettingsLogic.ApplyDefaults(loaded);
        AppStorage.SaveSettings(loaded);
        var restored = Assert.IsType<AppSettings>(AppStorage.LoadSettings());
        Assert.Equal(PerformanceSettingsLogic.ProfileDefault, restored.PerformanceProfile);
        Assert.True(restored.ShowDetailsPane);
        Assert.True(restored.AutoFolderSize);
        Assert.Equal(8, restored.MaxLiveViews);
        Assert.Equal(120, restored.IdleThresholdSeconds);
        Assert.Equal(2_000, restored.LocalSearchMaxResults);
        Assert.Equal(5_000, restored.LocalSearchTimeBudgetMs);
        Assert.Equal(100, restored.LocalSearchProgressIntervalMs);
        Assert.Equal(PerformanceSettingsLogic.ShellRedrawUpdateNow, restored.ShellRedrawMode);
    }

    [Fact]
    public void PerformanceSettingsMissingFieldsFallBackToDefaults()
    {
        ClearDataDirectory();

        var file = Path.Combine(AppStorage.DataDirectory, "settings.json");
        File.WriteAllText(file, "{}");

        var loaded = Assert.IsType<AppSettings>(AppStorage.LoadSettings());
        Assert.Equal(PerformanceSettingsLogic.ProfileDefault, loaded.PerformanceProfile);
        Assert.True(loaded.AutoFolderSize);
        Assert.Equal(8, loaded.MaxLiveViews);
        Assert.Equal(120, loaded.IdleThresholdSeconds);
        Assert.True(loaded.EnableHoverPrefetch);
        Assert.Equal(2_000, loaded.LocalSearchMaxResults);
        Assert.Equal(5_000, loaded.LocalSearchTimeBudgetMs);
        Assert.Equal(100, loaded.LocalSearchProgressIntervalMs);
        Assert.Equal(PerformanceSettingsLogic.ShellRedrawUpdateNow, loaded.ShellRedrawMode);
    }

    [Fact]
    public void FavoritesMenuSettingDefaultsOnAndPersists()
    {
        ClearDataDirectory();

        // 旧 settings.json 没有该字段时保持默认开启，不改变既有行为。
        Assert.True(new AppSettings().EnableFavoritesMenu);

        AppStorage.SaveSettings(new AppSettings { EnableFavoritesMenu = false });
        var loaded = Assert.IsType<AppSettings>(AppStorage.LoadSettings());
        Assert.False(loaded.EnableFavoritesMenu);
    }

    [Fact]
    public void SecondPaneSettingsDefaultAndRoundTrip()
    {
        ClearDataDirectory();

        // 默认值：单栏、副窗格从"此电脑"开始、宽度对半。
        var fresh = new AppSettings();
        Assert.False(fresh.ShowSecondPane);
        Assert.Equal(BrowserTab.ThisPc, fresh.SecondPanePath);
        Assert.Equal(0.5, fresh.SecondPaneWidthRatio, 9);

        AppStorage.SaveSettings(new AppSettings
        {
            ShowSecondPane = true,
            SecondPanePath = @"D:\Projects\FileTabs",
            SecondPaneWidthRatio = 0.3,
        });

        var loaded = Assert.IsType<AppSettings>(AppStorage.LoadSettings());
        Assert.True(loaded.ShowSecondPane);
        Assert.Equal(@"D:\Projects\FileTabs", loaded.SecondPanePath);
        Assert.Equal(0.3, loaded.SecondPaneWidthRatio, 9);
    }

    [Fact]
    public void ReboundShortcut_LoadsFromSettingsAndRoutesFromShell()
    {
        ClearDataDirectory();

        // 用户把 QuickLook 从 Ctrl+Q 改绑到 Ctrl+P，写入 settings.json。
        var file = Path.Combine(AppStorage.DataDirectory, "settings.json");
        File.WriteAllText(file, """
            {
              "Shortcuts": {
                "QuickLook": { "Modifiers": 2, "Key": "P" }
              }
            }
            """);

        var loaded = Assert.IsType<AppSettings>(AppStorage.LoadSettings());
        var bindings = loaded.GetShortcutBindings();

        // 改绑值确实被加载，且能在 shell 视图里被识别为窗口快捷键。
        Assert.Equal(Key.P, bindings[ShortcutAction.QuickLook].WpfKey);
        Assert.True(ShellShortcutRouting.HasBindingFor(bindings, 'P', shift: false));
        // 原来的默认键不再命中。
        Assert.False(ShellShortcutRouting.HasBindingFor(bindings, 'Q', shift: false));
    }

    [Fact]
    public void SecondPaneSettingsMissingFieldsFallBackToDefaults()
    {
        ClearDataDirectory();

        // 直接写一份缺字段的 JSON 再读回，模拟旧版 settings.json 的升级
        // 路径：反序列化必须落到属性默认值，而不是 0/空串。
        var file = Path.Combine(AppStorage.DataDirectory, "settings.json");
        File.WriteAllText(file, "{}");

        var loaded = Assert.IsType<AppSettings>(AppStorage.LoadSettings());
        Assert.False(loaded.ShowSecondPane);
        Assert.Equal(BrowserTab.ThisPc, loaded.SecondPanePath);
        Assert.Equal(0.5, loaded.SecondPaneWidthRatio, 9);
    }

    [Fact]
    public void CorruptSettingsWithFolderViewsIsRestoredFromBackup()
    {
        ClearDataDirectory();
        var file = Path.Combine(AppStorage.DataDirectory, "settings.json");

        // 用应用的保存路径写入一份含 FolderViews 的合法配置，再复制成 .bak。
        AppStorage.SaveSettings(new AppSettings
        {
            FolderViews = new List<FolderViewEntry>
            {
                new() { Path = @"C:\work", Tag = "Details", UpdatedAt = DateTime.Now },
            },
        });
        File.Copy(file, file + ".bak");
        File.WriteAllText(file, "{ broken json");

        var loaded = Assert.IsType<AppSettings>(AppStorage.LoadSettings());
        Assert.Single(loaded.FolderViews);
        Assert.Equal(@"C:\work", loaded.FolderViews[0].Path);
    }

    [Fact]
    public void SyncSecondPaneDefaultsOffAndRoundTrips()
    {
        ClearDataDirectory();

        // 默认关闭：既有用户升级后行为不变。
        Assert.False(new AppSettings().SyncSecondPane);

        AppStorage.SaveSettings(new AppSettings { SyncSecondPane = true });

        var loaded = Assert.IsType<AppSettings>(AppStorage.LoadSettings());
        Assert.True(loaded.SyncSecondPane);
    }

    [Fact]
    public void CloseToTrayDefaultsOffAndRoundTrips()
    {
        ClearDataDirectory();

        Assert.False(new AppSettings().CloseToTray);

        AppStorage.SaveSettings(new AppSettings { CloseToTray = true });

        var loaded = Assert.IsType<AppSettings>(AppStorage.LoadSettings());
        Assert.True(loaded.CloseToTray);
    }

    [Fact]
    public void CloseToTrayShouldHideDecisionCoversAllBranches()
    {
        // 关闭到托盘关闭：普通关闭直接退出。
        Assert.False(MainWindow.ShouldHideToTray(
            closeToTray: false, forceExit: false, isSessionEnding: false));
        // 开启时普通点关闭按钮：隐藏到托盘。
        Assert.True(MainWindow.ShouldHideToTray(
            closeToTray: true, forceExit: false, isSessionEnding: false));
        // 托盘右键「退出」必须放行。
        Assert.False(MainWindow.ShouldHideToTray(
            closeToTray: true, forceExit: true, isSessionEnding: false));
        // 系统关机/注销必须放行。
        Assert.False(MainWindow.ShouldHideToTray(
            closeToTray: true, forceExit: false, isSessionEnding: true));
    }

    // ---------- 未知字段往返（任务二） ----------

    [Fact]
    public void UnknownSettingsFieldsSurviveSaveRoundTrip()
    {
        ClearDataDirectory();
        var file = Path.Combine(AppStorage.DataDirectory, "settings.json");
        File.WriteAllText(file, """
            { "ShowPreviewPane": true, "FutureFeature": { "level": 3 }, "FutureFlag": "keep" }
            """);

        var loaded = Assert.IsType<AppSettings>(AppStorage.LoadSettings());
        // 已知字段照常绑定，未知字段进 ExtensionData。
        Assert.True(loaded.ShowPreviewPane);
        // 旧 settings.json 没有双栏书签栏开关：读入取默认（开），保持原行为。
        Assert.True(loaded.HideBookmarkBarInDualPane);
        Assert.NotNull(loaded.ExtensionData);
        Assert.True(loaded.ExtensionData!.ContainsKey("FutureFeature"));

        AppStorage.SaveSettings(loaded);

        var saved = File.ReadAllText(file);
        Assert.Contains("FutureFeature", saved);
        Assert.Contains("\"FutureFlag\"", saved);
        Assert.Contains("level", saved);

        // 写回的文件再读一次，未知字段仍然可读（结构没有丢失）。
        var reloaded = Assert.IsType<AppSettings>(AppStorage.LoadSettings());
        Assert.Equal(3, reloaded.ExtensionData!["FutureFeature"].GetProperty("level").GetInt32());
        Assert.Equal("keep", reloaded.ExtensionData["FutureFlag"].GetString());
    }

    [Fact]
    public void UnknownSessionFieldsSurviveSaveRoundTrip()
    {
        ClearDataDirectory();
        var file = Path.Combine(AppStorage.DataDirectory, "session.json");
        File.WriteAllText(file, """
            { "Tabs": ["C:/Windows"], "ActiveIndex": 0, "FuturePaneState": { "ratio": 0.4 } }
            """);

        var loaded = Assert.IsType<SessionData>(AppStorage.LoadSession());
        Assert.Equal(new[] { "C:/Windows" }, loaded.Tabs);
        Assert.NotNull(loaded.ExtensionData);
        Assert.True(loaded.ExtensionData!.ContainsKey("FuturePaneState"));

        AppStorage.SaveSession(loaded);

        var saved = File.ReadAllText(file);
        Assert.Contains("FuturePaneState", saved);
        Assert.Contains("0.4", saved);
    }

    [Fact]
    public void SettingsWithoutUnknownFieldsLoadsWithEmptyExtensionData()
    {
        ClearDataDirectory();
        var file = Path.Combine(AppStorage.DataDirectory, "settings.json");
        File.WriteAllText(file, "{ \"Theme\": \"Dark\" }");

        var loaded = Assert.IsType<AppSettings>(AppStorage.LoadSettings());
        Assert.Equal(nameof(AppTheme.Dark), loaded.Theme);
        // 没有未知字段时扩展字典为空（而不是抛异常或占位失败）。
        Assert.True(loaded.ExtensionData is null || loaded.ExtensionData.Count == 0);
    }

    [Fact]
    public void NullJsonRootIsTreatedAsCorruptAndFallsBackToBackup()
    {
        ClearDataDirectory();
        var file = Path.Combine(AppStorage.DataDirectory, "session.json");
        AppStorage.SaveSession(new SessionData { Tabs = [@"C:\Kept"] });
        // 第二次保存把第一版轮换到 .bak；随后主文件被写成 JSON 根 null。
        AppStorage.SaveSession(new SessionData { Tabs = [@"C:\Newest"] });
        File.WriteAllText(file, "null");

        var loaded = Assert.IsType<SessionData>(AppStorage.LoadSession());

        Assert.Equal(new[] { @"C:\Kept" }, loaded.Tabs);
        Assert.True(File.Exists(file + ".bad"));
        Assert.StartsWith("{", File.ReadAllText(file).TrimStart());
    }

    [Fact]
    public void NullValuedSessionPropertiesLoadAsEmptyLists()
    {
        ClearDataDirectory();
        File.WriteAllText(Path.Combine(AppStorage.DataDirectory, "session.json"),
            """{ "Tabs": null, "RecentlyClosed": null, "Pinned": null, "Titles": null }""");

        var loaded = Assert.IsType<SessionData>(AppStorage.LoadSession());

        Assert.NotNull(loaded.Tabs);
        Assert.NotNull(loaded.RecentlyClosed);
        Assert.NotNull(loaded.Pinned);
        Assert.NotNull(loaded.Titles);
        Assert.Empty(loaded.RecentlyClosed);
        Assert.Empty(loaded.Tabs);
    }

    [Fact]
    public void NullValuedSettingsPropertiesAreNormalized()
    {
        ClearDataDirectory();
        File.WriteAllText(Path.Combine(AppStorage.DataDirectory, "settings.json"),
            """{ "FolderViews": null, "Extensions": null, "Shortcuts": null }""");

        var loaded = Assert.IsType<AppSettings>(AppStorage.LoadSettings());

        Assert.NotNull(loaded.FolderViews);
        Assert.NotNull(loaded.Extensions);
        Assert.NotNull(loaded.Extensions.Enabled);
        Assert.False(loaded.IsExtensionEnabled("quick-look"));
        Assert.Equal(ShortcutDescriber.Defaults.Count, loaded.GetShortcutBindings().Count);
    }

    [Fact]
    public void SaveSettingsRoundTripsNaNWindowSentinel()
    {
        ClearDataDirectory();
        var settings = new AppSettings { WindowLeft = double.NaN, WindowTop = double.NaN };

        AppStorage.SaveSettings(settings);

        var loaded = Assert.IsType<AppSettings>(AppStorage.LoadSettings());
        Assert.True(double.IsNaN(loaded.WindowLeft));
        Assert.True(double.IsNaN(loaded.WindowTop));
        // 旧版本曾把 NaN 写成 (0,0)；两个哨兵都表示"没有保存的位置"。
        Assert.False(WindowPlacementLogic.HasSavedPosition(loaded.WindowLeft, loaded.WindowTop));
        Assert.False(WindowPlacementLogic.HasSavedPosition(0, 0));
        Assert.True(WindowPlacementLogic.HasSavedPosition(100, 200));
    }

    [Fact]
    public void SuspendedSettingsWritesAreDroppedUntilResumed()
    {
        ClearDataDirectory();
        var file = Path.Combine(AppStorage.DataDirectory, "settings.json");
        AppStorage.SaveSettings(new AppSettings { NewTabPath = @"C:\Before" });
        var before = File.ReadAllText(file);

        AppStorage.SuspendSettingsWrites(true);
        try
        {
            AppStorage.SaveSettings(new AppSettings { NewTabPath = @"C:\During" });
            Assert.Equal(before, File.ReadAllText(file));
        }
        finally
        {
            AppStorage.SuspendSettingsWrites(false);
        }

        AppStorage.SaveSettings(new AppSettings { NewTabPath = @"C:\After" });
        Assert.Equal(@"C:\After",
            Assert.IsType<AppSettings>(AppStorage.LoadSettings()).NewTabPath);
    }

    [Fact]
    public void AsyncBookmarkSaveKeepsLatestSnapshotAndBackup()
    {
        ClearDataDirectory();
        AppStorage.SaveBookmarksAsync(
        [
            new Bookmark { Name = "Old", Path = @"C:\Old", IsFolder = true },
        ]);
        AppStorage.SaveBookmarksAsync(
        [
            new Bookmark { Name = "New", Path = @"C:\New", IsFolder = false },
        ]);
        AppStorage.WaitForPendingWrites(TimeSpan.FromSeconds(2));

        var loaded = AppStorage.LoadBookmarks();
        var only = Assert.Single(loaded);
        Assert.Equal("New", only.Name);
        Assert.Equal(@"C:\New", only.Path);
        Assert.False(only.IsFolder);

        AppStorage.SaveBookmarksAsync(
        [
            new Bookmark { Name = "Later", Path = @"C:\Later", IsFolder = true },
        ]);
        AppStorage.WaitForPendingWrites(TimeSpan.FromSeconds(2));

        var backup = Path.Combine(AppStorage.DataDirectory, "bookmarks.json.bak");
        Assert.True(File.Exists(backup));
        Assert.Contains("New", File.ReadAllText(backup));
        Assert.Equal("Later", Assert.Single(AppStorage.LoadBookmarks()).Name);
    }

    [Fact]
    public void SynchronousSessionSaveLandsAfterQueuedAsyncWrites()
    {
        ClearDataDirectory();
        for (var i = 0; i < 20; i++)
        {
            AppStorage.SaveSessionAsync(new SessionData { Tabs = [$@"C:\Async{i}"] });
        }

        AppStorage.SaveSession(new SessionData { Tabs = [@"C:\Final"] });

        // 同步保存返回时最终内容必须已落盘，不会被更早排队的异步快照覆盖。
        var loaded = Assert.IsType<SessionData>(AppStorage.LoadSession());
        Assert.Equal(new[] { @"C:\Final" }, loaded.Tabs);
        AppStorage.WaitForPendingWrites(TimeSpan.FromSeconds(2));
        Assert.Equal(new[] { @"C:\Final" },
            Assert.IsType<SessionData>(AppStorage.LoadSession()).Tabs);
    }
}
