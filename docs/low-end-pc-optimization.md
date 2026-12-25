# 低端电脑性能优化分析

> 目标机型：4–8 GB 内存、无独立显卡、机械硬盘或慢速 SATA SSD 的 Windows 机器。
> 方法：逐文件阅读 `D:\Projects\FileTabs`（分支 `master`，`86ccafb`）源码，只记录能在代码里定位到的行为；行号以该提交为准，并已按 `docs/low-end-pc-review-r1.md` 第 1 轮复核意见修订。
> 范围：第 1 轮仅分析 + 给出设置项与实现难度；**第 2 轮（2026-12-25，分支 `legion/charlie`）已按第 9 节第 1–15 项落地实现**，每项的 key、生效位置与测试见文末「11. 已实现（第 2 轮）」。第 16–20 项未实现（原因见该章）。

> **第 2 轮实现摘要**：基于 `master@86ccafb`，在独立 worktree `D:\Projects\FileTabs-charlie` 的分支 `legion/charlie` 提交，未 push。第 9 节「进预设=是」的 15 项全部落地，共 19 个设置 key（新增 16 个 + 已有 3 个），设置界面新增「低端电脑 / 性能」面板（总开关 + 各项独立控件 + 恢复默认），保存走现有 `AppStorage.SaveSettings` 机制，确定后立即生效。`dotnet build FileTabs.csproj` 0 错误（仅既有 NU1701 ×4 与 CA2014 ×1 警告）；`dotnet test tests/FileTabs.Tests/FileTabs.Tests.csproj` **585/585 通过、0 失败**（新增 12 个测试：`PerformanceSettingsTests` 9 个 + `AppStorageTests` 2 个 + `SourceGuardTests` 1 个）。第 2 轮复核（`docs/low-end-pc-review-r2.md`）的 1 项 P0 与 P2 已修正，见 11.4。未在真实低端机 / 真实 GUI 上手动验收，也未做运行时性能复测。

> **最终交付摘要（第 3 轮收尾，2026-12-25）**
>
> - **合并**：`legion/charlie` → `master` 本地合并为 **fast-forward**，无冲突，`86ccafb..aca0220`；合并后 `master` 源码提交为 `aca0220`（`3fcc200` 实现 + `aca0220` 复核修正）。未 push。合并时主仓库里未跟踪的旧版 `docs/low-end-pc-optimization.md`、`docs/low-end-pc-review-r1.md` 已由分支内最新版本取代，`docs/low-end-pc-review-r2.md` 一并带入；`.alma/` 未动。
> - **构建（master@aca0220）**：`D:\Programs\dotnet\dotnet.exe build FileTabs.csproj -nologo` → **0 错误**，8 条警告（均为既有 NU1701 / CA2014，非本次改动引入），退出码 0。
> - **测试（master@aca0220）**：`D:\Programs\dotnet\dotnet.exe test tests/FileTabs.Tests/FileTabs.Tests.csproj -nologo` → **585/585 通过、0 失败、0 跳过**，退出码 0；`SettingsWindow` 已在 STA 线程构造验证通过（第 2 轮复核修复 P0 后）。
> - **设置项最终清单：19 个 key**（16 个新增 + 3 个已有），覆盖第 9 节第 1–15 项；其中 `PerformanceProfile` 为总开关，其余 18 个为功能项。入口在 `Views/SettingsWindow.xaml` 导航「低端电脑 / 性能」+ `PanelPerformance`（总开关 + 各项独立控件 + 恢复默认）；持久化为 `Services/AppStorage.cs:182-230` 的 `AppSettings` 属性；预设/恢复默认/夹取为 `Models/PerformanceSettingsLogic.cs` 的 `ApplyLowEndPreset` / `ApplyDefaults`；保存后由 `Views/MainWindow.xaml.cs:791-802` 在对话框返回 `true` 时调用 `Views/MainWindow.Performance.cs:95` `ApplyPerformanceSettingsAfterDialog` 立即生效（边界项见下表「何时生效」）。

| # | 设置 key | 默认值 | 低端档值 | 生效位置 | 何时生效 |
|---|---|---|---|---|---|
| 1 | `ShowDetailsPane` | `true` | `false` | `Controls/BrowserTab.cs:351`；`Views/MainWindow.xaml.cs:604`、`:843-849`；`Controllers/DualPaneController.cs:545-551` | 启动 / 设置确定后 |
| 2 | `ShowNativeSidebar` | `true` | `false` | `Controls/BrowserTab.cs:345`；`Views/MainWindow.xaml.cs:829-833`；`Controllers/DualPaneController.cs:506` | 启动 / 设置确定后 |
| 3 | `AutoFolderSize` | `true` | `false` | `Controllers/FileCommandCoordinator.cs:680-684`（关闭时取消递归统计）；`Views/MainWindow.Performance.cs:121-125` 刷新状态栏 | 状态栏快照时 / 设置确定后 |
| 4 | `MaxLiveViews` | `8` | `3` | `Controllers/TabStripController.cs:629` `ResolveMaxLiveViews` → `Models/TabHibernationPolicy.cs` 四参重载；`TabStripController.cs:831` `ReevaluateHibernation` | 休眠评估时 / 设置确定后 |
| 5 | `IdleThresholdSeconds` | `120` | `30` | `Controllers/TabStripController.cs:644-645` → `TabHibernationPolicy.SelectForHibernation` 四参重载 | 休眠评估时 |
| 6 | `DisableThumbnailViews` | `false` | `true` | `Controls/BrowserTab.cs:1233-1241` `SetViewMode` 收口、`:1701-1707` 滚轮阶梯；`Views/MainWindow.xaml.cs:991-996`、`:1091-1095`、`:1024`；`Views/MainWindow.Performance.cs:83-92`、`:104-119` | 视图切换时 / 设置确定后 |
| 7 | `EnableHoverPrefetch` | `true` | `false` | `Controllers/TabStripController.cs:289` `PrefetchTab`、`:799` 悬停入口；`:824` `CancelHoverPrefetch`（`MainWindow.Performance.cs:101` 调用） | 悬停时 / 设置确定后 |
| 8 | `EnableAddressSuggestions` | `true` | `false` | `Controllers/AddressOmniboxController.cs:770-776` `QueueAddressSuggestions`、`:840-843` `ApplyAddressSuggestionSetting`（`MainWindow.Performance.cs:100` 调用） | 地址栏输入时 / 设置确定后 |
| 9 | `EnableWheelViewSwitch` | `true` | `false` | `Controls/BrowserTab.cs:1701` `StepViewByWheel`、`:1510` Ctrl+滚轮子类化入口 | 滚轮事件时 / 设置确定后 |
| 10 | `DisableEffects` | `false` | `true` | `Views/MainWindow.Performance.cs:44-81`（收藏夹卡片阴影、主窗弹窗动画）；`Views/DropPointWindow.cs:489` 计数动画；`Views/SettingsWindow.xaml.cs:379-392` 设置页 7 个下拉框弹窗动画 | 启动 / 设置确定后 |
| 11 | `DisableLayeredPopups` | `false` | `true` | `Views/MainWindow.Performance.cs:56-80`（主窗 8 个 `Popup` 的 `AllowsTransparency` 与圆角/留白） | 启动 / 设置确定后 |
| 12 | `DeferEverythingProbe` | `false` | `true` | `Views/MainWindow.xaml.cs:147-150` 启动门控；`Controllers/OmniboxSearchCoordinator.cs:113-118` `EnsureEverythingProbed`、`:148` `FocusSearchBox`；`Views/MainWindow.Performance.cs:102-105` 由开转关时立即补探测 | 启动 / 首次聚焦或打开搜索 / 设置确定后 |
| 13 | `LocalSearchMaxResults` | `2000` | `500` | `Models/PerformanceSettingsLogic.cs:142-149` `BuildLocalSearchOptions` → `Controllers/OmniboxSearchCoordinator.cs:645` `RunLocalSearchAsync`；`:709`、`:743` 提示文案 | 本地搜索时 |
| 13 | `LocalSearchTimeBudgetMs` | `5000` | `2000` | 同上 | 本地搜索时 |
| 13 | `LocalSearchProgressIntervalMs` | `100` | `300` | 同上 | 本地搜索时 |
| 14 | `ShellThemeOnNavigate` | `true` | `false` | `Controls/BrowserTab.cs:384`（首次主题下发保留，深色模式必需）、`:397`（Background 第二遍受此门控） | 每次导航完成时 |
| 14 | `ShellRedrawMode` | `RdwUpdateNow` | `RdwInvalidate` | `App/ThemeManager.cs:237-242` `ShouldUseImmediateRedraw` 决定重绘 flags；`Models/PerformanceSettingsLogic.cs:163-170` | 每次主题下发时 |
| 15 | `ShowBookmarkBar` | `true` | `false` | `Controllers/DualPaneController.cs:520-535` `SyncWindowOverrides`（`Views/MainWindow.xaml.cs:856` 调用）；启动 `Views/MainWindow.xaml.cs:589` | 启动 / 设置确定后 |
| — | `PerformanceProfile`（总开关） | `Default` | `LowEnd` | `Models/PerformanceSettingsLogic.cs:40` `IsLowEndProfile`、`:52-80` `ApplyLowEndPreset`；界面 `Views/SettingsWindow.xaml.cs:226-274` 总开关联动回填 | 切换总开关时改界面值，点「确定」后落盘 |

> 表内共 19 个 key：18 个功能项（其中第 13 项含 3 个 key、第 14 项含 2 个 key）+ 1 个总开关 `PerformanceProfile`。低端档值由 `ApplyLowEndPreset` 写入且与第 9 节逐项一致；`ApplyDefaults` 恢复上述 15 项默认值与 `PerformanceProfile=Default`，不动主题、会话恢复、扩展等其他设置。

---

## 0. 先看结论（按低端机影响排序）

