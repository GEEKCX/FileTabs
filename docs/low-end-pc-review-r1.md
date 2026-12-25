# 第 1 轮复核意见：低端电脑性能优化分析

- 复核对象：`docs/low-end-pc-optimization.md`（未提交，工作区新增文件）
- 复核基线：`master` 提交 `86ccafb`（`git log --oneline -1` 确认），工作区仅有 `.alma/` 与该文档两个未跟踪项
- 复核方式：只读对照源码，逐条核对文档中的文件路径、行号与论断；用 Python 打印指定行区间、用 `rg` 做全仓检索；未构建、未运行程序
- 结论：**FAIL**。文档结构完整、约 85% 的行号引用属实，但存在 **5 处会误导第 2 轮实现的事实性错误**、**约 20 处行号错位**、以及 **预设清单与性价比排序的明显问题**。按「必改项」修订后可再审。

---

## 一、事实性错误（P0，必须改）

### 1. 本地搜索不是「整盘 BFS」（0.#5、5.2）

- 文档：没有 Everything 时「对整盘做 BFS 递归枚举」。
- 源码：`Controllers/OmniboxSearchCoordinator.cs:308-311` `LocalSearchRoot()` 返回的是 `_searchScopePath`（用户显式选的盘符/目录）或 `FocusedFolderPath()`（焦点窗格的**当前文件夹**）。范围菜单默认是「此电脑」（`_searchScopePath == null`），本地模式下 `UpdateScopeText()`（313-320）把它显示为「当前文件夹」。当前文件夹不是文件系统目录时直接提示无法搜索（603-614）。
- 影响：默认场景扫描的是当前文件夹，不是整盘；文档按「整盘 5 秒持续占盘」定严重度偏高。应改为「当前文件夹（或用户显式选择的范围）的 BFS 递归枚举」。

### 2. 会话恢复不会「按标签数量逐个创建并导航」（0.#3、1.4）

- 文档：`RestoreLastSession` 会「按上次的标签数量逐个创建并导航，标签多时启动期 I/O 与内存同时上升」。
- 源码：`Controllers/SessionCoordinator.cs:69-117` `RestoreSession` 对恢复的标签只调用 `CreateTab` 建元数据（92-93 行注释明确「Tabs stay metadata-only until first activation」），最后只 `ActivateTab(active)`（114-116）；`Controllers/TabStripController.cs:517-528` 只对激活标签调 `PrewarmNavigation` + `EnsureTabMaterialized`。无论上次开多少标签，启动时**只物化 1 个视图**。
- 影响：第 2 项（关闭会话恢复）的收益描述不成立；关掉反而损失「恢复标签」功能。应保留 `RestoreLastSession=true`，标签多的问题交给 `MaxLiveViews` 处理。

### 3. 「跟随系统」主题在运行时不监听系统切换，不会触发重建（7.4、第 17 项）

- 文档：低端建议固定 `Light`/`Dark`，「避免跟随系统时在昼夜切换触发重建」。
- 源码：全仓 `rg "SystemEvents|WM_SETTINGCHANGE|UserPreferenceChanged|StaticPropertyChanged|AppsUseLightTheme"` 只命中 `App/ThemeManager.cs:186`（读注册表判断当前深浅）；`ThemeManager.Apply` 只在 `Views/MainWindow.xaml.cs:592`（启动）与 `Views/SettingsWindow.xaml.cs:793`（设置页确定）被调用。运行期间系统主题变化**不会**触发任何重建。
- 影响：第 17 项收益为 0，应从预设清单移除（保留 `FollowSystem` 即可）。

### 4. `ShellThemeOnNavigate=false` 按文档描述不可行（1.6、第 14 项）

- 文档：「默认 true → 低端 false，只在主题真正切换时下发」。
- 源码：`Controls/BrowserTab.cs:382-383` 注释明确写「Navigation rebuilds the DirectUI view; reapply without it the new shell surface follows the light system theme again.」——导航后重新下发主题是**正确性要求**，不是冗余。深色模式下跳过会让文件列表退回浅色。
- 可行改法：只跳过 `BrowserTab.cs:392-397` 的第二次（`DispatcherPriority.Background`）下发；或仅在浅色主题下跳过；或采用文档自己提的另一方案 `ShellRedrawMode`（`App/ThemeManager.cs:237-238` 把 `RDW_UPDATENOW` 换成 `RDW_INVALIDATE`，不等待重绘）。文档需改写该项并标注深色模式约束。

### 5. `DisableShellSubclass` 严重低估功能损失（2.1、第 25 项）

- 文档：「放弃滚轮切视图等增强」「损失滚轮/快捷键增强」。
- 源码：`Controls/BrowserTab.cs:1460-1587` `ShellSubclassProc` 实际承担：
  - 空白处双击弹收藏夹菜单（1480-1508）、鼠标按下收起收藏夹（1484-1490）
  - 双栏焦点跟踪（`WmSetFocus` → `ShellFocusEntered`，1496-1499）
  - Ctrl+滚轮切视图（1510-1516）
  - Alt+Left/Right、Ctrl+Left/Right 导航/切标签（1521-1554）
  - Ctrl+W / Ctrl+T 等窗口快捷键（1556-1584）
  - `WmNcDestroy` 清理子类映射（1463-1473）
- 影响：关闭后丢的是收藏夹双击、文件列表内全部 Ctrl 快捷键、Alt/Ctrl 方向键与双栏焦点，不只是「滚轮切视图」。收益只是省每窗口一次 WndProc 转发，可忽略。应把该项从预设移除，或在表中明确标为「不建议」。

---

## 二、表述不准确（P0/P1，需修正）

