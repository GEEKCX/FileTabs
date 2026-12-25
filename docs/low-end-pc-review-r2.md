# 第 2 轮只读复核：Charlie 的低端电脑性能设置实现

- 复核对象：分支 `legion/charlie` 提交 `3fcc200`（`feat: add low-end PC performance settings and preset`），worktree `D:\Projects\FileTabs-charlie`；主仓库 `D:\Projects\FileTabs` 未改动
- 复核依据：`docs/low-end-pc-optimization.md` 第 9 节、第 11 节「已实现」、`docs/low-end-pc-review-r1.md`
- 复核方式：只读审 `git show 3fcc200` 与关键源码路径；在 worktree 执行构建与测试；在临时目录用已构建的 `FileTabs.dll` 实际构造 `SettingsWindow` 验证 XAML 运行时解析
- 结论：**FAIL**。存在 **1 项 P0**：设置窗口所有图标中使用了不存在的 `LucideIconKind` 成员 `Zap`，`SettingsWindow` 构造（`InitializeComponent`）即抛 `XamlParseException`，设置对话框无法打开，低端电脑设置页与既有设置全部不可用。除该 P0 外，第 1–15 项设置逻辑、持久化迁移、恢复默认、立即生效路径经逐项核对属实，构建与 584 项测试全部通过。修复 P0 后预计可 PASS。

---

## 一、P0 必改

### P0-1 `Views/SettingsWindow.xaml:351` 的 `LucideIcon Kind="Zap"` 不是合法枚举值，设置窗口无法打开

- 现象：`Controls/LucideIcon.cs:10-51` 的 `LucideIconKind` 枚举只有 39 个成员，**没有 `Zap`**；`GetStrokePathData` / `GetPathData` 也没有对应路径。`SettingsWindow.xaml:351` 新增导航项：
  ```xml
  <local:LucideIcon Kind="Zap" Width="16" Height="16" Margin="0,0,10,0" .../>
  ```
- 证据（已实际复现）：用临时控制台程序（net10.0-windows、STA，引用 `D:\Projects\FileTabs-charlie\bin\Debug\net10.0-windows\FileTabs.dll`）执行 `new FileTabs.SettingsWindow()`：
  ```
  THROWS: System.Windows.Markup.XamlParseException: 在“System.Windows.Baml2006.TypeConverterMarkupExtension”上提供值时引发了异常。行号 351，行位置 0
  INNER: System.FormatException: Zap is not a valid value for LucideIconKind.
  INNER: System.ArgumentException: Requested value 'Zap' was not found.
  ```
  单独用 `XamlReader.Parse("<LucideIcon ... Kind=\"Zap\"/>")` 得到同一 `FormatException`。`dotnet build` 不校验 XAML 枚举值，所以构建能通过；仓库现有测试也不实例化 `SettingsWindow`、不校验 `Kind` 字面量，所以测试能通过。
- 影响：`OpenSettings` → `new SettingsWindow()` 在 `InitializeComponent` 阶段抛异常，整个设置对话框无法打开（不只是低端电脑页）。
- 修复建议（二选一）：
  1. 在 `LucideIconKind` 增加 `Zap` 成员，并在 `GetStrokePathData` 增加 Lucide `zap`（24×24 描边）路径；或
  2. 直接把 `Views/SettingsWindow.xaml:351` 的 `Kind` 改成已存在的图标（如 `Settings`、`Wrench`、`RefreshCw`）。
- 防回归建议：增加一个单元测试，扫描 `Views/*.xaml` 中所有字面量 `Kind="..."` 值必须属于 `LucideIconKind`（绑定表达式如 `{Binding Icon}` 跳过）；条件允许时在 STA 线程构造一次 `SettingsWindow` 做冒烟。当前 `EveryPerformanceSettingIsReadByProductCode` 只做源码字符串存在性检查，覆盖不到这类 XAML 运行时错误。

---

## 二、验证命令与结果

> 环境说明：Git Bash 里 `PATH` 上的 `dotnet` 是只有运行时、无 SDK 的安装（`dotnet --list-sdks` 为空，直接跑 `dotnet build`/`dotnet test` 报 “No .NET SDKs were found”）。本机 SDK 在 `D:\Programs\dotnet`（10.0.402），以下用完整路径执行。