1. **每个标签页都是一个宿主了原生 Explorer 的 `ExplorerBrowser` 控件**，常驻的活视图越多，原生 shell 子窗口、主题消息与缩略图解码的存量越大。默认同时允许 8 个活视图（`MaxLiveViews = 8`，`Models/TabHibernationPolicy.cs:19`）。源码注释给的单标签量级是「每个标签数 MB」（`Controllers/TabStripController.cs:88`、`617`），8 个活视图按此估算为数十 MB 量级，**未实测**。
2. **每次导航完成都会跑两遍壳层主题下发**：`NavigationComplete` 先在前景调一次 `ApplyShellTheme()`（`Controls/BrowserTab.cs:384`），再在 `DispatcherPriority.Background` 调第二次（`392-397`）。每次下发会枚举壳层子窗口树，对每个匹配 `ThemedShellClasses` 的子窗口发 **1 次** `SendMessageTimeout(WM_THEMECHANGED)`（`App/ThemeManager.cs:229-230`，上限 200 ms），再对根窗口发 **1 次**（`235-236`），最后 `RedrawWindow(..., RdwAllChildren | RdwUpdateNow)`（`237-238`）等待重绘完成。慢盘上切目录会发涩。
3. **首屏前真正同步的工作**：解析整份 `MainWindow.xaml`、创建 12 个控制器、执行 `Startup()`（含 `RestoreSession`，但恢复的标签只建元数据，**只物化保存的 active 标签 1 个视图**，`Controllers/SessionCoordinator.cs:69-117`、`Controllers/TabStripController.cs:517-528`）。Everything 探测（内部 `Task.Run`，`Controllers/OmniboxSearchCoordinator.cs:78`）与更新检查（先 `await Task.Delay(10s)`，`Views/MainWindow.xaml.cs:885`）都在后台，不阻塞首帧。便携版单文件还要先自解压。
4. **状态栏/文件夹大小**：只要选中的全是文件夹（包括**只选中一个文件夹**，`Services/ShellViewQuery.cs:114-174` 中单选文件夹也满足 `AllFolders=true`），就会触发递归 `FileSystemEnumerable<long>`（`Services/FolderSizeCache.cs:228`）统计大小，即使只是单击选中（`Controllers/FileCommandCoordinator.cs:680-683`）。同一路径上，每次选择变化还会在 UI 线程做一次 O(n) 的选择快照（`Services/ShellViewQuery.cs:118-160`），全选大量文件夹时逐项 COM `GetDisplayName`（见 8.3）。机械盘上大目录树一次递归扫描就是数秒 I/O。
5. **搜索的本地兜底**：没有 Everything 时，对**当前文件夹（或用户显式选择的范围）**做 BFS 递归枚举（`Controllers/OmniboxSearchCoordinator.cs:308-311` `LocalSearchRoot()`；默认范围菜单是「此电脑」，本地模式下显示为「当前文件夹」，`313-320`），上限 2000 条 / 5 s，且每 100 ms 把结果列表整体替换重绘一次，最多 2000 行；这期间 UI 线程会被拖住。
6. **视觉效果**：Mica/Acrylic 已经刻意关闭（`WindowBackdropType.None`），但仍有大量 `AllowsTransparency="True"` 的分层窗口/弹出层、`DropShadowEffect`、`PopupAnimation="Fade"` 与 `DoubleAnimation`。分层窗口走软件合成，在无独显机器上会放大重绘开销。
7. **缩略图**：应用本身**没有**缩略图缓存；缩略图完全依赖原生 shell 的 `Thumbnail`/`LargeIcon`/`ExtraLargeIcon` 视图模式，`ViewWheelLadder` 最高可到 256 px，Windows 的 thumbcache 不受应用控制。大图片目录用大图标视图会持续触发解码。
8. **文件监听**：应用**没有** `FileSystemWatcher`、没有自建索引；变更通知由原生 shell 视图自己处理。唯一外部依赖是 Everything（启动探测 + 搜索时每 30 s 复测）。

---

## 1. 启动与首屏

### 1.1 启动路径：首屏前真正同步的工作

- **涉及文件与行号**
  - `App/Program.cs:15` `Main`：在进入 WPF 前依次处理 `--shell-open`、`--install-redirect`、`--uninstall-redirect`（`56-66`）、`--api`、`--bench` 分支；普通启动走 `Program.cs:81-83`（`new App(); app.InitializeComponent(); app.Run()`）。
  - `App/App.xaml.cs:43` `OnStartup`；`App/App.xaml.cs:51-62` 单实例互斥体；`App/App.xaml.cs:186` `new MainWindow()`；`App/App.xaml.cs:200` `main.Show()`；`App/App.xaml.cs:250` `PipeServerLoopAsync` 启动即起一个后台 `Task`（量很小）。
  - `Views/MainWindow.xaml.cs:87` 构造函数：`94-105` 一次性创建 12 个控制器，`106` `InitializeComponent()` 解析整份 `MainWindow.xaml`（约 1500+ 行），`146` `ProbeEverythingAvailability()`（内部 `Task.Run`，`Controllers/OmniboxSearchCoordinator.cs:72-78`，不阻塞首帧），`147` `CheckForUpdatesOnStartupAsync()`（先 `await Task.Delay(10s)`，`Views/MainWindow.xaml.cs:885`，不阻塞首帧），`150-157` 创建 `IdleMemoryTrimmer`。
- **为什么吃资源**：首屏出现前真正同步的是 XAML 解析、12 个控制器和 `Startup()`（含 `RestoreSession`）；机械盘上 XAML 与程序集首次读取的页错误会直接拉长首帧时间。Everything 探测与更新检查在后台启动，本身不卡首帧，但会在启动后短时间内与首屏争抢 I/O 与网络。
- **对应设置项**
  - 现有：`AutoCheckUpdates`（默认 `true`，`Services/AppStorage.cs:151`；启动时在 `Views/MainWindow.xaml.cs:877` 读取）→ 低端档 `false`（收益小：只是省掉启动 10 s 后一次 HTTP 请求，24 h 节流）。
  - 新增（第 2 轮）：`DeferEverythingProbe`（默认 `false` → 低端 `true`，推迟到首次打开搜索面板/聚焦搜索框再探测，否则首搜会落到本地扫描）；`StartupMinimal`（低端 `true`，延迟初始化非首屏控制器）。
- **实现难度**：中。探测器本身就是后台任务，改的是探测时机（`OmniboxSearchCoordinator.cs:72` 与 `Views/MainWindow.xaml.cs:146`），需要把首次探测挂到搜索面板打开/搜索框获焦时；`StartupMinimal` 需要梳理 12 个控制器的时序依赖。

### 1.2 便携版单文件自解压

- **涉及文件与行号**：`publish.ps1:83-111` 便携发布启用 `PublishSingleFile=true`、`IncludeNativeLibrariesForSelfExtract=true`、`EnableCompressionInSingleFile=false`；`publish.ps1:88` 便携发布同样带 `PublishReadyToRun=true`；安装版 `publish.ps1:49-82` 使用目录发布，其中 `60/72` 行开启 `PublishReadyToRun=true`，便携版 `88/102` 行也均开启；「安装版省掉单文件版每次冷启动的自解压开销」的说明在 `CHANGELOG.md:206`。
- **为什么吃资源**：单文件版首次运行需要把原生库解压到临时目录，机械盘上冷启动会多出可观的顺序写/读；解压后的页缓存也占用内存。
- **对应设置项**：非设置项，属于分发方式。低端档建议引导用户用安装版（ReadyToRun 目录发布）。
- **实现难度**：低（仅文档/发布说明层面）。

### 1.3 每个标签页的 Materialize 成本

- **涉及文件与行号**
  - `Controls/BrowserTab.cs:329` `Materialize`：创建 `ExplorerBrowser` 宿主；`340-353` 按设置应用窗格可见性（Commands / Navigation / Preview / Details）。
  - `Controls/BrowserTab.cs:199` `PrewarmNavigation`、`214` `ParseShellLocationAsync`、`508` `ResolveAndNavigateAsync`。
  - `Views/MainWindow.xaml.cs:455-483` `Startup()`：依次 `ApplyAppearanceSettings`、`LoadBookmarks`、`LoadRecentLocations`、`RestoreSession`（`461` 行判断 `RestoreLastSession`）或 `AddTab`、`ShowSecondPane`、`ApplyCaptureExplorerSetting`。
  - `Controllers/SessionCoordinator.cs:69-117` `RestoreSession`：恢复的标签全部只建元数据（`92-93` 行注释「Tabs stay metadata-only until first activation」），最后只 `ActivateTab(active)`（`114-116`，取保存的 active 标签，无记录才用第 0 个）；`Controllers/TabStripController.cs:517-528` 只对激活标签做 `PrewarmNavigation` + `EnsureTabMaterialized`。**无论上次开多少标签，启动时只物化 1 个视图。**
- **为什么吃资源**：每个活标签是一个完整的原生 `ExplorerBrowser`（多个子 HWND + 各自的图标/缩略图缓存），内存与 GDI/USER 句柄随活标签数线性增长；源码注释给的量级是「每个标签数 MB」（`Controllers/TabStripController.cs:88`、`617`），未实测。
- **对应设置项**
  - 现有：`ShowNativeSidebar`（默认 `true`，`AppStorage.cs:136`；设置页开关 `Views/SettingsWindow.xaml:414`）→ 低端 `false`（少一棵导航树）。
  - 现有：`ShowNativeCommandBar`（默认 `false`，`AppStorage.cs:138`；`SettingsWindow.xaml:430`）→ 保持 `false`。
  - 现有：`ShowDetailsPane`（默认 `true`，`AppStorage.cs:161`；`SettingsWindow.xaml:462`）→ 低端 `false`（少一个原生窗格）。
  - 现有：`ShowPreviewPane`（默认 `false`，`AppStorage.cs:159`；`SettingsWindow.xaml:442-446`）→ 保持 `false`。
  - 现有：`ShowBookmarkBar`（默认 `true`，`AppStorage.cs:134`；`SettingsWindow.xaml:398`）→ 低端可 `false`（省一层轻量 WPF 栏，收益小）。
  - 现有：`ShowSecondPane`（默认 `false`，`AppStorage.cs:271`）→ 保持 `false`。
  - 现有：`HideBookmarkBarInDualPane`（默认 `true`，`AppStorage.cs:168`）→ 保持 `true`。
  - 新增（第 2 轮）：`MaxLiveViews` 可配置化，默认 `8`（`Models/TabHibernationPolicy.cs:19`）→ 低端 `2–3`（HDD 上切回休眠标签需要重建视图，过于激进会拖慢切换，建议 3）；`IdleThreshold` 默认 2 分钟（`TabHibernationPolicy.cs:22`）→ 低端 30 秒（休眠定时器 30 s 扫一次，`TabStripController.cs:90`，实际空闲判定约 30–60 s）。
- **实现难度**：低（现有布尔设置直接调；`ShowDetailsPane`/`ShowNativeSidebar` 等在设置页确定后已有即时应用路径，见 9 节实现注意）；中（把休眠策略常量改成设置/参数，`TabHibernationPolicy.cs:19/22` 被 `:41/57` 与 `TabStripController.cs:628` 使用，需改签名传阈值）。

### 1.4 会话恢复（启动只物化 1 个标签）