6. **0.#2 主题消息次数**：`App/ThemeManager.cs:211-239` 实际是「对每个匹配 `ThemedShellClasses` 的子窗口发 1 次 `SendMessageTimeout(WM_THEMECHANGED)`（229-230）+ 对根窗口发 1 次（235-236）」，然后 `RedrawWindow`（237-238）。文档写「对每个窗口 … 两次」是把「`NavigationComplete` 里整套 `ApplyShellTheme` 跑两遍（`BrowserTab.cs:384` 与 392-397）」误写成了每个窗口两次。
7. **0.#4 / 8.3 枚举 API 名**：实际是 `FileSystemEnumerable<long>`（`Services/FolderSizeCache.cs:228`），不是 `EnumerateFileSystemEntries`。行为结论正确：选中全是文件夹（含单选）即触发（`Controllers/FileCommandCoordinator.cs:680-683`；`Services/ShellViewQuery.cs:114-174` 确认单选文件夹 `AllFolders=true`）。
8. **0.#1「几百 MB 工作集」无依据**：源码注释给的量级是「每个标签数 MB」（`Controllers/TabStripController.cs:88`、617）。应改为估计值并标注未实测（与附录一致）。
9. **8.5 托盘与扩展开关矛盾**：托盘是常驻的（`Services/DropPointManager.cs:69` `EnsurePersistentTray`，`App/App.xaml.cs:314` 无条件调用）；只有热键与拖放板依赖 `droppoint` 扩展（`App/App.xaml.cs:317-320`）。文档前句写「首帧后总会创建」、后句又写「托盘/热键仅在扩展启用时生效」，自相矛盾。
10. **1.2 便携版也开了 ReadyToRun**：`publish.ps1:88, 102` 便携发布同样 `PublishReadyToRun=true`；「省掉单文件每次冷启动的自解压开销」的说明在 `CHANGELOG.md:206`，不在 `publish.ps1` 注释里。
11. **4.2「后端选择已存在」不准确**：只有内部枚举 `SearchBackend { None, Everything, Local }`（`Controllers/OmniboxSearchCoordinator.cs:37`）与自动降级；没有用户可选后端，`ApplyBackendChrome`（110-120）只按探测结果切 UI。另外强制 Local 不会让 Everything 进程退出（它是独立程序），应说「不依赖/不探测 Everything」。
12. **1.3「首个标签走 EnsureTabMaterialized」**：实际是保存的 active 标签（无记录才用第 0 个），`SessionCoordinator.cs:114-116`。
13. **7.4「对所有标签 Hibernate 并重新 Materialize」**：`Views/MainWindow.xaml.cs:800-814` 只对已物化标签 `Hibernate()`，并只立即重建 active 标签；后台标签留到激活时重建。
14. **0.#3 / 1.1 把后台任务说成「同步」**：`ProbeEverythingAvailability` 内部是 `Task.Run`（`OmniboxSearchCoordinator.cs:78`）；`CheckForUpdatesOnStartupAsync` 先 `await Task.Delay(10s)`（`MainWindow.xaml.cs:885`），都不阻塞首帧。启动真正同步的只有 12 个控制器、XAML 解析与 `Startup()`（含 `RestoreSession`）。
15. **4.3 `DirectoryListingCache` 的用途**：全仓调用方只有地址栏补全（`Services/AddressSuggestionBuilder.cs:239`）、`BenchCommand` 与若干 `Invalidate`；不是文件列表缓存。这直接影响第 19 项的价值判断（见第五节）。
16. **8.2 悬停预取触发**：由 `TabItem_MouseEnter` 启动 180 ms 计时（`Controllers/TabStripController.cs:792-799`），且只对休眠标签生效；文档「鼠标悬停 180 ms 就预取」建议补上「休眠标签」。

---

## 三、行号错位清单（文档声称「行号以该提交为准」，需修正）

| 引用 | 文档行号 | 实际行号 | 备注 |
|---|---|---|---|
| `Views/MainWindow.xaml.cs` 构造函数 | 88 | 87 | 88 是 `{` |
| 创建 12 个控制器 | 95-106 | 94-105 | 12 行连续赋值 |
| `InitializeComponent()` | 107 | 106 | |
| `App/ShellOpenBroker.cs` `PhaseOneWaitMs` | 50 | 47 | 值 45 正确 |
| `ColdStartExtraWaitMs` | 54 | 51 | 值 150 正确 |
| `PhaseTwoWaitMs` | 58 | 56 | 值 1200 正确 |
| `Handle` | 97 | 93 | |
| 握手泵 `Pump` | 129 | 130 | |
| `Services/DropPointManager.cs` `EnsurePersistentTray` | 68 | 69 | |
| `Services/ExplorerCaptureService.cs` `PollDelaysMs` | 72 | 81 | 值正确 |
| `ResolveBudgetMs` | 72 附近 | 76 | 值 650 正确 |
| WinEvent 钩子 | 107-160 | `Start()` 118-159，`SetWinEventHook` 139-158 | |
| `Services/QuickLookLoader.cs` `DecodeImage` | 190 | 185 | |
| 4 MB 判断 / `DecodePixelWidth` | 200-203 | 198-201 | |
| `ReadPrefix` | 215 | 209 | |
| `Controllers/AddressOmniboxController.cs` `BreadcrumbChevron_Click` | 448 | 444 | |
| `Services/AddressSuggestionBuilder.cs` `GetAddressDirectoryEntries` | 237 | 221 | |
| `Controllers/NavigationHistory.cs` `FlushRecentLocations` | 172 | 166 | |
| `publish.ps1` 便携发布块 | 83-112 | 83-111 | 文件共 111 行 |
| `Controls/BrowserTab.cs` `InstallShellSubclassTree`「双遍」 | — | 单次 `EnumChildWindows` | 「两遍」是导航里调用两次（386 与 396） |
| `App/Program.cs` 分支列表 | — | 漏了 `--uninstall-redirect`（56-66） | |

