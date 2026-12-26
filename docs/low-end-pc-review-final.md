# 低端电脑优化 · 第 3 轮最终签收复核

> 复核对象：`D:\Projects\FileTabs` 的 `master` 分支，最新提交 `e74590d`（源码提交 `aca0220`）。
> 方式：只读抽查 + 在 master 实际构建与全量测试。复核日期：2026-12-26。
> 结论：**SIGN-OFF**（通过签收；仅有一处非功能性文档数字偏差，见「偏差与备注」）。

## 1. 仓库状态

- `git log --oneline -5`：
  - `e74590d docs: record final merge summary for low-end PC optimization`
  - `aca0220 fix: replace invalid settings nav icon and fix r2 review findings`
  - `3fcc200 feat: add low-end PC performance settings and preset`
  - `86ccafb refactor: rewrite breadcrumb collapse as independent implementation`
  - `d4e6733 docs: update README download links to v1.7.7`
- `git status --short`：仅 `?? .alma/`（未跟踪的协作目录），无其他未提交改动；分支为 `master`。

## 2. 设置 key 核对（文档顶部摘要、第 11 节 vs 源码）

逐一核对 **19 个 key**（18 个功能项 + 总开关 `PerformanceProfile`）：

- 定义与默认值：`Services/AppStorage.cs:182-230` 的 `AppSettings` 属性与 `Models/PerformanceSettingsLogic.cs:20-24` 常量一致：
  - `ShowDetailsPane=true`、`ShowNativeSidebar=true`、`ShowBookmarkBar=true`、`AutoFolderSize=true`、`MaxLiveViews=8`、`IdleThresholdSeconds=120`、`DisableThumbnailViews=false`、`EnableHoverPrefetch=true`、`EnableAddressSuggestions=true`、`EnableWheelViewSwitch=true`、`DisableEffects=false`、`DisableLayeredPopups=false`、`DeferEverythingProbe=false`、`LocalSearchMaxResults=2000`、`LocalSearchTimeBudgetMs=5000`、`LocalSearchProgressIntervalMs=100`、`ShellThemeOnNavigate=true`、`ShellRedrawMode=RdwUpdateNow`、`PerformanceProfile=Default`。
- 低端档值：`PerformanceSettingsLogic.ApplyLowEndPreset`（`Models/PerformanceSettingsLogic.cs:52-76`）写入值与文档表一致（`ShowDetailsPane=false`、`ShowNativeSidebar=false`、`ShowBookmarkBar=false`、`AutoFolderSize=false`、`MaxLiveViews=3`、`IdleThresholdSeconds=30`、`DisableThumbnailViews=true`、`EnableHoverPrefetch=false`、`EnableAddressSuggestions=false`、`EnableWheelViewSwitch=false`、`DisableEffects=true`、`DisableLayeredPopups=true`、`DeferEverythingProbe=true`、`LocalSearchMaxResults=500`、`LocalSearchTimeBudgetMs=2000`、`LocalSearchProgressIntervalMs=300`、`ShellThemeOnNavigate=false`、`ShellRedrawMode=RdwInvalidate`、`PerformanceProfile=LowEnd`）；`ApplyDefaults`（`:82-103`）恢复默认值且不动其他设置。
- 生效位置抽查（源码定位与文档一致）：
  - `Controls/BrowserTab.cs:345/351/397/1237/1510/1701-1706`（侧栏/详情窗格/第二次主题下发/缩略图收口/滚轮切换）
  - `Controllers/TabStripController.cs:289/629/645/799`（悬停预取、`MaxLiveViews`、`IdleThresholdSeconds`）
  - `Controllers/FileCommandCoordinator.cs:680`（`AutoFolderSize` 关闭时跳过递归统计）
  - `Controllers/AddressOmniboxController.cs:770/842`（地址补全）
  - `Controllers/OmniboxSearchCoordinator.cs:113/148/645/743`（`DeferEverythingProbe`、本地搜索限流 `BuildLocalSearchOptions` / `DescribeLocalSearchLimits`）
  - `App/ThemeManager.cs:238`（`ShellRedrawMode` → `ShouldUseImmediateRedraw`）
  - `Views/MainWindow.xaml.cs:107/147/589/604/785-856/994/1027/1094`、`Views/MainWindow.Performance.cs:37-41/95-128`（启动应用、设置返回后立即生效、取消不生效）
  - `Views/DropPointWindow.cs:489`、`Views/SettingsWindow.xaml.cs:379-395`（`DisableEffects`）