- **涉及文件与行号**：`AppStorage.cs:225` `RestoreLastSession=true`；`Controllers/SessionCoordinator.cs:69-117` `RestoreSession`；`SessionCoordinator.cs:161` `SaveCurrentSession`；`SessionCoordinator.cs:55` 300 ms 保存防抖；`Views/MainWindow.xaml.cs:461`；`Views/SettingsWindow.xaml:494`。
- **为什么吃资源**：`RestoreSession` 对恢复的标签只调 `CreateTab` 建元数据（`103` 行），不创建 shell 视图；最后只激活保存的 active 标签（`114-116`），由 `TabStripController.cs:517-528` 只物化这 1 个。因此**启动成本与标签数量无关**，只多出一串元数据对象和会话文件读取。
- **对应设置项**：`RestoreLastSession` 低端**保持 `true`**（默认不关；关掉反而损失「恢复上次标签」功能，标签多的问题交给 `MaxLiveViews` 处理）。可选关闭，但不进预设。
- **实现难度**：—（不改）。

### 1.5 背景线程的旧版自启/注册表迁移与延迟初始化

- **涉及文件与行号**：`App/App.xaml.cs:298-309` `Task.Run` 后台执行旧版自启与注册表迁移；`App/App.xaml.cs:312-322` `InitializeTrayAndDropPoint`；`App/App.xaml.cs:237-246` 托盘与 DropPoint 推迟到 `ApplicationIdle`；`App/App.xaml.cs:250` 管道服务后台任务。
- **为什么吃资源**：都在后台或首帧之后，影响有限；迁移会与首屏争抢一点机械盘 I/O。
- **对应设置项**：无。可接受，不必改。
- **实现难度**：—

### 1.6 壳层导航完成后的主题下发与重绘

- **涉及文件与行号**
  - `Controls/BrowserTab.cs:361` `NavigationComplete`：`382-384` 重新应用主题（`382-383` 注释：Navigation rebuilds the DirectUI view; reapply without it the new shell surface follows the light system theme again.——**深色模式下这是正确性要求**），`386` 给壳层子窗口挂子类、`388` 去边框（定义在 `1383`），然后 `392-397` 在 `DispatcherPriority.Background` 再做一遍主题。
  - `App/ThemeManager.cs:211` `ApplyShellTheme`：对每个匹配 `ThemedShellClasses`（`70`）的子窗口发 1 次 `SendMessageTimeout(WM_THEMECHANGED)`（`229-230`，200 ms 上限），再对根窗口发 1 次（`235-236`，200 ms 上限），然后 `RedrawWindow(shellHwnd, ..., RdwInvalidate | RdwErase | RdwFrame | RdwAllChildren | RdwUpdateNow)`（`237-238`）。
  - `Controls/BrowserTab.cs:1338` `InstallShellSubclassTree`（单次 `EnumChildWindows`，在导航里于 `386` 与 `396` 被调用两次）、`1383` `RemoveShellHostBorder`。
  - `389-391` 注释说明第二次下发的原因是 DirectUI 子树懒创建、导航刚结束时立即枚举会漏掉晚创建的子窗口；跳过第二次可能让这些晚创建的子窗口保留系统主题，直到下次导航。
- **为什么吃资源**：每进一个目录就把整套「子类树 + 主题消息 + 强制立即重绘」跑两遍；`RdwUpdateNow` 会同步等待重绘完成，机械盘/慢 GPU 上切目录的卡顿感明显。
- **对应设置项**（修正后方案）
  - 新增（第 2 轮）`ShellThemeOnNavigate`（默认 `true` → 低端 `true`，但**只跳过第二次后台下发** `BrowserTab.cs:392-397`；**不能跳过 `382-384` 的首次下发**，否则深色模式下文件列表会退回浅色系统主题）。或只在浅色主题下跳过首次。
  - 新增（第 2 轮）`ShellRedrawMode`：把 `ThemeManager.cs:238` 的 `RdwUpdateNow` 换成 `RdwInvalidate`（不等待重绘完成），两种方案可叠加。
- **实现难度**：中。需确认子类树与第二次下发是否可复用/省略，以及 `RdwInvalidate` 下的重绘时序。

### 1.7 快速启动握手（ShellOpenBroker）

- **涉及文件与行号**：`App/ShellOpenBroker.cs:47` `PhaseOneWaitMs = 45`、`51` `ColdStartExtraWaitMs = 150`、`56` `PhaseTwoWaitMs = 1200`、`93` `Handle`、`130` 握手泵 `Pump`。
- **为什么吃资源**：通过 shell 打开文件夹时，冷启动会等窗口就绪再交接，最坏 1.2 s；机械盘上进程启动慢，更容易触发等待。
- **对应设置项**：无。
- **实现难度**：低（调参），但收益小于上面几项。

---

## 2. 文件列表与虚拟滚动

### 2.1 文件列表由原生 Explorer 承担（虚拟化不在应用内）

- **涉及文件与行号**：`Controls/BrowserTab.cs:329` `Materialize` 创建 `ExplorerBrowser`；`Views/MainWindow.xaml:1517` 搜索结果是 WPF `ListBox`（默认虚拟化）；`Views/MainWindow.xaml:1317` `HistoryPanel`；`Controls/BrowserTab.cs:1338` `InstallShellSubclassTree`、`1460-1587` `ShellSubclassProc`。
- **为什么吃资源**：大目录的项容器、滚动与缩略图全部由原生 `ExplorerBrowser` 处理，应用不参与虚拟化；应用侧只叠加了子类窗口和通知合并。因此「文件列表本身」在低端机上主要是原生 shell 的开销，应用能做的是**少开窗格、少触发重绘**。
- **关于关闭壳层子类化（不建议）**：`ShellSubclassProc`（`Controls/BrowserTab.cs:1460-1587`）实际承担：空白处双击弹收藏夹菜单（`1480-1508`）、鼠标按下收起收藏夹（`1484-1490`）、双栏焦点跟踪（`WmSetFocus` → `ShellFocusEntered`，`1496-1499`）、Ctrl+滚轮切视图（`1510-1516`）、Alt+Left/Right 与 Ctrl+Left/Right 导航/切标签（`1521-1554`）、Ctrl+W / Ctrl+T 等窗口快捷键（`1556-1584`）、`WmNcDestroy` 清理子类映射（`1463-1473`）。关闭后这些功能全部丢失，而收益只是省每窗口一次 WndProc 转发，可忽略——**不建议关闭，不列入预设**。
- **对应设置项**：见 1.3 的窗格开关。
- **实现难度**：—

### 2.2 视图模式可被恢复为大图标/超大图标

- **涉及文件与行号**：`Views/MainWindow.xaml.cs:1035` `RememberFolderView`（`1060` 600 ms 防抖）、`1069` `ApplySavedFolderView`；`Services/FolderViewMemory.cs:48` `FolderViews` 上限 500 条；`Controls/BrowserTab.cs:1231` `SetViewMode`、`1255` `ApplyViewMode`；`Views/MainWindow.xaml:586-593` 视图菜单的「大图标 / 超大图标」。
- **为什么吃资源**：每个文件夹的视图偏好会被持久化并在下次进入时恢复；一旦某目录记成了大图标/超大图标，每次进入都触发大量缩略图解码。
- **对应设置项**：新增（第 2 轮）`DisableThumbnailViews`（低端 `true`）：从 `ViewWheelLadder`、视图菜单（`ViewModeMenuItem_Click`，`Views/MainWindow.xaml.cs:964` 附近）、`ApplySavedFolderView`（`1069`）与 `SyncViewMenuChecks`（`993` 附近）统一禁用缩略图/大图标档并强制 Details。**注意**：需同时强制导航后的最终视图，否则 shell 文件夹模板仍可能用大图标。
- **实现难度**：中（要同时处理 `FolderViews` 恢复、右键菜单与导航后视图强制）。

### 2.3 滚轮切换视图阶梯包含 256 px 缩略图

- **涉及文件与行号**：`Controls/BrowserTab.cs:1271-1279` `ViewWheelLadder`（Details → List → SmallIcon → Icon → Thumbnail 96 → Thumbnail 256）；`1699` `StepViewByWheel`；`1716` `CurrentWheelLadderIndex`。
- **为什么吃资源**：滚轮一滑就可能把目录切到 256 px 缩略图模式，机械盘上大量小文件会连续解码。
- **对应设置项**：新增（第 2 轮）`EnableWheelViewSwitch`（默认 `true` → 低端 `false`）；`MaxThumbnailSize`（默认 256 → 低端 96 或并入 `DisableThumbnailViews` 禁用 Thumbnail 档）。
- **实现难度**：低。

### 2.4 大目录的变更/选择通知合并

- **涉及文件与行号**：`Controls/BrowserTab.cs:441` `SelectionChanged`（合并）、`456` `ItemsChanged`（合并；源码注释记录 WinSxS 约 2.4 万项在 50 ms 内产生约 4.8 万次事件）、`470` `ViewEnumerationComplete`；`Controllers/FileCommandCoordinator.cs:65` `CaptureFocusedSelectionSnapshot`、`87` `SyncSelectionButtonsAndStatusBar`；`Controllers/TabStripController.cs:217-220` `SelectionStateChanged` 订阅。
- **为什么吃资源**：这部分是应用为对抗原生 shell 事件风暴做的合并，属于**已做的优化**，不需要关闭；但合并后的回调仍会在 UI 线程对每次选择变化做选择快照（O(n)，见 8.3），大目录全选时是额外开销。
- **对应设置项**：见 8.3（`AutoFolderSize` 等）。
- **实现难度**：—

### 2.5 加载遮罩与超时

- **涉及文件与行号**：`Controllers/TabStripController.cs:326` `ShowTabLoadingOverlay`、`351` `HandleTabLoadingTimeout`；`Views/MainWindow.xaml:1300` `TabLoadingOverlay`。
- **为什么吃资源**：遮罩本身很轻；它在 `NavigationCompleted` 时就收起，而原生 shell 对大目录的枚举可能还在继续（此时用户看到列表但滚动仍会卡）。这不是资源消耗点，但属于体感瓶颈。
- **对应设置项**：无。
- **实现难度**：—

---

## 3. 大文件 / 图片 / 视频 / PDF 预览

### 3.1 原生预览窗格（默认关闭）

- **涉及文件与行号**：`Controls/BrowserTab.cs:348`（Preview 窗格可见性来自 `ShowPreviewPane`）；`Views/MainWindow.xaml.cs:1105` `ShowPreviewPane_Changed`；`Views/SettingsWindow.xaml:442-446`；`AppStorage.cs:159` `ShowPreviewPane=false`。
- **为什么吃资源**：原生预览窗格对选中的文件调用已注册的 shell 预览处理器（图片、PDF、Office、视频等），大文件/大图在无独显机器上解码很重。
- **对应设置项**：`ShowPreviewPane`（默认 `false` → 低端保持 `false`）。
- **实现难度**：低（已默认关闭）。