---

## 四、抽查通过清单（已逐行核对，属实）

以下引用均已在 `86ccafb` 源码中确认：

- 启动/入口：`App/Program.cs:15`、`81-83`；`App/App.xaml.cs:43`、`51-62`、`186`、`200`、`237-246`、`298-309`、`312-322`；`publish.ps1:49-82`、`83-111`
- 设置默认值：`Services/AppStorage.cs:134`（`ShowBookmarkBar=true`）、`136`（`ShowNativeSidebar=true`）、`138`（`ShowNativeCommandBar=false`）、`140`（`FollowSystem`）、`151`（`AutoCheckUpdates=true`）、`159`（`ShowPreviewPane=false`）、`161`（`ShowDetailsPane=true`）、`168`（`HideBookmarkBarInDualPane=true`）、`188`（`CaptureExplorer=false`）、`225`（`RestoreLastSession=true`）、`228`（`CloseToTray=false`）、`271`（`ShowSecondPane=false`）、`975`（`WriteFileAtomically`）、`987`（`Flush(flushToDisk: true)`）、`1103`（`MaxLogBytes = 1 MB`）
- 休眠策略：`Models/TabHibernationPolicy.cs:19`（`MaxLiveViews = 8`）、`22`（`IdleThreshold = 2 min`）；`TabStripController.cs:628`、`642-649` 使用
- `Controls/BrowserTab.cs`：`199`、`214`、`329`、`340-353`、`361`、`384`、`392-397`、`441`、`456`、`470`、`508`、`951`（`Hibernate` → `Dispose`）、`964`（`ApplyShellTheme`）、`1231`、`1255`、`1271-1279`、`1338`、`1383`、`1699`、`1716`
- `App/ThemeManager.cs`：`70`、`127`、`211`、`229-230`、`235-236`、`237-238`
- `Views/MainWindow.xaml.cs`：`146`、`147`、`150-157`、`214`、`262`、`274`、`285`、`304`、`455-483`、`761`、`776`、`875-912`、`1035`、`1060`（600 ms）、`1069`、`1092`、`1105`
- `Views/MainWindow.xaml`：`8`、`148-149`、`181`、`200-201`、`266`、`311-312`、`586-593`、`765`、`892-893`、`920`、`928-929`、`1300`、`1317`、`1517`
- `Views/SettingsWindow.xaml`：`232-234`、`365`、`398`、`414`、`430`、`442-446`、`458-462`、`469`、`494`、`969-975`；`.xaml.cs:620`、`716-800`
- 控制器/服务：`Controllers/SessionCoordinator.cs:55`、`69-117`、`161`；`Controllers/FileCommandCoordinator.cs:65`、`87`、`665`、`668-685`、`700`、`724`、`742-784`、`786-830`；`Controllers/TabStripController.cs:57-60`、`90`、`93`、`217-220`、`287`、`326`、`351`、`621-650`；`Controllers/NavigationHistory.cs:77`
- `Controllers/OmniboxSearchCoordinator.cs:70`、`72`、`110`、`205`、`248`、`263`、`326`、`361`、`387`、`430`、`455-456`、`534`、`600`、`672`、`681`、`763`
- `Services/EverythingClient.cs:116`、`128`、`148`、`173`；`Services/LocalDirectorySearchService.cs:51`、`66`、`69`、`169`、`171`、`210`、`242`、`303`；`App/BackgroundIoScope.cs:14-23`
- `Services/DirectoryListingCache.cs:37`、`118`、`123`、`155`、`204`；`Services/FolderSizeCache.cs:25`、`30`、`33`、`60`、`69`、`125`、`217`、`224`、`226`、`247`（每 1024 项检查取消）
- `Services/QuickLookLoader.cs:39`、`44`、`53`、`54`、`57`；`Views/QuickLookWindow.xaml:7-8`、`13`；`.xaml.cs:41`
- `Services/UpdateService.cs:52`、`55-58`、`66`、`220`、`229`；`App/IdleMemoryTrimmer.cs:19`、`127`；`App/Import360.cs:25`、`29`、`77`；`App/GlobalHotKey.cs:40`
- `Services/DropPointManager.cs:111`、`183-195`、`200`；`Views/DropPointWindow.cs:65`、`486-497`
- `Models/ExtensionsRegistry.cs`：7 个 `Register`（72/84/96/108/120/128/135），全部默认关闭
- 结论性论断属实：无 `FileSystemWatcher`（全仓 `rg` 0 命中）、无自建缩略图缓存类、`CloudFileGuard` 被 `FolderSizeCache.cs:238/240` 与 `QuickLookLoader.cs:84` 引用、`FolderViews` 上限 500（`Services/FolderViewMemory.cs:48`）、`docs/2026-11-29-performance-a11y-audit.md` 基线 919.3 ms / 1510.5 ms / 第 1 轮修复后中位数 1170.5 ms

---

## 五、设置项可接入性与低端默认值评估（第 2 轮依据）