1. 构建：`D:\Programs\dotnet\dotnet.exe build FileTabs.csproj -nologo`（cwd `D:\Projects\FileTabs-charlie`）
   - 结果：`已成功生成`，`EXIT=0`；`0 个错误`，5 个警告（4 个 `NU1701` 还原包警告 + 1 个既有 `Controls/BrowserTab.cs(1689,33) CA2014`，均非本次改动引入）。
2. 测试：`D:\Programs\dotnet\dotnet.exe test tests/FileTabs.Tests/FileTabs.Tests.csproj -nologo`
   - 结果：`已通过! - 失败: 0，通过: 584，已跳过: 0，总计: 584`，`EXIT=0`。与文档第 11.1 节声称的 `584/584` 一致；`PerformanceSettingsTests` 9 项、`AppStorageTests` 新增 2 项均在其中。
3. `SettingsWindow` 构造复现：见上节 P0-1。
4. XAML 图标扫描：Python 解析 `LucideIconKind` 枚举并比对 `Views/*.xaml` 中全部 `Kind="..."` 字面量 → 唯一非法字面量是 `Views\SettingsWindow.xaml:351 Zap`（另 3 处为 `{Binding Icon}`，非字面量）。
5. `git status --short`（worktree）：实现提交后工作区干净；本次复核只新增本文件（未跟踪）。

---

## 三、逐项核对：第 1–15 项设置项（是否被读取生效 / 默认值是否保持现有行为 / 低端预设是否合理）