### 3.2 原生详细信息窗格（默认开启）

- **涉及文件与行号**：`Controls/BrowserTab.cs:351`；`Views/MainWindow.xaml.cs:1092` `ShowDetailsPane_Changed`；`Views/SettingsWindow.xaml:458-462`；`AppStorage.cs:161` `ShowDetailsPane=true`。
- **为什么吃资源**：详细信息窗格会对每个选中项读取元数据/扩展属性，部分类型（视频、图片）可能触发缩略图或元数据提取；同时它多占一块原生 shell 区域。
- **对应设置项**：`ShowDetailsPane`（默认 `true` → 低端 `false`）。
- **实现难度**：低。

### 3.3 QuickLook 扩展（默认关闭，仅图片/文本）

- **涉及文件与行号**：`Services/QuickLookLoader.cs:39` `ImageExtensions`、`44` `TextExtensions`、`53` `MaxTextBytes=256KB`、`54` `MaxReadBytes=2MB`、`57` `LoadAsync`、`185` `DecodeImage`（`BitmapCacheOption.OnLoad`）、`198-201` 仅当文件 > 4 MB 时才 `DecodePixelWidth = 1600`（`200` 行）、`209` `ReadPrefix`；`Views/QuickLookWindow.xaml:7-8` `AllowsTransparency="True"` + `Background="Transparent"`、`13` 半透明边框；`Views/QuickLookWindow.xaml.cs:41` 在 `ContentRendered` 才开始加载；`Models/ExtensionsRegistry.cs`（7 个内置扩展全部默认关闭，注册在 `72/84/96/108/120/128/135`）。
- **为什么吃资源**：4 MB 以下的大图会按原始分辨率整张解码（`DecodePixelWidth` 不生效），一张 4000×3000 的图约 48 MB 位图；窗口本身是分层窗口（软件合成）。视频与 PDF 不在 QuickLook 支持列表内，会走系统默认打开。
- **对应设置项**：扩展 `quick-look`（默认关闭，`Models/ExtensionsRegistry.cs`）→ 低端保持关闭；新增（第 2 轮）`QuickLookMaxDecodePixels` / 把 `DecodePixelWidth` 阈值从 4 MB 降到例如 512 KB，低端档直接强制 `DecodePixelWidth=1600`。
- **实现难度**：低（改 `QuickLookLoader.cs:198-201` 阈值或加设置项）。

### 3.4 视频 / PDF 无应用级预览

- **涉及文件与行号**：`Services/QuickLookLoader.cs:39,44`（仅图片与文本扩展名）；其余类型无专门加载器；`Views/QuickLookWindow.xaml.cs` 无视频/PDF 分支。
- **为什么吃资源**：不存在应用内解码路径；若用户开启了原生预览窗格，则由 shell 预览处理器承担（见 3.1）。这是「没有代码」的结论，不是隐藏瓶颈。
- **对应设置项**：无。
- **实现难度**：—

### 3.5 云占位文件保护

- **涉及文件与行号**：`Models/CloudFileGuard.cs`；被 `Services/FolderSizeCache.cs:238, 240` 与 `Services/QuickLookLoader.cs:84` 引用。
- **为什么吃资源**：这是一层保护，避免读取 OneDrive 等占位文件时触发下载；低端机（常配小容量 SSD/机械盘）上避免下载是好事，保持。
- **对应设置项**：无。
- **实现难度**：—

---

## 4. 文件监听与索引

### 4.1 没有自建文件监听与索引

- **涉及文件与行号**：全仓库检索无 `FileSystemWatcher`、无索引数据库；变更通知由原生 `ExplorerBrowser` 视图自己处理（`Controls/BrowserTab.cs` 中的 `ItemsChanged`/`ViewEnumerationComplete`）。
- **为什么吃资源**：应用不额外消耗 I/O 或内存做监听；代价是无法对原生 shell 的刷新时机做控制。
- **对应设置项**：无。
- **实现难度**：—

### 4.2 依赖 Everything 外部索引

- **涉及文件与行号**：`Services/EverythingClient.cs:116` `IsAvailable`（`128` `Everything_QueryW(true)`）、`148` `Search`（`173` `Everything_QueryW(true)`，带最大结果数）、全局 `Gate` 锁；`Controllers/OmniboxSearchCoordinator.cs:70` `ReprobeIntervalMilliseconds=30_000`、`72` `ProbeEverythingAvailability`（内部 `Task.Run`，`78` 行）；`Views/MainWindow.xaml.cs:146` 启动时探测；内部枚举 `SearchBackend { None, Everything, Local }` 在 `Controllers/OmniboxSearchCoordinator.cs:37`，`ApplyBackendChrome`（`110-120`）只按探测结果切 UI 与自动降级，**目前没有用户可选的后端设置**。
- **为什么吃资源**：Everything 常驻后台本身有内存与 NTFS USN 日志开销（在 4 GB 机器上 Everything 自身可能占几十到上百 MB）；应用侧只是轻量探测。无 Everything 时会退到本地 BFS（见 5.2）。
- **对应设置项**：新增（第 2 轮）`DeferEverythingProbe`（默认 `false` → 低端 `true`，启动时不探测，推迟到打开搜索面板/聚焦搜索框再探测；探测完成前首搜会走本地兜底。**注意**：这不会让独立的 Everything 进程退出，只是本应用延后查询它）。若要做用户可选后端，可新增 `SearchBackend`（`Auto` / `Local`），属于新增能力而非已有开关。
- **实现难度**：中（探测时机与搜索面板/首搜的衔接见 1.1；若加显式后端设置，需要区分 `SearchBackend` 内部枚举与用户设置）。

### 4.3 目录列表缓存与文件夹大小缓存

- **涉及文件与行号**：`Services/DirectoryListingCache.cs:37` `DirectoryListingScanner.Scan`、`118` TTL 5 s、`123` 容量 2000、`155` `GetOrScan`、`204` `Store`（UNC 永不缓存）。**全仓调用方只有地址栏补全（`Services/AddressSuggestionBuilder.cs:239`）、`BenchCommand` 与若干 `Invalidate`，不是文件列表缓存**，文件列表由原生 shell 自己管理。`Services/FolderSizeCache.cs:25` TTL 30 s、`30` 容量 2000、`33` `ConcurrencyGate(2,2)`、`60` `BeginCompute`、`69` `GetOrComputeAsync`、`125` `ComputeInBackgroundAsync`、`217` `ComputeSize`（`228` `FileSystemEnumerable<long>`、`224` `RecurseSubdirectories=true`、`226` 跳过重解析点、`247` 每 1024 项检查取消）。
- **为什么吃资源**：两个内存缓存各最多 2000 条，总内存小于 1–2 MB，本身不是内存大头；真正的 I/O 来自 `FolderSizeCache` 的递归统计（见 8.3）。`DirectoryListingCache` 只在地址栏补全输入时触发 5 s 缓存扫描，若关闭地址补全（第 8 项）就没有调用。`IdleMemoryTrimmer` 隐藏 60 s 后会清空两者（见 8.4）。
- **对应设置项**：**不建议降低缓存容量**（2000 条内存很小；`DirectoryListingCache` 仅地址补全使用，关掉地址补全后更无意义；降容量反而增加 HDD 重扫）。仅保留 `FolderSizeConcurrency`（默认 `2` → 低端 `1`，仅在保留自动统计时有意义，见 8.3）。
- **实现难度**：低（缓存构造参数化）。

---

## 5. 搜索

### 5.1 搜索防抖与后端选择

- **涉及文件与行号**：`Controllers/OmniboxSearchCoordinator.cs:205` `SearchBox_TextChanged` → `StartSearch(150ms)`；`326` `StartSearch`；`361` `QueueSearchAsync`；`387` `RequestSearch`；`430` `SearchWorkerLoopAsync`（`455` `Search(query,100)`、`456` 2 s 超时）；`534` `ShowSearchTimeoutAsync`；`Services/SearchQueryBuilder.cs:13` `Build`、`76-85` 类型扩展名表。
- **为什么吃资源**：输入停顿 150 ms 即发请求，Everything 每次最多 100 条；连续输入会取消前一次请求（有取消令牌逻辑），总体可控。真正重的是无 Everything 时的本地兜底。
- **对应设置项**：新增（第 2 轮）`SearchDebounceMs`（默认 150 → 低端 300）；`SearchMaxResults`（Everything 默认 100 → 低端 50）。
- **实现难度**：低。

### 5.2 本地兜底搜索（无 Everything）

- **涉及文件与行号**：`Controllers/OmniboxSearchCoordinator.cs:308-311` `LocalSearchRoot()` 返回 `_searchScopePath`（用户显式选的盘符/目录）或 `FocusedFolderPath()`（焦点窗格的**当前文件夹**）；默认范围菜单是「此电脑」（`_searchScopePath == null`），本地模式下 `UpdateScopeText()`（`313-320`）把它显示为「当前文件夹」；当前文件夹不是文件系统目录时直接提示无法搜索（`603-614`）。`Services/LocalDirectorySearchService.cs:51` `LocalSearchLimits.Default`（2000 条 / 5 s）、`66` `IncludeHidden=false`、`71` `LocalSearchOptions.Default`、`69` `ProgressIntervalMs=100`、`169` `CheckInterval=64`、`171` `Search`、`210` `BackgroundIoScope.Enter()`、`242` `FileSystemEnumerable`、`303` `ReportProgress`；调用点在 `Controllers/OmniboxSearchCoordinator.cs:635`；`600` `RunLocalSearchAsync`、`672` `RenderLocalProgress`（每约 100 ms 把 `ItemsSource` 整体替换为新列表）、`681` `RenderLocalResult`、`763` `ShowLocalProgress`（200 ms 进度延迟）、`695` 状态文案写死「本地扫描已达 5 秒上限」。
- **为什么吃资源**：对**当前文件夹（或用户显式选择的范围）**做 BFS 递归枚举（已用低优先级线程模式 `BackgroundIoScope`，见 `App/BackgroundIoScope.cs:14-23`，并要求同线程进入/退出），最多跑 5 秒；机械盘上 5 秒内可能只扫完少量目录却持续占盘。进度回调每 100 ms 重建一次结果集合并整表刷新，2000 行时 UI 线程有明显开销。
- **对应设置项**：**保留兜底 + 限流**（不建议关闭兜底）：新增（第 2 轮）`LocalSearchMaxResults`（默认 2000 → 低端 500）、`LocalSearchTimeBudgetMs`（默认 5000 → 低端 2000，需同步修改 `OmniboxSearchCoordinator.cs:695` 的状态文案）、`LocalSearchProgressIntervalMs`（默认 100 → 低端 300）。**不新增** `EnableLocalSearchFallback` 开关（与限流互斥，关闭兜底会让无 Everything 时搜索直接不可用）。
- **实现难度**：低–中（限制值在 `LocalSearchLimits`/`LocalSearchOptions` 集中定义；进度节流需改 `RenderLocalProgress`；文案随上限同步）。