| # | 项 | 接入点（已核实） | 低端值评估 | 结论 |
|---|---|---|---|---|
| 1 | `AutoCheckUpdates` | 已有：`AppStorage.cs:151`、`MainWindow.xaml.cs:877`、`SettingsWindow.xaml:971-975` | `false` 合理但收益很小（启动 10 s 后一次 HTTP，24 h 节流） | 保留，排名下调 |
| 2 | `RestoreLastSession` | 已有：`AppStorage.cs:225`、`MainWindow.xaml.cs:461`、`SettingsWindow.xaml:494` | `false` **不合理**：只物化 1 个标签（见错误 2），关掉损失功能 | 从预设移除 |
| 3 | `ShowDetailsPane` | 已有：`AppStorage.cs:161`、`BrowserTab.cs:351`、`MainWindow.xaml.cs:1092`、`SettingsWindow.xaml:462` | `false` 合理 | 升到前 3 |
| 4 | `ShowNativeSidebar` | 已有：`AppStorage.cs:136`、`BrowserTab.cs:345`、`SettingsWindow.xaml:414` | `false` 合理 | 保留 |
| 5 | `AutoFolderSize` | 新增：`FileCommandCoordinator.cs:680-683` / `742` | `false` 合理，高价值 | 升到前 3 |
| 6 | `MaxLiveViews` | `TabHibernationPolicy.cs:19`，用于 `:41` 与 `TabStripController.cs:628` | `2` 偏激进；切回休眠标签需重建视图（HDD 慢），建议 2–3 | 需把 `const` 改成设置/参数 |
| 7 | `IdleThreshold` | `TabHibernationPolicy.cs:22`，用于 `:57` | `30 s` 合理；定时器 30 s 扫一次，实际空闲判定 30–60 s | 需改签名传阈值 |
| 8 | `EnableHoverPrefetch` | 新增：`TabStripController.cs:792-799` / `287` | `false` 合理 | 保留 |
| 9 | `DisableThumbnailViews` | 新增：`ViewWheelLadder:1271`、`ViewModeMenuItem_Click:964`、`ApplySavedFolderView:1069`、`SyncViewMenuChecks:993` | 合理，高价值；需同时强制导航后视图，否则 shell 文件夹模板仍可能用大图标 | 与 #23 合并 |
| 10 | `EnableAddressSuggestions` | 新增：`QueueAddressSuggestions:766`、`RefreshAddressSuggestionsAsync:778` | `false` 合理 | 保留 |
| 11 | `LocalSearchMaxResults` / `TimeBudgetMs` | `LocalSearchLimits.Default:51`、`LocalSearchOptions.Default:71`、调用点 `635` | 500 / 2000 ms 合理；注意 `695` 行状态文案写死「5 秒上限」需同步改 | 与 #12 互斥，二选一 |
| 12 | `EnableLocalSearchFallback` | 新增：`StartSearch:344-353` / `RunLocalSearchAsync:600` | `false` 偏激进，且与 #11 同时开启会让 #11 失效 | 建议改为「保留兜底 + 限流」 |
| 13 | `DeferEverythingProbe` | `MainWindow.xaml.cs:146`、`ProbeEverythingAvailability:72` | `true` 合理；需在打开搜索/聚焦搜索框时触发，否则首搜会走本地扫描 | 中改动 |
| 14 | `ShellThemeOnNavigate` | `BrowserTab.ApplyShellTheme:964` | 按文档方案不可行（错误 4） | 改为只跳过第二次下发或 `RDW_INVALIDATE` |
| 15 | `DisableEffects` | `MainWindow.xaml:148/201/312`、`SettingsWindow.xaml:234`、`DropPointWindow.cs:486` | `true` 合理，收益小 | 保留 |
| 16 | `DisableLayeredPopups` | 各 `Popup AllowsTransparency` 与 QuickLook/DropPoint 窗口 | 改动中；QuickLook/DropPoint 默认关闭，主要影响主窗弹窗 | 保留，降优先 |
| 17 | `Theme` | 已有：`AppStorage.cs:140`、`MainWindow.xaml.cs:592` | 无运行时收益（错误 3） | 移除 |
| 18 | `EnableWheelViewSwitch` | 新增：`StepViewByWheel:1699`（或 `1510-1516` gate） | `false` 合理 | 保留 |
| 19 | 两个缓存容量 | 常量 `DirectoryListingCache.cs:123`、`FolderSizeCache.cs:30` | **不建议**：2000 条内存 < 1–2 MB；`DirectoryListingCache` 仅地址补全使用（#10 会关掉它）；降容量反而增加 HDD 重扫 | 从预设移除 |
| 20 | `FolderSizeConcurrency` | `FolderSizeCache.cs:33` `SemaphoreSlim(2,2)` | `1` 合理，但仅在保留自动统计时有意义 | 与 #5 合并 |
| 21 | `IdleTrimDelaySeconds` | `IdleMemoryTrimmer.cs:19`、`MainWindow.xaml.cs:150` | `20 s` 合理，仅隐藏/最小化生效 | 保留，低优先 |
| 22 | `FlushSettingsToDisk` | `AppStorage.cs:987` | **不建议进预设**：写盘已有 300 ms/600 ms/1 s 防抖，fsync 频率低；掉电丢配置风险大于收益 | 移除 |
| 23 | `ForceCompactViewMode` | 新增：`ApplySavedFolderView:1069-1089` | 与 #9 重复 | 合并到 #9 |
| 24 | `ShowBookmarkBar` | 已有：`AppStorage.cs:134`、`SettingsWindow.xaml:398` | `false` 合理但收益很小（WPF 轻量栏） | 保留，低优先 |
| 25 | `DisableShellSubclass` | `InstallShellSubclassTree:1338` / `ShellSubclassProc:1460` | 功能损失大（错误 5），收益可忽略 | 移除 |
| 26 | 扩展默认关闭 | `ExtensionsRegistry` 7 个均默认关 | 已是默认；预设**不应强行关闭用户已启用的扩展**（会破坏用户配置） | 改为说明/提示，不写入 |
| 27 | 预览/第二窗格/命令栏/捕获 | 已默认 `false`（`AppStorage.cs:159/271/138/188`） | 无需动作 | 拆出为「保持默认」附录 |