| # | key | 默认 / 低端预设 | 生效点核对 | 结论 |
|---|---|---|---|---|
| 1 | `ShowDetailsPane` | `true` / `false` | 既有开关，`OpenSettings`（`MainWindow.xaml.cs:843-852`）返回后即时应用；预设只写值 | 有效；默认不变；预设合理 |
| 2 | `ShowNativeSidebar` | `true` / `false` | 既有开关，`MainWindow.xaml.cs:829-835` 即时应用 | 有效；默认不变 |
| 3 | `AutoFolderSize` | `true` / `false` | `FileCommandCoordinator.cs:680-688` `ApplyStatusBarSnapshot`：关闭时 `CancelFolderSizeSummary()` 不再 `BeginFolderSizeSummary`；全仓 `BeginFolderSizeSummary` 仅此一处调用（`:687`）；设置返回后 `MainWindow.Performance.cs:121-125` 调用 `UpdateStatusBar()` 立即取消/重算 | 有效；默认不变（true 时走原分支）；预设合理 |
| 4 | `MaxLiveViews` | `8` / `3` | `TabStripController.cs:629` 经 `ResolveMaxLiveViews`（0/负→8，夹取 1–32）传给 `TabHibernationPolicy.SelectForHibernation` 四参重载；生产代码无其他调用点（两参重载只剩测试用）；`ReevaluateHibernation`（`TabStripController.cs:831`）在设置返回后立即评估 | 有效；默认 8 与原 `TabHibernationPolicy.MaxLiveViews` 一致；3 符合第 9 节「2–3，建议 3」 |
| 5 | `IdleThresholdSeconds` | `120` / `30` | `TabStripController.cs:644-648` 经 `ResolveIdleThresholdSeconds`（夹取 5–3600）传入四参重载 | 有效；默认 120 s 与原 `IdleThreshold = 2 min` 一致；30 s 符合建议 |
| 6 | `DisableThumbnailViews` | `false` / `true` | 中央收口 `Controls/BrowserTab.cs:1233-1241` `SetViewMode` 把 `Thumbnail/ThumbStrip` 改 `Details`；全仓无绕过 `SetViewMode` 直接写 `ViewMode` 的调用点（仅 `:1275` 在 `SetViewMode` 内部）；`MainWindow.xaml.cs:991-996` 菜单兜底、`:1091-1095` `ApplySavedFolderView` 强制 `Details` 且先于文件夹记忆、`SyncViewMenuChecks` 禁用菜单项；`MainWindow.Performance.cs:83-92` 启停菜单项、`:104-119` 切换时刷新已物化标签；`BrowserTab.cs:1701-1707` 滚轮阶梯去掉缩略图档 | 有效；默认 false；预设合理 |
| 7 | `EnableHoverPrefetch` | `true` / `false` | `TabStripController.cs:287` `PrefetchTab` 与 `:796` `TabItem_MouseEnter` 双重门控；`CancelHoverPrefetch()`（`:824`）停 180 ms 计时并清目标；`MainWindow.Performance.cs:101` 调用 | 有效；默认不变 |
| 8 | `EnableAddressSuggestions` | `true` / `false` | `AddressOmniboxController.cs:770-776` `QueueAddressSuggestions` 取消扫描并收起弹窗；两处入口（`:340`、`:742`）都经该方法；`:840-843` `ApplyAddressSuggestionSetting` 关闭时收起已开弹窗（`MainWindow.Performance.cs:100` 调用） | 有效；默认不变 |
| 9 | `EnableWheelViewSwitch` | `true` / `false` | `BrowserTab.cs:1509-1510` 子类化 Ctrl+滚轮入口门控；`:1701` `StepViewByWheel` 再门控；关闭时不吞消息 | 有效；默认不变 |
| 10 | `DisableEffects` | `false` / `true` | `MainWindow.Performance.cs:44-81`：`FavoritesMenuCard`/`FavoritesSubmenuCard` 的 `Effect`、`FavoritesMenuPopup`/`MenuPopup` 的 `PopupAnimation`；`MainWindow.xaml.cs:107` 启动、`MainWindow.xaml.cs:799` → `MainWindow.Performance.cs:98` 设置返回即时应用；`DropPointWindow.cs:489` 跳过 `AnimateCount`；`SettingsWindow.xaml.cs:373-384` 关设置页下拉弹窗动画。已核对默认路径与 XAML 原值一致：`FavoritesMenuShadow` 资源在 `MainWindow.xaml:148`（Window.Resources）；原 XAML 中 `FavoritesMenuPopup`（`:201`）与 `MenuPopup`（`:312`）是 `Fade`（默认路径设为 `Fade`），`FavoritesSubmenuPopup`（`:266`）是 `None` 且不被改动 | 有效；默认路径不改变现有外观 |
| 11 | `DisableLayeredPopups` | `false` / `true` | `MainWindow.Performance.cs:56-80` 覆盖主窗 8 个弹窗（`RenamePopup`、`FavoritesMenuPopup`、`FavoritesSubmenuPopup`、`MenuPopup`、`ExtensionSwitchPopup`、`RecentLocationsPopup`、`SearchHintPopup`、`AddressSuggestPopup`，均在 `MainWindow.xaml` 中存在且原 `AllowsTransparency="True"`）；关闭时卡片圆角/留白从 10→0，恢复时回 10，与原 XAML `Margin="10" CornerRadius="10"` 一致 | 有效；默认路径不变；设置返回时弹窗均已关闭，运行时改 `AllowsTransparency` 无打开中重建风险（未在 GUI 实测，见第五节） |
| 12 | `DeferEverythingProbe` | `false` / `true` | 启动门控 `MainWindow.xaml.cs:147-150`；`FocusSearchBox`（`OmniboxSearchCoordinator.cs:148`）与 `StartSearch`（`:360-363`）触发 `EnsureEverythingProbed`（`:113-118`，含 `_reprobeInFlight`/`_everythingAvailable`/30 s 节流）；`_lastProbeAt` 初值 `long.MinValue / 2`，首次聚焦立即探测；设置里关闭该项后 `MainWindow.Performance.cs:102` 立即补探测。`ProbeEverythingAvailability` 全仓仅这两类调用点，无其他启动期调用 | 有效；默认不变 |
| 13 | `LocalSearchMaxResults` / `LocalSearchTimeBudgetMs` / `LocalSearchProgressIntervalMs` | `2000/5000/100` → `500/2000/300` | `OmniboxSearchCoordinator.cs:645` 经 `PerformanceSettingsLogic.BuildLocalSearchOptions` 传入 `LocalDirectorySearchService.Search`（`:646-650`，`Search` 内部 `:180-183` 使用）；超时提示 `:709` 与 `SetBackend` 提示 `:743-747` 改为动态上限；全仓残留「2,000 / 5 秒」仅在注释里 | 有效；默认值与原 `LocalSearchOptions.Default` 一致；预设合理 |
| 14 | `ShellThemeOnNavigate` / `ShellRedrawMode` | `true` / `RdwUpdateNow` → `false` / `RdwInvalidate` | `BrowserTab.cs:382-397`：首次 `ApplyShellTheme()`（`385`）无条件保留，Background 第二次（`397`）受 `ShellThemeOnNavigate` 门控，`InstallShellSubclassTree()` 仍执行；`App/ThemeManager.cs:237-241` 按 `ShouldUseImmediateRedraw` 追加 `RdwUpdateNow`，默认 `RdwUpdateNow` 时 flags 与改动前完全相同 | 有效；默认行为不变；深色模式约束满足 |
| 15 | `ShowBookmarkBar` | `true` / `false` | 启动 `ApplyAppearanceSettings`（`MainWindow.xaml.cs:585-586`）；设置返回末尾 `DualPaneController.SyncWindowOverrides()`（`MainWindow.xaml.cs:856`）用 `DualPaneOverridesLogic.Resolve` 读 `ShowBookmarkBar` 并设置 `BookmarkBar.Visibility`（单栏按用户值、双栏按 `HideBookmarkBarInDualPane`），第 1 轮 P2-6 指出的「设置返回不生效」已解决 | 有效；默认不变 |