### 5.3 搜索范围菜单在 UI 线程枚举驱动器

- **涉及文件与行号**：`Controllers/OmniboxSearchCoordinator.cs:248` `SearchScopeButton_Click`；`263` `DriveInfo.GetDrives()`。
- **为什么吃资源**：点击范围按钮时在 UI 线程同步枚举驱动器；有断开的网络盘/读卡器时会卡住（机械盘上更明显）。
- **对应设置项**：无（应改为后台枚举，属于第 2 轮代码修复）。
- **实现难度**：低。

### 5.4 地址栏自动补全

- **涉及文件与行号**：`Controllers/AddressOmniboxController.cs:766` `QueueAddressSuggestions`、`778` `RefreshAddressSuggestionsAsync`（`791` `Task.Delay(120)` 防抖）；`Services/AddressSuggestionBuilder.cs:49` `MaxAddressDirectoryScan=5000`、`50` `MaxAddressScanMilliseconds=150`、`59-91` 驱动器根缓存 10 s、`221` `GetAddressDirectoryEntries`、`239` 调用 `DirectoryListingCache.GetOrScan`；`Controllers/AddressOmniboxController.cs:72` `_breadcrumbNavTimer` 250 ms、`236` `ApplyBreadcrumbDisplay`、`444` `BreadcrumbChevron_Click`（`465` 后台 `EnumerateSiblingFolders`）。
- **为什么吃资源**：输入路径时每 120 ms 防抖后在后台扫描最多 5000 条/150 ms 的同级目录；机械盘上频繁输入会持续产生目录枚举 I/O。
- **对应设置项**：新增（第 2 轮）`EnableAddressSuggestions`（默认 `true` → 低端 `false`）；或 `AddressSuggestionMaxScan`（5000 → 1000）、`AddressSuggestionScanMs`（150 → 80）。
- **实现难度**：低。

---

## 6. 缩略图缓存

### 6.1 应用不维护缩略图缓存

- **涉及文件与行号**：全仓库无缩略图缓存类；缩略图仅来自原生 shell 视图模式（`Controls/BrowserTab.cs:1255` `ApplyViewMode`、`1271-1279` `ViewWheelLadder` 的 `Thumbnail 96` / `Thumbnail 256`）；系统 thumbcache 由 Windows 管理，应用不读写。
- **为什么吃资源**：大图标/缩略图视图下每次进入目录都依赖系统 thumbcache 命中；未命中时由 shell 解码。机械盘 + 小内存机器上，thumbcache 与系统内存压力互相挤压。
- **对应设置项**：新增（第 2 轮）`DisableThumbnailViews`（低端 `true`，从 `ViewWheelLadder` 与视图菜单中移除 Thumbnail 档，并在 `ApplySavedFolderView` 处忽略 `FolderViews` 恢复的大图标/缩略图模式，强制 Details；与 2.2 的 `ForceCompactViewMode` 合并为同一项）。需同时强制导航后视图，防止 shell 文件夹模板仍用大图标。
- **实现难度**：中（需同时处理 `FolderViews` 恢复、右键菜单与导航后视图强制）。

### 6.2 与「缓存」相关的其实是目录列表/文件夹大小缓存

- **涉及文件与行号**：见 4.3（`DirectoryListingCache`、`FolderSizeCache`）。它们不是缩略图缓存，但同样受 `IdleMemoryTrimmer` 隐藏 60 s 清理（`App/IdleMemoryTrimmer.cs:127`）。`DirectoryListingCache` 只服务地址栏补全，不服务文件列表；容量不建议下调。
- **对应设置项**：见 4.3（仅 `FolderSizeConcurrency`）。
- **实现难度**：—

---

## 7. 动画与毛玻璃 / 透明等视觉效果

### 7.1 Mica / Acrylic 已关闭

- **涉及文件与行号**：`App/ThemeManager.cs:127` `WindowBackdropType.None`；`Views/MainWindow.xaml:8` `WindowBackdropType="None"`。
- **为什么吃资源**：这是**已做的优化**，低端机不需要再处理毛玻璃；保持即可。
- **对应设置项**：无。
- **实现难度**：—

### 7.2 大量 `AllowsTransparency="True"` 分层窗口/弹出层

- **涉及文件与行号**：`Views/MainWindow.xaml:181` `RenamePopup`、`200-201` `FavoritesMenuPopup`（`AllowsTransparency` + `PopupAnimation="Fade"`）、`266`、`311-312`（Fade）、`765`、`892-893`、`920`、`928-929`；`Views/SettingsWindow.xaml:232-234`（`AllowsTransparency` + Fade）；`Views/QuickLookWindow.xaml:7-8`；`Views/DropPointWindow.cs:65`。
- **为什么吃资源**：WPF 分层窗口不走硬件加速合成路径，透明区域每帧重绘都要走软件合成；无独显机器上打开收藏夹菜单、重命名弹窗、QuickLook 预览时 CPU 占用与掉帧更明显。QuickLook/DropPoint 默认关闭，主要影响主窗弹窗。
- **对应设置项**：新增（第 2 轮）`DisableLayeredPopups`（低端 `true`，把弹窗改为不透明普通窗口/`PopupAnimation=None`）；`DisablePopupAnimations`（默认 `false` → 低端 `true`，与 `DisableEffects` 合并亦可）。
- **实现难度**：中（需要改 XAML 与窗口样式，影响外观一致性）。

### 7.3 阴影与动画

- **涉及文件与行号**：`Views/MainWindow.xaml:148-149` `DropShadowEffect FavoritesMenuShadow`（`BlurRadius 18`、`ShadowDepth 4`）；`Views/DropPointWindow.cs:486-497` `AnimateCount`（`DoubleAnimation`）；`Views/MainWindow.xaml:200-201` 等 `PopupAnimation="Fade"`。
- **为什么吃资源**：`DropShadowEffect` 在 WPF 里是像素着色器效果，每帧重绘都要算模糊；`DoubleAnimation` 在无独显机器上由软件渲染，掉帧。触发频率不高（仅菜单/徽章变化时），属于「顺手可关」。
- **对应设置项**：新增（第 2 轮）`DisableEffects`（低端 `true`，移除阴影、`PopupAnimation=None`、禁用 DropPoint 计数动画）。
- **实现难度**：低。

### 7.4 主题重建只在用户切换主题时发生（跟随系统无运行时监听）

- **涉及文件与行号**：`App/ThemeManager.cs:186` 只在启动/应用主题时读注册表 `AppsUseLightTheme` 判断当前深浅；`ThemeManager.Apply` 只被 `Views/MainWindow.xaml.cs:592`（启动）与 `Views/SettingsWindow.xaml.cs:793`（设置页确定）调用。全仓无 `SystemEvents`/`WM_SETTINGCHANGE`/`UserPreferenceChanged` 监听。
- **为什么吃资源**：用户在设置页切换主题时，`Views/MainWindow.xaml.cs:800-814` 只对**已物化**的标签 `Hibernate()`，并只立即重建 active 标签（`807-811`），后台标签留到激活时重建；是瞬时峰值，不常发生。**运行期间系统在深浅色之间切换不会触发任何重建**，`FollowSystem` 没有运行时收益。
- **对应设置项**：`Theme`（默认 `FollowSystem`，`AppStorage.cs:140`）保持即可，无需为低端改固定主题。
- **实现难度**：—

### 7.5 拖拽/调整大小时的壳层抑制与面包屑重测

- **涉及文件与行号**：`Views/MainWindow.xaml.cs:262` `BeginSizeMove`、`274` `SuppressShellViews`、`285` `EndSizeMove`、`304` `HandleSizeMoveWatchdog`（150 ms 看门狗仅在调整大小期间运行）。另：`Controllers/AddressOmniboxController.cs:236` `ApplyBreadcrumbDisplay` 在 `282` 行用 `FormattedText` 重测段宽，窗口 resize tick 时会随之执行。
- **为什么吃资源**：壳层抑制是**已做的优化**（调整窗口大小时暂停壳层渲染），保持。面包屑在拖拽时重复测量文本，属于小开销，可观察后再决定是否降频（非必改）。
- **对应设置项**：无。
- **实现难度**：—

---

## 8. 后台任务与更新检查

### 8.1 启动后更新检查

- **涉及文件与行号**：`Views/MainWindow.xaml.cs:875-912` `CheckForUpdatesOnStartupAsync`（`877` 读取 `AutoCheckUpdates`、`878-882` 24 h 节流、`885` `Task.Delay(10s)`、`887` `UpdateService.CheckAsync`、`896/901` `RememberUpdateCheck`）；`Services/UpdateService.cs:52` `DefaultFeedUrl`、`55-58` `HttpClient` 15 s 超时、`66` `CheckTimeout=5s`、`220` `CheckAsync`（`229` `CancelAfter`）。
- **为什么吃资源**：启动 10 s 后发起网络请求（5 s 超时），本身不重；但在低端机/慢网下会占一个后台任务与 DNS 解析。默认开启，且 24 h 节流。
- **对应设置项**：`AutoCheckUpdates`（默认 `true`，`AppStorage.cs:151`；界面开关 `Views/SettingsWindow.xaml:969-975`、`SettingsWindow.xaml.cs:620`）→ 低端 `false`（收益小，排名靠后）。
- **实现难度**：低。

### 8.2 定时器群

- **涉及文件与行号**：`Controllers/TabStripController.cs:57-60` 构造时创建计时器，`90` `_tabHibernationTimer` 30 s（`621-650` `HibernateIdleTabs`），`93` `_tabHoverPrefetchTimer` 180 ms（`287` `PrefetchTab`）；悬停预取由 `TabItem_MouseEnter` 启动计时（`792-799`），且只对**休眠标签**生效。`Controllers/SessionCoordinator.cs:55` 300 ms 保存防抖；`Controllers/NavigationHistory.cs:77` 1 s 节流、`166` `FlushRecentLocations`；`Views/MainWindow.xaml.cs:1035` 文件夹视图防抖（`1060` 600 ms）；`Controllers/AddressOmniboxController.cs:72` 250 ms 面包屑计时器。
- **为什么吃资源**：计时器本身很轻；重的是它们触发的动作：30 s 一次的休眠判断、鼠标悬停休眠标签 180 ms 就预取（`PrefetchTab` 会提前 Materialize 标签）、历史/会话写盘（`AppStorage.cs:975` `WriteFileAtomically`，`987` `Flush(flushToDisk: true)`；写盘已有 300 ms/600 ms/1 s 防抖，fsync 频率低，不建议为此加开关——掉电丢配置的风险大于收益）。
- **对应设置项**：新增（第 2 轮）`EnableHoverPrefetch`（默认 `true` → 低端 `false`）；`MaxLiveViews` 见 1.3。**不新增** `FlushSettingsToDisk`。
- **实现难度**：低（`PrefetchTab`/`TabItem_MouseEnter` 加开关）。