**未在文档中展开、但第 2 轮可考虑的遗漏/补充**（均非颠覆性大头，按影响排序）：

1. `SelectionStateChanged` → `SyncSelectionButtonsAndStatusBar`（`TabStripController.cs:217-220` → `FileCommandCoordinator.cs:87-92`）每次选择变化都在 UI 线程做 `ShellViewQuery.GetSelectionSnapshot`（`Services/ShellViewQuery.cs:118-160`）；全选大量文件夹时逐项 COM `GetDisplayName`，文档只提了随后的递归统计，未提这一步。可并入 8.3。
2. `ApplyBreadcrumbDisplay` 每次窗口 resize tick 用 `FormattedText` 重测段宽（`AddressOmniboxController.cs:236, 282`）；7.5 只提了壳层抑制。低端机拖拽时可能有小开销，可观察后再定。
3. `PipeServerLoopAsync` 启动即起一个后台 `Task`（`App.xaml.cs:250`），量很小，可在 1.1 补一句。
4. `SettingsWindow` 每次打开都新建整窗并构建扩展行；非启动项，是否计入低端体验由第 2 轮决定。

**预设实现注意（供第 2 轮）**：

- 「已有」项里 `RestoreLastSession`、`AutoCheckUpdates`、`Theme` 只在启动时读取；在设置页 `Ok_Click` 写入后需重启才生效，预设 UI 应提示。
- `ShowDetailsPane`/`ShowNativeSidebar`/`ShowPreviewPane` 等在 `OpenSettings` 返回后已有即时应用逻辑（`MainWindow.xaml.cs:816-835`），预设写入后要走同一路径。
- 预设不应覆盖用户已启用的扩展（#26）。

---

## 六、27 项清单与「一键预设」范围复核

1. **范围自相矛盾**：文档 382 行写「把上表第 1–8、10–15、17–21 项批量写入」，但 #9（禁用缩略图视图，最高价值之一）与 #24 未列入；#16/#23/#25 也被排除，而 #17（无收益）、#19（无收益）、#22（有风险）反而被包含。表里应增加「是否进预设」一列并统一。
2. **互斥/重复**：#11 与 #12 互斥（#12 关闭兜底后 #11 的限流永远不生效）；#9 与 #23 重复；#5 与 #20 关联；#19/#22/#25/#17 建议删除或移出预设。
3. **非动作项占位**：#26/#27 是「保持默认」，建议拆成附录，预设实际动作控制在约 12–15 项。
4. **建议排序（按性价比）**：1 `ShowDetailsPane`；2 `ShowNativeSidebar`；3 `AutoFolderSize`；4 `MaxLiveViews`；5 `IdleThreshold`；6 `DisableThumbnailViews`（合并 `ForceCompactViewMode`）；7 `EnableHoverPrefetch`；8 `EnableAddressSuggestions`；9 `EnableWheelViewSwitch`；10 `DisableEffects`；11 `DisableLayeredPopups`；12 `DeferEverythingProbe`；13 本地搜索限流（保留兜底）；14 `ShellThemeOnNavigate`（按错误 4 修正后）；15 `ShowBookmarkBar`；16 `IdleTrimDelaySeconds`；17 `AutoCheckUpdates`；18 `FolderSizeConcurrency`（若保留自动统计之外的路径）；19 `RestoreLastSession`（可选，默认不关）；20 `Theme`（无收益，删）。移除：缓存容量、`FlushSettingsToDisk`、`DisableShellSubclass`。

---

## 七、必改项

**P0（不改会误导第 2 轮实现）**

1. 修正错误 1：本地搜索范围是当前文件夹/显式范围，不是整盘。
2. 修正错误 2：`RestoreLastSession` 只物化 1 个标签；调整第 2 项排名并从预设移除。
3. 修正错误 3：`FollowSystem` 无运行时监听；删除第 17 项收益或移除该项。
4. 修正错误 4：`ShellThemeOnNavigate` 深色模式约束，改写可行方案。
5. 修正错误 5：`DisableShellSubclass` 功能损失，从预设移除。
6. 修正 382 行一键预设清单与表格不一致（#9 漏项、#11/#12 冲突、#9/#23 重复）。
7. 修正错误 6（主题消息次数）与 0.#1「几百 MB」无依据。

**P1（建议本轮改）**

8. 修正第三节行号错位全部条目（或把「行号以该提交为准」改为「行号近似」）。
9. 按第五节结论调整 #19、#22、#25、#17 与 #11/#12、#9/#23 的处理。
10. 补充第五节「遗漏/补充」中的第 1 条（选择快照 O(n)）与第 3 条（`PipeServerLoopAsync`）。

---

## 八、复核命令与未验证项

**执行过的检查（可复现）**