注：`MainWindow.Performance.cs:95-129` `ApplyPerformanceSettingsAfterDialog` 在 `OpenSettings` 中于 `window.DialogResult == true` 判断之外调用（`MainWindow.xaml.cs:799`），但 Cancel 时 `AppSettings.Current` 未变、`performanceBefore` 与之相等，各分支比较结果均为 false，不会误改状态（仅 `ReevaluateHibernation()` 与可能的补探测会空跑一次，见 P2-3）。

---

## 四、持久化 / 迁移 / 恢复默认 / 设置界面核对

- **持久化与迁移**：16 个新属性都在 `AppSettings`（`Services/AppStorage.cs:182-230`），属性初始化器即普通模式默认值；`LoadSettings`（`:889-895`）走 `TryLoadJsonWithBackup<AppSettings>` + source-gen `AppSettingsJsonContext`，旧 `settings.json` 缺字段时反序列化保留初始化值；`SaveSettings`（`:904-920`）序列化整个 `AppSettings`，无白名单丢字段。测试 `PerformanceSettingsMissingFieldsFallBackToDefaults` 用 `{}` 验证缺字段回退；`PerformanceSettingsRoundTripAndRestoreDefaults` 用真实 `SaveSettings`/`LoadSettings` 往返验证 15 项与恢复默认；两项均通过。`ShellRedrawMode`/`PerformanceProfile` 对非法值有 `NormalizeShellRedrawMode`/`IsLowEndProfile` 兜底。
- **默认值**：`PerformanceSettingsLogic.Default*` 与旧常量一致（`MaxLiveViews=8`、`IdleThresholdSeconds=120`、`2000/5000/100`）；`LowEndPresetWritesTheFifteenDocumentedItemsOnly` 逐项核对预设只写第 1–15 项、不动 `AutoCheckUpdates`/`RestoreLastSession`/`Theme`/`PreviewPane`/扩展。预设值与文档第 9 节「低端档建议值」逐项一致（15 项 1:1）。
- **恢复默认**：`ApplyDefaults` 把 15 项 + `PerformanceProfile` 恢复默认，不动其他设置；`PerformanceReset_Click` 用 `new AppSettings()` + `ApplyDefaults` 回填控件；「确定」时 `WritePerformanceSettings` 写回并随既有 `SaveSettings` 落盘。
- **总开关套用/撤销**：`LowEndMode_Changed` 用 `new AppSettings()` 副本套 `ApplyLowEndPreset`/`ApplyDefaults` 后 `BindPerformanceControls` 回填界面，`_suppressPerformanceSettings` 防重入；取消对话框不落盘；同时联动「外观」页的 `ShowDetailsPaneCheckBox`/`ShowNativeSidebarCheckBox`/`ShowBookmarkBarCheckBox`，`Ok_Click` 的既有代码行（`:937-939`）会写回这三项。`HasUnsavedChanges` 已覆盖这三项既有检查（`:177-179`）+ 新增 `HasPerformanceUnsavedChanges()`。
- **控件绑定**：`NavPerformance` 的 `PanelPerformance` 可见性绑定与现有 9 个面板同一写法（`ElementName=NavPerformance` + `BoolToVis`，`Nav_Checked` 只负责滚动到顶）；新增 XAML 引用的 `SettingsNavItem`/`SettingsButton`/`SettingsRow`/`SettingsRowTitle`/`SettingsRowHint`/`SettingsComboBox`/`BoolToVis` 均在 `SettingsWindow.xaml` 自身资源中存在；5 个下拉框的 `ComboBoxItem Tag` 顺序与 `PerformanceSettingsLogic.*Options` 一一对应（2/3/4/6/8、30/60/120、500/1000/2000、2000/3000/5000、100/200/300）；`SettingsComboBox` 模板内有 `PART_Popup`，`ApplySettingsPopupEffects` 的 `FindName` 能命中。**唯一阻断项就是 P0-1 的 `Zap` 图标。**