### 8.3 文件夹大小递归统计与选择快照（状态栏触发）

- **涉及文件与行号**
  - 选择变化：`Controllers/TabStripController.cs:217-220` `SelectionStateChanged` → `Controllers/FileCommandCoordinator.cs:87-92` `SyncSelectionButtonsAndStatusBar` → `Services/ShellViewQuery.cs:118-160` `GetSelectionSnapshot`（O(n)，逐项 COM 读取，全选大量文件夹时每项还要 `GetDisplayName`）。
  - 大小统计：`Controllers/FileCommandCoordinator.cs:665` `UpdateStatusBar`、`668-685` `ApplyStatusBarSnapshot`（`680-683` 当选中项**全部是文件夹**时触发 `BeginFolderSizeSummary(paths)`，包含单选一个文件夹；`Services/ShellViewQuery.cs:114-174` 确认单选文件夹 `AllFolders=true`）、`700` `QueueStatusBarUpdate`、`724` `CancelFolderSizeSummary`、`742-784` `BeginFolderSizeSummary`、`786-830` `ComputeFolderSizesAndRefreshAsync`；`Services/FolderSizeCache.cs:217` `ComputeSize`（`228` `FileSystemEnumerable<long>`、`224` `RecurseSubdirectories=true`、`226` 跳过重解析点、`247` 每 1024 项检查取消）。
- **为什么吃资源**：每次选择变化都在 UI 线程做 O(n) 快照（大量选择时接在 2.4 的事件合并之后）；如果选中全是文件夹，还会自动递归统计大小，机械盘上点一个几万文件的目录就是持续数秒的随机 I/O；虽然限并发 2（`FolderSizeCache.cs:33`），但 UI 状态栏刷新与磁盘占用都很明显。
- **对应设置项**：新增（第 2 轮）`AutoFolderSize`（默认 `true` → 低端 `false`，或改为仅多选/右键触发）；`FolderSizeMaxFiles`（低端加一个上限，超过就放弃统计）；`FolderSizeConcurrency`（默认 `2` → 低端 `1`，仅在保留自动统计时有效）。选择快照的 O(n) 可考虑改为后台或按可见项截断（新增优化，非设置项）。
- **实现难度**：低（在 `ApplyStatusBarSnapshot` 处加开关）；中（快照后台化需处理 COM 线程亲和）。

### 8.4 空闲内存修剪（仅隐藏/最小化 60 s 后）

- **涉及文件与行号**：`App/IdleMemoryTrimmer.cs:19` `DefaultIdleDelay` 60 s、`127` `TrimIdleMemory`（清空两个缓存、`GC.Collect`、`SetProcessWorkingSetSize`）；`Views/MainWindow.xaml.cs:150-157` 创建、`214` `UpdateIdleTrimmerVisibility`。
- **为什么吃资源**：这是**已做的优化**，但触发条件较保守（只有隐藏/最小化 60 s 才修剪），前台长时间使用时内存不会回落。低端 4 GB 机器建议把延迟降到 20–30 s（仅隐藏/最小化生效）。
- **对应设置项**：新增（第 2 轮）`IdleTrimDelaySeconds`（默认 60 → 低端 20）。
- **实现难度**：低（`IdleMemoryTrimmer.cs:19` 与 `MainWindow.xaml.cs:150` 传入延迟）。

### 8.5 托盘图标与图标提取

- **涉及文件与行号**：`App/App.xaml.cs:237-246` 推迟初始化托盘与 DropPoint；`App/App.xaml.cs:312-322` `InitializeTrayAndDropPoint`：`314` 无条件调用 `DropPoints.EnsurePersistentTray()`（**托盘常驻**，拥有入口 `Services/DropPointManager.cs` `EnsurePersistentTray`、`111` `EnsureTray`、`183-195` `LoadTrayIcon` 的 `Icon.ExtractAssociatedIcon`）；`317-320` 只有热键与拖放板由 `AppSettings.Current.IsExtensionEnabled("droppoint")` 门控（`Services/DropPointManager.cs:200` `RegisterHotKey`）；`App/GlobalHotKey.cs:40` `Shift+CapsLock`。
- **为什么吃资源**：托盘图标常驻，开销很小；`ExtractAssociatedIcon` 只在创建时执行一次。DropPoint 的热键与拖放板仅在扩展 `droppoint` 启用时生效（默认关闭）。
- **对应设置项**：`CloseToTray`（默认 `false`，`AppStorage.cs:228`）→ 低端保持 `false`；扩展 `droppoint` 保持默认关闭即可。
- **实现难度**：低。

### 8.6 资源管理器捕获（ExplorerCapture，默认关闭）

- **涉及文件与行号**：`Services/ExplorerCaptureService.cs:76` `ResolveBudgetMs=650`、`81` `PollDelaysMs={15,20,25,35,50}`、`118-159` `Start()`（`139-158` `SetWinEventHook`，CREATE/SHOW/FOREGROUND/UNCLOAKED）；`Views/MainWindow.xaml.cs:761` `ApplyCaptureExplorerSetting`；`AppStorage.cs:188` `CaptureExplorer=false`。
- **为什么吃资源**：开启后全局 WinEvent 钩子 + 专用 STA 线程 + 轮询延迟，在低端机上持续占用一点 CPU 与句柄。默认关闭。
- **对应设置项**：`CaptureExplorer`（默认 `false` → 低端保持 `false`）。
- **实现难度**：低（已默认关闭）。

### 8.7 首次运行导入 360 数据

- **涉及文件与行号**：`App/Import360.cs:25` `Has360Data`、`29` `ImportBookmarks`、`77` `ImportSessionPaths`。
- **为什么吃资源**：仅首次运行、且检测到 360 数据时执行一次，不是长期瓶颈。
- **对应设置项**：无。
- **实现难度**：—

### 8.8 日志写入

- **涉及文件与行号**：`Services/AppStorage.cs` 中 `Log` 追加写入，`AppStorage.cs:1103` `MaxLogBytes = 1 MB` 轮转。
- **为什么吃资源**：按量很小；机械盘上频繁写日志会带来额外 I/O。可接受。
- **对应设置项**：新增（第 2 轮，可选）`LogLevel`（低端 `Error`）。
- **实现难度**：低。

---

## 9. 「低端电脑模式」一键预设开关清单（按性价比排序）

> 性价比 = 省下的资源 ÷ 实现成本与功能损失。
> 标注 `[已有]` 的表示设置项已存在，只需预设赋值；`[新增]` 的表示第 2 轮需要新增 key 并接入设置页（`Services/AppStorage.cs` 的 `AppSettings`、`Views/SettingsWindow.xaml`、`Views/SettingsWindow.xaml.cs:716-800` 的 `Ok_Click`）。
> 「进预设」列统一说明一键预设是否写入该项，避免清单与表格不一致。

| 排名 | 开关 / 动作 | key 名 | 默认值 | 低端档建议值 | 类型 | 实现难度 | 进预设 | 主要收益 / 说明 |
|---|---|---|---|---|---|---|---|---|
| 1 | 关闭原生详细信息窗格 | `ShowDetailsPane` | `true` | `false` | 已有 | 低 | 是 | 少一个 shell 窗格及元数据读取 |
| 2 | 关闭原生导航侧边栏 | `ShowNativeSidebar` | `true` | `false` | 已有 | 低 | 是 | 少一棵导航树 |
| 3 | 关闭自动统计文件夹大小 | `AutoFolderSize`（接入 `FileCommandCoordinator.cs:680-683` / `742`） | `true` | `false` | 新增 | 低 | 是 | 机械盘选中文件夹不再递归扫描 |
| 4 | 限制同时存活标签数 | `MaxLiveViews`（`TabHibernationPolicy.cs:19`） | `8` | `2–3`（建议 3） | 新增 | 中 | 是 | 内存与句柄随活视图线性下降；HDD 上过小会拖慢切回休眠标签 |
| 5 | 缩短休眠空闲阈值 | `IdleThreshold`（`TabHibernationPolicy.cs:22`） | 2 min | 30 s | 新增 | 低 | 是 | 更早释放后台视图（定时器 30 s，实际判定 30–60 s） |
| 6 | 禁用缩略图/大图标视图（合并 ForceCompactViewMode） | `DisableThumbnailViews`（`Controls/BrowserTab.cs:1271` `ViewWheelLadder`；`Views/MainWindow.xaml.cs:964` `ViewModeMenuItem_Click`、`1069` `ApplySavedFolderView`、`993` `SyncViewMenuChecks`） | 允许 | 禁用并强制 Details | 新增 | 中 | 是 | 避免大图目录连续解码；需同时强制导航后视图 |
| 7 | 关闭悬停预取 | `EnableHoverPrefetch`（`TabStripController.cs:792-799` / `287`） | `true` | `false` | 新增 | 低 | 是 | 悬停休眠标签时不再提前 Materialize |
| 8 | 关闭地址栏自动补全 | `EnableAddressSuggestions`（`AddressOmniboxController.cs:766` / `778`） | `true` | `false` | 新增 | 低 | 是 | 输入路径时不再扫目录 |
| 9 | 关闭滚轮切视图 | `EnableWheelViewSwitch`（`StepViewByWheel:1699`） | `true` | `false` | 新增 | 低 | 是 | 避免误触 256 px 缩略图 |
| 10 | 禁用弹窗动画与阴影 | `DisableEffects`（`MainWindow.xaml:148/201/312`、`SettingsWindow.xaml:234`、`DropPointWindow.cs:486`） | `false` | `true` | 新增 | 低 | 是 | 菜单/弹窗少软件合成（收益小） |
| 11 | 弹窗改为不透明 | `DisableLayeredPopups` | `false` | `true` | 新增 | 中 | 是 | 分层窗口少软件合成；QuickLook/DropPoint 默认关闭，主要影响主窗弹窗 |
| 12 | 启动时不探测 Everything | `DeferEverythingProbe`（`MainWindow.xaml.cs:146`、`ProbeEverythingAvailability:72`） | `false` | `true` | 新增 | 中 | 是 | 首屏少一个后台探测；需在打开搜索面板/聚焦搜索框时再探测，否则首搜会走本地扫描 |
| 13 | 本地搜索兜底限流（保留兜底） | `LocalSearchMaxResults` / `LocalSearchTimeBudgetMs` / `LocalSearchProgressIntervalMs`（`LocalDirectorySearchService.cs:51/71`、`OmniboxSearchCoordinator.cs:635`） | 2000 / 5000 ms / 100 ms | 500 / 2000 ms / 300 ms | 新增 | 低 | 是 | 无 Everything 时扫描当前文件夹不再长时间占盘；需同步改 `:695` 文案 |
| 14 | 跳过壳层第二次主题下发（或改重绘模式） | `ShellThemeOnNavigate`（只跳过 `BrowserTab.cs:392-397`）或 `ShellRedrawMode=RdwInvalidate`（`ThemeManager.cs:238`） | 每次导航两次下发 + `RdwUpdateNow` | 只保留首次下发（深色必需）+ `RdwInvalidate` | 新增 | 中 | 是 | 切目录时少一次整树 SendMessage + 不再等待重绘完成 |
| 15 | 关闭书签栏 | `ShowBookmarkBar`（`SettingsWindow.xaml:398`） | `true` | `false` | 已有 | 低 | 是 | 省一层轻量 WPF 栏（收益小） |
| 16 | 缩短空闲内存修剪延迟 | `IdleTrimDelaySeconds`（`IdleMemoryTrimmer.cs:19`、`MainWindow.xaml.cs:150`） | 60 s | 20 s | 新增 | 低 | 可选（低优先） | 隐藏/最小化后更快释放工作集 |
| 17 | 关闭启动后自动更新检查 | `AutoCheckUpdates`（`AppStorage.cs:151`、`MainWindow.xaml.cs:877`、`SettingsWindow.xaml:971-975`） | `true` | `false` | 已有 | 低 | 可选（低优先） | 少一个启动 10 s 后的后台 HTTP 请求，收益小 |
| 18 | 降低文件夹大小统计并发 | `FolderSizeConcurrency`（`FolderSizeCache.cs:33`） | `2` | `1` | 新增 | 低 | 可选（仅保留自动统计时） | 机械盘 I/O 竞争减小 |
| 19 | 关闭会话恢复 | `RestoreLastSession`（`AppStorage.cs:225`、`SettingsWindow.xaml:494`） | `true` | `true`（保持） | 已有 | — | 否（仅可选） | 启动只物化 1 个标签，关闭没有启动收益，反而损失功能 |
| 20 | （归档，已删除）固定主题 | `Theme` | `FollowSystem` | — | 已有 | — | — | 无运行时收益：应用不监听系统主题变化，见 7.4 |