- `git log --oneline -1` → `86ccafb refactor: rewrite breadcrumb collapse as independent implementation`
- `git status --short` → 仅 `?? .alma/` 与 `?? docs/low-end-pc-optimization.md`
- 用 Python 打印各文件指定行区间，核对行号与符号（`App/Program.cs`、`App/App.xaml.cs`、`Services/AppStorage.cs`、`Models/TabHibernationPolicy.cs`、`Controllers/SessionCoordinator.cs`、`App/ShellOpenBroker.cs`、`publish.ps1`、`Views/MainWindow.xaml(.cs)`、`Views/SettingsWindow.xaml(.cs)`、`Controls/BrowserTab.cs`、`App/ThemeManager.cs`、`Controllers/FileCommandCoordinator.cs`、`Controllers/TabStripController.cs`、`Controllers/NavigationHistory.cs`、`Services/FolderSizeCache.cs`、`Services/DirectoryListingCache.cs`、`Services/QuickLookLoader.cs`、`Services/LocalDirectorySearchService.cs`、`Services/EverythingClient.cs`、`Controllers/OmniboxSearchCoordinator.cs`、`Controllers/AddressOmniboxController.cs`、`Services/AddressSuggestionBuilder.cs`、`Services/SearchQueryBuilder.cs`、`App/IdleMemoryTrimmer.cs`、`Services/UpdateService.cs`、`App/BackgroundIoScope.cs`、`Models/ExtensionsRegistry.cs`、`Services/DropPointManager.cs`、`Services/ExplorerCaptureService.cs`、`App/GlobalHotKey.cs`、`App/Import360.cs`、`Views/QuickLookWindow.xaml(.cs)`、`Views/DropPointWindow.cs`、`Services/ShellViewQuery.cs`、`Services/FolderViewMemory.cs`、`docs/2026-11-29-performance-a11y-audit.md`）
- `rg -n "FileSystemWatcher"`（排除 docs/bin/obj）→ 0 命中
- `rg -ni "thumbnail.*cache|ThumbCache|IShellItemImageFactory"` → 0 命中
- `rg -n "SystemEvents|WM_SETTINGCHANGE|UserPreferenceChanged|StaticPropertyChanged|AppsUseLightTheme"` → 仅 `App/ThemeManager.cs:186`
- `rg -n "ThemeManager.Apply\("` → 仅 `SettingsWindow.xaml.cs:793`、`MainWindow.xaml.cs:592`
- `rg -n "Register\(new ExtensionFeature" Models/ExtensionsRegistry.cs` → 7 处
- `rg -n "DirectoryListingCache\.|FolderSizeCache\."`（排除 docs/tests）→ 调用方已核对
- `rg -n "EnsureTabMaterialized|LocalSearchRoot|SyncSelectionButtonsAndStatusBar|SelectionStateChanged"` → 调用链已核对

**未验证 / 风险**

- 未构建、未运行测试、未在低端机或任何真机上测量；文中所有内存/耗时数字（含源码注释的「每个标签数 MB」）均未复测。
- `ExplorerBrowser` 的虚拟化、缩略图解码、事件风暴行为属系统组件，只能依据调用点与源码注释判断。
- 未改动 `docs/low-end-pc-optimization.md`，也未改动任何源码；本次只新增本复核文件。


---

## 第 2 轮复核结论（修订后的 `docs/low-end-pc-optimization.md`）

- 复核对象：修订后的 `docs/low-end-pc-optimization.md`（未提交，工作区新增文件，410 行，修改时间 2026-12-25 23:19）
- 复核基线：`master` 提交 `86ccafb`；`git status --short` 仍只有 `.alma/` 与两份 docs 未跟踪，源码未改动
- 复核方式：只读对照源码；Python 按行号打印 + 关键词匹配 + 全仓 `.cs/.xaml` 扫描；未构建、未运行
- 结论：**PASS**。第 1 轮 7 项 P0 必改项全部清零，未发现新的 P0；修订后的新行号与新论断抽查全部属实；20 行表与「写入第 1–15 项」的预设说明一致、无硬性重复或互斥。剩余 7 条非阻塞小问题（P2）列在第三节，不影响第 2 轮按第 1–15 项落地。

### 一、7 个 P0 必改项逐条确认

| # | 修订位置（文档行） | 源码核对（86ccafb） | 状态 |
|---|---|---|---|
| 1 本地搜索范围 | 0.#5（15）、5.2（213-215） | `OmniboxSearchCoordinator.cs:308-311` `LocalSearchRoot()` 返回 `_searchScopePath` 或 `FocusedFolderPath()`；`:257` 默认菜单项「此电脑」、`:316-319` 本地模式显示「当前文件夹」、`:603-614` 非文件系统目录提示无法搜索；`LocalDirectorySearchService.cs:51` 2000 条 / 5 s、`:69` `ProgressIntervalMs=100`、「5 秒上限」文案在 `:695` | 已清除 |
| 2 RestoreLastSession | 0.#3（13）、1.3（49-50）、1.4（62-67）、第 19 项（378）、383 行 | `SessionCoordinator.cs:69-117`：恢复标签只 `CreateTab`（`:103`），最后只 `ActivateTab(active)`（`:114-116`）；`TabStripController.cs:517-528` 只对激活标签 `PrewarmNavigation` + `EnsureTabMaterialized`；`MainWindow.xaml.cs:461` 启动判断 | 已清除 |
| 3 FollowSystem 无运行时监听 | 7.4（274-279）、第 20 项标「已删除」、381 行移出 | 全仓 `.cs/.xaml` 扫描 `SystemEvents\|WM_SETTINGCHANGE\|UserPreferenceChanged\|StaticPropertyChanged\|AppsUseLightTheme` 仅命中 `ThemeManager.cs:186`；`ThemeManager.Apply` 只在 `MainWindow.xaml.cs:592` 与 `SettingsWindow.xaml.cs:793` 调用；主题切换时只重建已物化标签且只立即重建 active（`MainWindow.xaml.cs:800-814`） | 已清除 |
| 4 ShellThemeOnNavigate | 1.6（84-87）、第 14 项（373）、388 行 | `BrowserTab.cs:382-384` 注释与源码一致；方案改为只跳 `392-397` 的第二次下发（或 `ThemeManager.cs:238` 把 `RdwUpdateNow` 换 `RdwInvalidate`），并标明首次下发是深色模式正确性要求 | 已清除 |
| 5 DisableShellSubclass | 2.1（104）明确「不建议、不列入预设」；381 行移出 | `BrowserTab.cs:1460-1587` `ShellSubclassProc` 逐段核对：空白处双击（1480-1508）、按下收起（1484-1490）、`WmSetFocus`（1496-1499）、Ctrl+滚轮（1510-1516）、Alt/Ctrl 方向键（1521-1554）、Ctrl 快捷键（1556-1584）、`WmNcDestroy`（1463-1473），清单属实 | 已清除 |
| 6 预设清单一致性 | 第 9 节 20 行表新增「进预设」列；383 行 | 脚本解析：15 行「是」（第 1–15 项）、16–18「可选」、19「否（仅可选）」、20「—（已删除）」；383 行写「写入第 1–15 项（可选附带 16–18）、不写入第 19 项、不覆盖用户已启用的扩展」，与表一致；381 行移除清单含缓存容量、`FlushSettingsToDisk`、`DisableShellSubclass`、`EnableLocalSearchFallback`、`ForceCompactViewMode`、`Theme` | 已清除 |
| 7 主题消息次数 + 「几百 MB」 | 0.#2（12）、1.6（80）、0.#1（11）、附 B（405） | `ThemeManager.cs:211-239`：对每个匹配 `ThemedShellClasses`（`:70`）的子窗口发 1 次 `SendMessageTimeout(WM_THEMECHANGED)`（229-230，200 ms），根窗口 1 次（235-236），再 `RedrawWindow`（237-238）；「每个标签数 MB」确为 `TabStripController.cs:88`、`617-619` 注释原话，11 行改为「数十 MB 量级，未实测」 | 已清除 |