---

## 五、非阻塞问题（P2，建议顺手修）

1. **手改数值超出下拉档位时误报「未保存更改」并静默改值**：`BindPerformanceControls` 用 `ClosestOptionIndex` 把 `MaxLiveViews=5` 之类值显示成最近档（4），`HasPerformanceUnsavedChanges`（`SettingsWindow.xaml.cs:315-339`）拿选中档与原始解析值比较 → 一打开就判定有未保存更改，点「确定」还会把 5 改写成 4。正常通过界面/预设写入的值都在档位内，不触发；可在绑定或比较时统一用 `ClosestOptionIndex` 对应值，或把非档位值当作未改动。
2. **`DisableEffects` 未覆盖新增的 5 个下拉框**：`ApplySettingsPopupEffects`（`SettingsWindow.xaml.cs:373-384`）只处理 `ThemeCombo`、`TerminalCombo`，性能页的 5 个 `SettingsComboBox` 仍保留模板里的 `PopupAnimation="Fade"`，低端模式下设置页里仍播动画（纯观感，不影响功能）。
3. **取消设置也会空跑 `ApplyPerformanceSettingsAfterDialog`**：`MainWindow.xaml.cs:799` 在 `DialogResult == true` 之外调用，Cancel 时虽不会改设置，但 `ReevaluateHibernation()` 每关一次设置页都会执行一次；若用户保持默认 `DeferEverythingProbe=false` 且距上次探测 ≥30 s，还会补发一次 Everything 探测。无害，但严格说「取消无副作用」不成立，可把调用放进 `DialogResult == true` 分支（或至少 `EnsureEverythingProbed` 仅在值由 true→false 时调用）。
4. **`NormalizeProfile` 在产线代码无调用方**（仅测试使用）；`PerformanceSettingsLogic.cs:43-46` 可保留也可删，属于死辅助函数。
5. **接入守卫测试偏弱**：`EveryPerformanceSettingIsReadByProductCode` 只检查源码里出现某个字符串（注释里出现也能通过），且没有覆盖 `PerformanceProfile`、`ShowDetailsPane`、`ShowNativeSidebar`、`ShowBookmarkBar` 与 XAML 运行时解析。本次 P0 正是被这种空档放过的；建议至少补一条「XAML 中 `LucideIcon Kind` 字面量必须在枚举内」的测试。
6. **`BuildWheelViewLadder` 每次滚轮事件分配数组**：`BrowserTab.cs:1703-1704` 关闭缩略图时用 LINQ 生成 4 项数组；低端预设下滚轮切视图本身是关的，影响可忽略，仅记录。

---

## 六、未验证 / 风险

- 没有在真实低端机（4–8 GB / 机械盘）上测冷启动、内存与 I/O；所有收益仍为文档推算与源码分析。
- 没有手动启动 GUI 点击设置面板逐项验证；本次唯一实际运行到的界面代码是用临时控制台构造 `SettingsWindow`（停在 P0-1 的 XAML 解析异常，未执行到后续控件布局与事件）。修复 P0 后建议补一次真实打开设置页、切换总开关/恢复默认/确定并重启的冒烟。
- 未实测运行时切换 `Popup.AllowsTransparency` 的表现（理论上主窗 8 个弹窗在设置返回时均处于关闭状态，可在下次打开时按新值创建）。
- 本次复核未改动任何产品代码/测试/docs；只在 worktree `docs/` 下新增本复核文件（未提交），主仓库 `D:\Projects\FileTabs` 未改动。