- 入口与界面：`Views/SettingsWindow.xaml:347` 导航项 `NavPerformance`「低端电脑 / 性能」、`:837` `PanelPerformance`、`:843` 恢复默认按钮、`:859` 总开关 `LowEndModeCheckBox`、`:876-1122` 独立控件；持久化/回填/写回在 `Views/SettingsWindow.xaml.cs:226-378`。

## 3. 第 2 轮 P0 与 P2 修正（已在 master@aca0220）

- **P0 图标枚举**：`Views/SettingsWindow.xaml:351` 已为 `Kind="Wrench"`；`Controls/LucideIcon.cs:49` 有 `Wrench` 枚举成员、`:186` 有对应路径。
- **图标守卫测试**：`tests/FileTabs.Tests/SourceGuardTests.cs:92` `EveryLiteralLucideIconKind_IsDeclaredInEnum` 存在，扫描所有 XAML 中 `local:LucideIcon` 的 `Kind` 字面量并校验为 `LucideIconKind` 成员（跳过 `{Binding}`）。
- **P2-1**：`PerformanceSettingsLogic.ResolveSelectedOption` 存在；`SettingsWindow.xaml.cs:302-336` 未保存检测按最近档位索引比较，`:346-371` 写回时保留未改动下拉的原始值。
- **P2-2**：`SettingsWindow.xaml.cs:381-395` 覆盖 7 个下拉框（`ThemeCombo`、`TerminalCombo` + 性能页 5 个）。
- **P2-3**：`Views/MainWindow.xaml.cs:799-802` `ApplyPerformanceSettingsAfterDialog` 仅在 `window.DialogResult == true` 时调用；`Views/MainWindow.Performance.cs:102-105` 补探测仅在 `DeferEverythingProbe` 由 `true` 变 `false` 时触发。
- **P2-4**：`PerformanceSettingsLogic.IsLowEndProfile` 调用 `NormalizeProfile`（`Models/PerformanceSettingsLogic.cs:40-41`）。
- **文档 11.4 节**：`docs/low-end-pc-optimization.md:489-495` 存在并覆盖以上 5 项。

## 4. master 上实际构建与测试

- 构建：`D:/Programs/dotnet/dotnet.exe build FileTabs.csproj -nologo` → **0 个错误，5 个警告**（4 条既有 NU1701 + 1 条既有 CA2014 扫码警告；日志末行「5 个警告 / 0 个错误」）。
- 测试：`D:/Programs/dotnet/dotnet.exe test tests/FileTabs.Tests/FileTabs.Tests.csproj -nologo` → **通过 585、失败 0、跳过 0、总计 585**（`已通过! - 失败: 0，通过: 585，已跳过: 0，总计: 585`）。

## 5. 偏差与备注（非阻塞）

- 文档顶部「最终交付摘要」写构建有「8 条警告」，本次在 master 实测汇总为 **5 条警告**（NU1701 重复计数因构建缓存而不同；均为既有警告，与本次改动无关）。只是数字口径差异，不影响功能与测试结论。
- 文档中 `docs/low-end-pc-optimization.md` 部分引用的是分支提交时行号（如第 11 节 450 行注明），抽查到的关键锚点与 master 一致。

## 6. 未检查 / 未验证

- 未在真实低端机（4–8 GB 内存、机械盘）上做运行时性能复测与 GUI 手动点检；本轮仅做只读源码核对、构建与单元测试。
- 未验证 `views` 之外的设置交互视觉效果（如真实点击下拉框、弹窗动画），仅确认代码路径与测试通过。
- 未 push（按任务范围只读复核，仅新增本复核文档）。