### 二、修订后的新行号 / 新论断抽查（均属实）

- `Views/MainWindow.xaml.cs`：`87` 构造、`94-105` 12 个控制器、`106` `InitializeComponent`、`146-147` 启动探测与更新检查、`150-157` trimmer、`455-483` `Startup()`、`592` `ThemeManager.Apply`、`761` `ApplyCaptureExplorerSetting`、`800-814`（807-811 只重建 active）、`816-835`（以及 837-846 `ShowDetailsPane` 即时应用）、`875-912`（877/878-882/885/887/896/901）、`964`、`993`、`1035/1060/1069`、`1092`、`1105`、`262/274/285/304`、`214`
- `Controls/BrowserTab.cs`：`361` `NavigationComplete`、`382-397`（含 389-391「懒惰创建、立即枚举会漏」注释）、`1338-1347` 单次 `EnumChildWindows` 于 386/396 调用两次、`1383` `RemoveShellHostBorder` 定义、`1271-1279` `ViewWheelLadder`（Details→List→SmallIcon→Icon→Thumbnail 96→256）、`1699/1716`、`1460-1587` 各段、`199/214/329/348/351/441/456/470/508/1231/1255`
- `Controllers/TabStripController.cs`：`57-60`、`88`（注释「每个标签数 MB」）、`90`、`93`、`217-220`、`287`、`326`、`351`、`517-528`、`617-619`（注释「数 MB/标签」）、`621-650`、`628`、`792-799`（只对未物化的休眠标签生效）
- `Controllers/SessionCoordinator.cs:69-117、92-93、103、114-116、55、161`；`Models/TabHibernationPolicy.cs:19/22/41/57`；`App/ShellOpenBroker.cs:47/51/56/93/130`；`Services/DropPointManager.cs:69/111/183-195/200`；`App/App.xaml.cs:237-246/250/298-309/312-322`（314 无条件 `EnsurePersistentTray`，317-320 门控 `droppoint`）；`App/Program.cs:15/56-66/81-83`
- `App/ThemeManager.cs:70/127/186/211/229-230/235-236/237-238`；`Services/QuickLookLoader.cs:39/44/53/54/57/185/198-201/209/84`；`Services/ExplorerCaptureService.cs:76/81/118-159/139-158`；`Controllers/AddressOmniboxController.cs:72/236/282/444/465/766/778/791`；`Services/AddressSuggestionBuilder.cs:49/50/59-91/221/239`；`Controllers/NavigationHistory.cs:77/166`
- `Controllers/OmniboxSearchCoordinator.cs:37/70/72/78/110-120/205/248/263/308-311/313-320/326/361/387/430/455-456/534/600/603-614/635/672/681/695/763`；`Services/LocalDirectorySearchService.cs:51/66/71/69/169/171/210/242/303`；`Services/EverythingClient.cs:116/128/148/173`；`Services/SearchQueryBuilder.cs:13/76-85`；`App/BackgroundIoScope.cs:14-23`
- `Services/FolderSizeCache.cs:25/30/33/60/69/125/217/224/226/228/247`；`Services/DirectoryListingCache.cs:37/118/123/155/204` + `244-246`（UNC `\\` 不缓存）；`Services/ShellViewQuery.cs:114-174/118-160`（单选文件夹 `AllFolders=true`）；`Controllers/FileCommandCoordinator.cs:65/87-92/665/668-685/700/724/742-784/786-830`；`Services/FolderViewMemory.cs:48`
- XAML：`MainWindow.xaml:8/148-149/181/200-201/266/311-312/586-593/765/892-893/920/928-929/1300/1317/1517`；`SettingsWindow.xaml:232-234/365/398/414/430/442-446/458-462/469/494/969-975`；`QuickLookWindow.xaml:7-8/13`、`.xaml.cs:41`；`DropPointWindow.cs:65/486-497`
- 其他：`AppStorage.cs` 默认值 `134/136/138/140/151/159/161/168/188/225/228/271`、`975/987/1103`；`Models/ExtensionsRegistry.cs` 7 个 `Register` 在 `72/84/96/108/120/128/135`；`publish.ps1:83-111`（单文件参数 86-89、100-103；安装版块 49-82）；`CHANGELOG.md:206`；`Services/UpdateService.cs:52/55-58/66/220/229`；`App/IdleMemoryTrimmer.cs:19/127-130`；`App/Import360.cs:25/29/77`；`App/GlobalHotKey.cs:40`；`Views/QuickLookWindow.xaml.cs:41`
- 结论性论断：全仓无 `FileSystemWatcher`；无缩略图缓存；`ApplyBackendChrome` 只按探测结果切 UI、无用户可选后端；`DirectoryListingCache` 仅地址补全/bench 使用；`SettingsWindow.xaml.cs:716-800` `Ok_Click`、`:620` 只处理界面勾选；审计文档基线 919.3 ms / 1510.5 ms 与 1170.5 ms 数值本身属实（口径见 P2-7）