> 第 20 行为归档行（`Theme` 已移入下方移除清单），可执行项为第 1–19 项；其中「进预设=是」的是第 1–15 项。

**已从预设中移除的候选**：缓存容量（`DirectoryCacheCapacity` / `FolderSizeCacheCapacity`，内存 < 1–2 MB 且 `DirectoryListingCache` 仅地址补全使用）、`FlushSettingsToDisk`（写盘已有防抖，fsync 频率低，掉电风险大于收益）、`DisableShellSubclass`（功能损失大、收益可忽略，见 2.1）、`EnableLocalSearchFallback`（与限流互斥，保留兜底即可）、`ForceCompactViewMode`（合并进第 6 项）、`Theme`（无运行时收益）。

**一键预设建议（第 2 轮实现）**：在 `AppSettings` 增加 `PerformanceProfile`（`Default` / `LowEnd`），选中 `LowEnd` 时写入**上表第 1–15 项**（第 2 轮实现只写这 15 项，不附带第 16–18 项；写入第 3 项 `AutoFolderSize=false` 后第 18 项 `FolderSizeConcurrency` 已无意义，其余正文候选如 `StartupMinimal`、`QuickLookMaxDecodePixels`、`LogLevel`、`MaxThumbnailSize` 也不进预设）；不写入第 19 项，不覆盖用户已启用的扩展（`Models/ExtensionsRegistry.cs` 7 个内置扩展 `72/84/96/108/120/128/135` 均默认关闭，预设只做提示，不强行关闭用户已启用的扩展）。界面放在 `Views/SettingsWindow.xaml` 的「启动」或「外观」面板（`PanelStartup` 在 `SettingsWindow.xaml:469`，`PanelAppearance` 在 `:365`）。

**预设实现注意**：
- `AutoCheckUpdates` 只在启动时读取（`Views/MainWindow.xaml.cs:877`），设置页 `Ok_Click` 写入后需重启才生效，预设 UI 应提示；`RestoreLastSession` 同理（不在预设内）。
- `ShowDetailsPane` / `ShowNativeSidebar` / `ShowPreviewPane` / `ShowBookmarkBar` 在 `OpenSettings` 返回后已有即时应用逻辑（`Views/MainWindow.xaml.cs:816-835` 及末尾 `DualPaneController.SyncWindowOverrides`，其中 `ShowBookmarkBar` 由后者按设置收敛），预设写入后走同一路径。
- 第 14 项注意深色模式约束：`Controls/BrowserTab.cs:382-384` 的首次下发不能跳过，只能跳过 `392-397` 的第二次或改用 `RdwInvalidate`。
- 第 12 项需要把首次探测挂到打开搜索面板/聚焦搜索框时，否则首搜会落到本地扫描。

**建议优先级**：
- **先做（纯开关或小改动，低风险）**：第 1、2、3、5、7、8、9、10、13、15 项。
- **次做（需改逻辑/改签名）**：第 4、6、11、12、14、16、17、18 项。
- **分发建议**：低端机优先引导使用安装版（ReadyToRun 目录发布），避免便携单文件自解压成本（见 1.2）。

---

## 附 A：保持默认、不需要动作的项

- `ShowPreviewPane`（默认 `false`，`AppStorage.cs:159`）、`ShowSecondPane`（默认 `false`，`AppStorage.cs:271`）、`ShowNativeCommandBar`（默认 `false`，`AppStorage.cs:138`）、`CaptureExplorer`（默认 `false`，`AppStorage.cs:188`）、`CloseToTray`（默认 `false`，`AppStorage.cs:228`）。
- 7 个内置扩展全部默认关闭（`Models/ExtensionsRegistry.cs:72/84/96/108/120/128/135`）。低端机保持默认即可；预设不应覆盖用户已启用的扩展，只做提示。

## 附 B：未覆盖与不确定项

- 本文档未在真实低端机上做运行时测量；`docs/2026-11-29-performance-a11y-audit.md` 中的启动基线（首帧约 919.3 ms、导航完成约 1510.5 ms、第 1 轮修复后中位数约 1170.5 ms）来自此前审计记录，本次未复测。文中「每个标签数 MB」来自源码注释（`TabStripController.cs:88`、`617`），不是实测值。
- 原生 `ExplorerBrowser` 的内部行为（虚拟化、缩略图缓存、事件风暴）属系统组件，只能根据调用点与源码注释判断，无法在仓库内验证其内存数字。
- Everything 常驻进程自身的内存开销不在本仓库代码范围内，表中只按「是否探测/依赖」评估。
- `ApplyBreadcrumbDisplay` 在 resize tick 时用 `FormattedText` 重测段宽（`AddressOmniboxController.cs:236/282`）属小开销，未实测定量，建议观察后再决定是否处理。
- 新增 key 的具体命名与默认值以第 2 轮实现为准；本文档给出的是建议名。

---

## 11. 已实现（第 2 轮，2026-12-25）

> 分支 `legion/charlie`（基于 `master@86ccafb`），工作目录为独立 worktree `D:\Projects\FileTabs-charlie`；下列行号以该分支提交时的文件为准。

### 11.1 设置入口与持久化

- **设置 key 定义**：`Services/AppStorage.cs:182-230` 新增 16 个 `AppSettings` 属性：`PerformanceProfile`（默认 `Default`）、`AutoFolderSize`、`MaxLiveViews`、`IdleThresholdSeconds`、`DisableThumbnailViews`、`EnableHoverPrefetch`、`EnableAddressSuggestions`、`EnableWheelViewSwitch`、`DisableEffects`、`DisableLayeredPopups`、`DeferEverythingProbe`、`LocalSearchMaxResults`、`LocalSearchTimeBudgetMs`、`LocalSearchProgressIntervalMs`、`ShellThemeOnNavigate`、`ShellRedrawMode`。持久化沿用 `AppStorage.LoadSettings` / `SaveSettings` 与 `AppStorageJsonContext`，未改存储格式；缺字段的旧 `settings.json` 反序列化后由属性初始值补默认值。
- **预设与默认值纯逻辑**：`Models/PerformanceSettingsLogic.cs:52-80` `ApplyLowEndPreset`（只写第 1–15 项，不动 `Theme`、`RestoreLastSession`、`AutoCheckUpdates`、扩展等）、`:82-105` `ApplyDefaults`（恢复这 15 项 + `PerformanceProfile=Default`）；`:107-124` 数值解析与钳制；`:142-149` 本地搜索选项；`:191-205` 滚轮视图阶梯。
- **设置界面**：`Views/SettingsWindow.xaml:347` 导航项「低端电脑 / 性能」；`:837` `PanelPerformance`；`:843` 「恢复默认」按钮；`:859` 总开关 `LowEndModeCheckBox`；`:876-1122` 各独立控件。
- **绑定 / 保存 / 立即生效**：`Views/SettingsWindow.xaml.cs:226-274` 回填控件（总开关切换时用新建 `AppSettings` 套预设/默认值，仅改界面，`279-294`）；`:295-301` 恢复默认；`:302-339` 未保存检测；`:340-378` `WritePerformanceSettings` 写回 `AppSettings.Current`；`:962` 在 `Ok_Click` 调用；保存后 `AppStorage.SaveSettings` 由既有流程落盘，`Views/MainWindow.xaml.cs:791` 记录改动前快照、`:799-802` 仅在对话框返回 `true` 时调用 `ApplyPerformanceSettingsAfterDialog` 立即生效；启动时 `:107` 调用 `ApplyPerformanceVisualSettings`。
- **测试结果**：`PerformanceSettingsTests` 9/9 通过（`tests/FileTabs.Tests/PerformanceSettingsTests.cs:34-300`，含源码接入守卫 `EveryPerformanceSettingIsReadByProductCode`）；`AppStorageTests` 新增 2/2 通过（`tests/FileTabs.Tests/AppStorageTests.cs:281` 往返+恢复默认、`:333` 缺字段回退默认）；`SourceGuardTests.EveryLiteralLucideIconKind_IsDeclaredInEnum`（`:92`）扫描 XAML 图标字面量；全量 `585/585` 通过（第 2 轮复核修正后）。