### 三、非阻塞问题（P2，建议顺手改，不影响 PASS）

1. **1.2 行号归属（38 行）**：`publish.ps1:102` 与 `88` 都在便携发布块 `83-111` 内，不是安装版块；安装版块（`49-82`）的 `PublishReadyToRun=true` 在 `60` 和 `72`。括号「（`102` 行也有 `PublishReadyToRun=true`）」建议改为「安装版 60/72 行、便携版 88/102 行均开启」。
2. **Everything 探测项命名不统一、一处方向写反（190 行 vs 33 行 / 第 12 项）**：1.1 与表中叫 `DeferEverythingProbe`（推迟探测），4.2 叫 `DisableEverythingProbe` 且写「不探测 Everything，也就不会进『不依赖 Everything』的路径」——不探测只会落入本地兜底（即不依赖 Everything 的路径）。建议统一为 `DeferEverythingProbe`，改为「推迟到打开搜索面板/聚焦搜索框再探测；探测完成前首搜会走本地兜底」。
3. **1.6 行号表述（79 行）**：`NavigationComplete` 里去边框的**调用**在 `388`，`1383` 是 `RemoveShellHostBorder` 的**定义**；建议写「`388` 去边框（定义在 `1383`）」或直接标 `388`。
4. **第 20 行占位与正文候选（379-381 行）**：表题是 20 项，但第 20 行是「（已删除）固定主题」，实际可执行 19 项；建议把该行移到 381 行移除清单，或注明「第 20 行为归档」。另外 1.1 的 `StartupMinimal`、3.3 的 `QuickLookMaxDecodePixels`、8.8 的 `LogLevel`、2.3 的 `MaxThumbnailSize` 等正文候选既不在表内也不在 381 行清单，建议在 381 行补一句「正文其他候选不进预设」。
5. **第 3 项与第 18 项、第 6 项与第 9 项、第 10 项与第 11 项**：预设第 3 项写 `AutoFolderSize=false` 后第 18 项 `FolderSizeConcurrency` 不再有作用（表中已标「仅保留自动统计时」，不算矛盾）；建议 383 行补「写入第 3 项时跳过第 18 项」。第 6 项已从 `ViewWheelLadder` 移除 Thumbnail 档，第 9 项仍能阻止滚轮在所有档位间切换，二者互补、收益部分重叠但不重复；第 10 项（动画/阴影）与第 11 项（分层窗口改不透明）机制不同，不重复；未发现硬性互斥。
6. **`ShowBookmarkBar` 的预设生效路径（386-387 行）**：`ShowDetailsPane`/`ShowNativeSidebar`/`ShowPreviewPane`/`ShowNativeCommandBar` 在 `OpenSettings` 返回后确有即时应用（`MainWindow.xaml.cs:816-846`），但 `ShowBookmarkBar` 只在 `ApplyAppearanceSettings`（`:585`）里应用到界面；`OpenSettings` 在 `:782` 快照了 `bookmarkBar` 却没使用（既有代码遗漏）。第 15 项进预设后，建议预设写入时直接调 `BookmarkController.ApplyBookmarkBarVisibility`，或在 386 行注明它需重启/下次应用外观才生效。
7. **附 B 基线口径（405 行）**：「第 2 次修复后约 1170.5 ms」不准确：`docs/2026-11-29-performance-a11y-audit.md:54-64` 里 1170.5 ms 是第 1 轮修复后 5 次冷启动采样的**中位数**（run 2 恰好也是 1170.5），不是「第 2 次修复后」。建议改为「第 1 轮修复后中位数约 1170.5 ms」。同时更正本复核文件第 1 轮第四节里「第 1 轮修复后中位数 1170.5 ms」的同一处笔误。

### 四、复核命令与未验证项（第 2 轮）

- `git log --oneline -1` → `86ccafb refactor: rewrite breadcrumb collapse as independent implementation`；`git status --short` → 仅 `?? .alma/`、`?? docs/low-end-pc-optimization.md`、`?? docs/low-end-pc-review-r1.md`；两份 docs 中均无未替换的模板占位符字面量（占位符只是工具显示层的脱敏）
- Python 行号校验脚本（临时目录 `C:/Users/11713/AppData/Local/Temp/ft-r2/`）：逐行打印/匹配上表列出的全部行号；解析第 9 节表格得到 20 行、其中 15 行「进预设=是」
- Python 全仓 `.cs/.xaml` 扫描（排除 `bin/obj/tests/docs`）：主题监听 1 处（`App/ThemeManager.cs:186`）；`ThemeManager.Apply(` 仅 `MainWindow.xaml.cs:592`、`SettingsWindow.xaml.cs:793`（另有 `ThemeManager.cs:125` 的 WPF-UI `ApplicationThemeManager.Apply`）；`FileSystemWatcher` 0 处
- 未验证 / 风险：未构建、未运行、未在低端机测量；内存与耗时数字仍来自源码注释与既有审计记录；原生 `ExplorerBrowser` 内部行为无法在仓库内验证。本次只追加本复核文件，未改动 `docs/low-end-pc-optimization.md` 与任何源码。