### 11.2 逐项实现（第 1–15 项）

| # | 设置 key | 低端预设值 | 生效位置（文件:行号） | 测试 |
|---|---|---|---|---|
| 1 | `ShowDetailsPane` | `false` | 预设写入 `Models/PerformanceSettingsLogic.cs:52`；初始导航 `Controls/BrowserTab.cs:351`；设置返回后 `Views/MainWindow.xaml.cs:604`、`:843-849`、`Controllers/DualPaneController.cs:545-551` | `LowEndPresetWritesTheFifteenDocumentedItemsOnly`、`ApplyDefaultsRestoresPresetItemsWithoutTouchingOthers`、`EveryPerformanceSettingIsReadByProductCode` |
| 2 | `ShowNativeSidebar` | `false` | `Controls/BrowserTab.cs:345`；设置返回后 `Views/MainWindow.xaml.cs:829-833`；双栏 `Controllers/DualPaneController.cs:506` | 同上 |
| 3 | `AutoFolderSize` | `false` | `Controllers/FileCommandCoordinator.cs:680-684`（关闭时取消递归统计并只显示数量，不再 `BeginFolderSizeSummary`）；设置变更后 `Views/MainWindow.Performance.cs:121-125` 触发状态栏刷新 | `LowEndPreset…`、`EveryPerformanceSettingIsReadByProductCode` |
| 4 | `MaxLiveViews` | `3` | `Controllers/TabStripController.cs:629` 解析（`ResolveMaxLiveViews` 0→8、钳制 1–32）；`Models/TabHibernationPolicy.cs` 四参重载；设置返回后 `TabStripController.cs:831` `ReevaluateHibernation`（`MainWindow.Performance.cs:128`） | `HibernationPolicyHonorsConfiguredQuotaAndThreshold`、`EnumsAndNumericSettingsAreNormalizedAndClamped`、`EveryPerformanceSetting…` |
| 5 | `IdleThresholdSeconds` | `30` | `Controllers/TabStripController.cs:644-645` 传入 `TabHibernationPolicy.SelectForHibernation` 四参重载；`ResolveIdleThresholdSeconds` 钳制 5–3600 | `HibernationPolicyHonorsConfiguredQuotaAndThreshold`、`EveryPerformanceSetting…` |
| 6 | `DisableThumbnailViews` | `true` | `Controls/BrowserTab.cs:1233-1241` `SetViewMode` 统一收口缩略图→`Details`；`:1701-1707` 滚轮阶梯过滤；`Views/MainWindow.xaml.cs:991-996` 菜单点击兜底、`:1091-1095` `ApplySavedFolderView` 强制 `Details`、`:1024`/`SyncViewMenuChecks` 禁用菜单；`Views/MainWindow.Performance.cs:83-92` 禁用缩略图菜单项、`:104-119` 切换时刷新已物化标签 | `WheelViewLadderDropsThumbnailsWhenDisabled`、`EveryPerformanceSetting…` |
| 7 | `EnableHoverPrefetch` | `false` | `Controllers/TabStripController.cs:289` `PrefetchTab` 与 `:799` 鼠标悬停入口提前返回；关闭后 `CancelHoverPrefetch()`（`:824`，由 `Views/MainWindow.Performance.cs:101` 调用） | `LowEndPreset…`、`EveryPerformanceSetting…` |
| 8 | `EnableAddressSuggestions` | `false` | `Controllers/AddressOmniboxController.cs:770-776` `QueueAddressSuggestions` 取消并关闭弹窗、不再扫同级目录；`:840-843` `ApplyAddressSuggestionSetting`（由 `Views/MainWindow.Performance.cs:100` 调用） | `LowEndPreset…`、`EveryPerformanceSetting…` |
| 9 | `EnableWheelViewSwitch` | `false` | `Controls/BrowserTab.cs:1701` `StepViewByWheel` 提前返回；`:1510` Ctrl+滚轮壳层子类化处理不吞消息 | `WheelViewLadderDropsThumbnailsWhenDisabled`、`EveryPerformanceSetting…` |
| 10 | `DisableEffects` | `true` | `Views/MainWindow.Performance.cs:44-81`：清空收藏夹卡片 `DropShadowEffect`、弹窗 `PopupAnimation=None`；启动 `Views/MainWindow.xaml.cs:107`、设置返回 `MainWindow.Performance.cs:98`；`Views/DropPointWindow.cs:489` 跳过计数缩放动画；`Views/SettingsWindow.xaml.cs:379-392` 关设置页 7 个下拉框的弹窗动画 | `LowEndPreset…`、`EveryPerformanceSetting…` |
| 11 | `DisableLayeredPopups` | `true` | `Views/MainWindow.Performance.cs:56-80`：8 个主窗弹窗 `AllowsTransparency=false`，收藏夹卡片圆角/阴影留白同步收掉；应用时机同第 10 项 | `LowEndPreset…`、`EveryPerformanceSetting…` |
| 12 | `DeferEverythingProbe` | `true` | 启动门控 `Views/MainWindow.xaml.cs:147-150`；`Controllers/OmniboxSearchCoordinator.cs:113-118` `EnsureEverythingProbed`（已探测/探测中/30 s 节流则跳过），`FocusSearchBox` `:148` 调用；设置里由开转关后 `Views/MainWindow.Performance.cs:102-105` 立即补探测 | `LowEndPreset…`、`EveryPerformanceSetting…` |
| 13 | `LocalSearchMaxResults` / `LocalSearchTimeBudgetMs` / `LocalSearchProgressIntervalMs` | `500` / `2000` / `300` | `Models/PerformanceSettingsLogic.cs:142-149` `BuildLocalSearchOptions`；`Controllers/OmniboxSearchCoordinator.cs:645` 传入 `RunLocalSearchAsync`；`:709` 超时提示文案；`:743` `SetBackend` 提示文案 `DescribeLocalSearchLimits` | `LocalSearchOptionsFollowSettings`、`EnumsAndNumericSettingsAreNormalizedAndClamped`、`EveryPerformanceSetting…` |
| 14 | `ShellThemeOnNavigate` / `ShellRedrawMode` | `false` / `RdwInvalidate` | `Controls/BrowserTab.cs:384` 首次主题下发保留（深色模式必需），`:397` 后台第二次下发由 `ShellThemeOnNavigate` 门控；`App/ThemeManager.cs:237-242` 按 `ShouldUseImmediateRedraw` 决定是否带 `RdwUpdateNow`；`Models/PerformanceSettingsLogic.cs:163-170` | `ShellRedrawModeNormalizesAndSelectsFlags`、`EveryPerformanceSetting…` |
| 15 | `ShowBookmarkBar` | `false` | `Controllers/DualPaneController.cs:520-535` `SyncWindowOverrides`（`OpenSettings` 末尾 `Views/MainWindow.xaml.cs:856` 调用，双栏时仍按 `HideBookmarkBarInDualPane` 覆盖）；启动 `Views/MainWindow.xaml.cs:589` | `LowEndPreset…`、`ApplyDefaults…`、`EveryPerformanceSetting…` |

### 11.3 未实现 / 未覆盖与原因

- **第 16–18 项（`IdleTrimDelaySeconds`、`AutoCheckUpdates` 预设值、`FolderSizeConcurrency`）未实现**：第 9 节标为「可选（低优先）」或「仅保留自动统计时」；且预设关闭第 3 项 `AutoFolderSize` 后第 18 项已无意义，按任务约定只落「进预设=是」的 15 项。
- **第 19 项 `RestoreLastSession` 未改**：不进预设，保持用户原值。
- **第 20 项 `Theme` 已归档**：无运行时收益，未改。
- **`DisableLayeredPopups` 只覆盖主窗口 8 个 `Popup`**：QuickLook / DropPoint 扩展默认关闭（见附 A），未改其窗口；若用户启用这些扩展，其分层窗口仍按原样显示。
- **`ApplySavedFolderView` 的强制 `Details` 只在导航落地/设置切换时生效**：用户若在缩略图被禁用时通过外部入口直接调 `SetViewMode`，仍由 `BrowserTab.SetViewMode:1233` 统一兜底，不会漏出缩略图。
- **未做真机验证**：没有在 4–8 GB / 机械盘机器上复测冷启动、内存与磁盘 I/O；也没有手动启动 GUI 点击设置面板逐项验证（仅通过构建、单元测试、源码接入守卫验证）。

### 11.4 第 2 轮复核（Golf P0）修正

- **P0（图标枚举）**：`Views/SettingsWindow.xaml:351` 的 `Kind="Zap"` 改为已存在的 `Wrench`（`Controls/LucideIcon.cs:49` 枚举成员 + `:186` 描边路径）；新增 `SourceGuardTests.EveryLiteralLucideIconKind_IsDeclaredInEnum`（`tests/FileTabs.Tests/SourceGuardTests.cs:92`）扫描全部 XAML 中 `local:LucideIcon` 的 `Kind` 字面量，要求均为 `LucideIconKind` 成员（跳过 `{Binding}`）。修正后实际在 STA 线程 `new SettingsWindow()` 构造成功（不再抛 `XamlParseException`）。
- **P2-1（非档位数值误报未保存 / 静默改值）**：新增 `PerformanceSettingsLogic.ResolveSelectedOption`（`Models/PerformanceSettingsLogic.cs:144`）；`HasPerformanceUnsavedChanges`（`Views/SettingsWindow.xaml.cs:302`）改为比较下拉选中索引与存盘值对应的最近档位索引；`WritePerformanceSettings`（`:340`）在用户未改动该下拉时保留原始值（如手改的 `5` 保持 `5`），只有切换档位才写新值。
- **P2-2（`DisableEffects` 下拉框覆盖）**：`ApplySettingsPopupEffects`（`Views/SettingsWindow.xaml.cs:379`）的 `ComboBox` 列表从 2 个扩到 7 个，补上性能页 5 个下拉框。
- **P2-3（取消对话框空跑）**：`Views/MainWindow.xaml.cs:799-802` 把 `ApplyPerformanceSettingsAfterDialog` 移入 `window.DialogResult == true` 分支；`Views/MainWindow.Performance.cs:102-105` 的补探测只在 `DeferEverythingProbe` 由 `true` 变 `false` 时触发，取消设置不再触发任何性能应用逻辑。
- **P2-4（`NormalizeProfile` 无产线调用）**：`PerformanceSettingsLogic.IsLowEndProfile`（`Models/PerformanceSettingsLogic.cs:40`）改为调用 `NormalizeProfile`，不再有未使用的辅助函数。
