# Files-max 调研报告复核（Golf）

> 复核对象：`../FileTabs-Charlie/docs/files-max-recon.md`（分支 `legion/charlie`，提交 `cf7bab8`；第二轮定稿 `f56c5f3`；最终定稿 `146c060`）
> 复核基准：Files-max 浅克隆 `33769d13c5bfdcd36840f25b3a7d72b54caa0f36`（与报告声明一致）；FileTabs `master` `cdb5f4b`（报告称行号基于 `aca0220`，已核对 `aca0220..master` 仅改 CHANGELOG / README / 版本号 / SettingsWindow.xaml / docs，引用的源文件一致）
> 方法：只读核对源码与行号，不构建、不运行；元数据用 `gh api` 复核（2026-12-26）。

## 终审（对 `146c060`）

**签收: PASS**

上轮 4 条必须改 + 4 条建议改已全部落实；第二轮发现的唯一剩余问题（第 127 行调用点清单漏掉 `:2238`）已由 `146c060` 修正，复核 diff 仅改该行，改后表述与源码一致。

### 上轮问题逐条复核

| 编号 | 状态 | 复核证据 |
| --- | --- | --- |
| M1 跳过此版本 | 已改 | 第 163、258 行已改为「支持强制更新、不支持跳过此版本」；`FilesMaxUpdateService.cs:89-94`（`IsForceUpdate` 属性）、`:155-156`（`DownloadMandatoryUpdatesAsync` 仅 `IsForceUpdate && IsUpdateAvailable` 时下载）、`:207`（`CloseButtonText = IsForceUpdate ? null : "稍后再说"`）、`:319`（`IsForceUpdate = result.ForceUpdate`）与源码一致；全仓 grep `跳过` / `skip.*version` 仅命中压缩跳过文案与 `ShouldSkipAutomaticCheck`（检查间隔节流，非跳过版本）。FileTabs 侧 `Services/UpdateService.cs:252`、`Services/AppStorage.cs:157` 引用正确。 |
| M2 网络信号量 | 已改 | 第 127、210 行已写明网络项在 `ShellViewModel.cs:1858-1891` 入口处理并于 `:1890` 返回，`networkThumbnailSemaphore` 定义于 `:1849`，`WaitAsync/Release` 位于 `:1950-1965`、`:1993-2007`，对网络项不可达。核对源码：`if (isItemNetwork)` 在 1858 行，1890 行 `return`，1950/1993 两个分支确在早退之后；4 个调用点（2101/2238/2476/4502）的 `isItemNetwork` 归属已按 `146c060` 修正。核心结论成立。 |
| M3 C++ 工程数 | 已改 | `Files.slnx:36-44` 实际 5 个 `.vcxproj`（Launcher、OpenDialog、OpenDialog.Win32、SaveDialog、SaveDialog.Win32）；第 15 行「5 个 C++ 工程文件」、第 68 行「共 5 个 `.vcxproj`」均与源码一致。 |
| M4 NSIS x64 行号 | 已改 | `installer/FilesMax.nsi:80-84` 为 `.onInit` 内 `${IfNot} ${RunningX64}` → 弹窗 → `Abort`；第 16 行已改到 80-84。 |
| m1 测试路径 | 已改 | 第 196 行已改为 `tests/FileTabs.Tests/BackgroundIoAndTrimmerTests.cs`，文件存在。 |
| m2 文件名 | 已改 | 第 236 行已改为 `ShellPanesPage.xaml.cs:516-517`，源码 516-517 行正是 `ArrangePanes` 内「keep surviving PaneTabHost instances continuously attached to RootGrid」两行注释。 |
| m3 README/宿主出处 | 已改 | 第 174、276 行已改为 `README.md:24,169`、`Controls/BrowserTab.cs:16-20,26-27`；核对 `README.md:24` 为原生 `IExplorerBrowser` 句、`:169` 为「WPF + WinForms（宿主 `IExplorerBrowser`）」，`BrowserTab.cs:16-20` 为类注释（每个标签一个 `ExplorerBrowser` 实例）、`:26-27` 为 `Browser`/`Host` 属性。 |
| m4 TabBar 行号 | 已改 | 第 45、80 行已改为 `TabBar.xaml:310-405`（菜单 `MenuFlyout` 328-403）、`TabBar.xaml.cs:470-563`；核对 310-405 覆盖 `TitleBarMenuButton` 整个按钮，328-403 为 `MenuFlyout` 起止，470-563 覆盖 `TitleBarMenuButton_Loaded`、`TitleBarMenuFlyout_Opening`、`ApplyPaneLayout`、五个布局处理函数与 `TitleBarNewTab_Click`/`TitleBarSettings_Click`/`TitleBarAbout_Click`/`TitleBarExit_Click`。 |

### Charlie 与建议不同的写法判定

- `ShellPanesPage.xaml.cs:516-517`：**正确**。515 行是 `_ShellPaneArrangement = arrangement;` 赋值，516-517 正是两行注释本体，比建议的 515-517 更精确。
- `TabBar.xaml:310-405`（菜单 328-403）：**正确**。310 行 `<Button x:Name="TitleBarMenuButton"`，405 行 `</Button>`；328 行 `<MenuFlyout`，403 行 `</MenuFlyout>`。
- `TabBar.xaml.cs:470-563`：**正确**。470 行 `TitleBarMenuButton_Loaded` 起，563 行类结束，覆盖菜单加载、打开同步、布局切换与新建/设置/关于/退出全部处理函数；466 行属于上一个方法 `DragAreaRectangle_Loaded`，从 470 起更干净。

### 上轮剩余问题（已在 `146c060` 修复）

- **位置**：报告第 127 行（第 4 节第 7 条）。
- **原问题**：原表述「其余调用点（2101、2476、4502）不传 `isItemNetwork`（默认 `false`）」漏掉了 `:2238`。`LoadThumbnailAsync` 的全部调用点是 `:2101`（方法内定时重试递归）、`:2238`、`:2476`、`:4502`；其中 `:2238` 位于 `LoadExtendedItemPropertiesAsync`（`ShellViewModel.cs:2191` 起，被 `DetailsLayoutPage.xaml.cs:755`、`GridLayoutPage.xaml.cs:755` 等主列表加载路径调用），写法是 `LoadThumbnailAsync(item, token, isItemNetwork: isItemNetwork)`，明确传入 `isItemNetwork`（`:2234` 由 `DriveHelpers.IsNetworkStorageItemAsync` 计算）。
- **影响**：不影响「信号量对网络项不可达」的结论——`:2238` 的网络项同样在 `:1890` 早退。
- **修复内容**：`146c060` 将该句改为「其余调用点中 :2101（方法内定时重试）、:2476、:4502 不传 `isItemNetwork`（默认 `false`）；:2238（`LoadExtendedItemPropertiesAsync` 主加载路径，2234 行计算 `isItemNetwork` 后显式传入）传入了 `isItemNetwork`，但同样在 1890 行早退，因此都不走该信号量」。复核 `git show 146c060`：仅此一行改动（1 file changed, 1 insertion, 1 deletion），与源码一致，剩余问题关闭。
- **备注**：上轮复核我写的「另两处调用（2476、4502）」同样漏了 2101 与 2238，本轮已用全仓 grep 核实全部 4 个调用点。

### 其他核对

- 对 `cf7bab8..f56c5f3` 的 diff 逐行复核：其余改动（第 15/16/45/68/80/83/174/196/210/236/258/276 行）均已核对，未发现其他新引入的错误。
- 对 `f56c5f3..146c060` 复核：`git show --stat 146c060` = 1 file changed, 1 insertion, 1 deletion，仅改第 127 行调用点清单；新表述与 `ShellViewModel.cs` 的 4 个调用点一致。
- 第 127 行「大图标视图且开启缩略图时仅对图片文件取 `ReturnOnlyIfCached`」：`returnIconOnly = ShowThumbnails == false || thumbnailSize < 48`（`ShellViewModel.cs:1855`），`LayoutSizeKindHelper.GetIconSize` 中 CardsView（64/80/96）、GridView（96/128）与默认 256 才 ≥48，描述成立。

---

## 首轮结论：FAIL

报告主体扎实：引用文件全部存在，行号范围绝大多数准确，核心机制描述与源码一致，FileTabs 现状判断经本仓代码核对基本成立。但存在 **4 处必须改**（1 处把 FileTabs 的功能误写成 Files-max 有、1 处把不可达代码当成生效机制、1 处工程数量对不上、1 处行号指向错误位置）和 **4 处建议改**（路径/出处/行号范围不精确）。修正后可通过。

---

## 必须改（4 项）

### M1. Files-max 没有「跳过此版本」更新功能

- **原文**（第 163 行，第 4 节第 16 条）：
  > 支持强制更新与「跳过此版本」（`FilesMaxUpdateService.cs:89-93,156,207`）。
- **原文**（第 258 行，P2-11）：
  > 检查间隔与上次检查时间持久化、支持强制更新与跳过版本、私有接口/更新日志走 `UseProxy=false` 直连客户端（`FilesMaxUpdateService.cs:19-32,89-93,300-306,382`）。
- **问题**：`FilesMaxUpdateService.cs` 没有「跳过此版本」的实现，全仓（`src/` 的 `.cs`/`.xaml`/`.resw`）搜索 `跳过` / `skip.*version` 均无对应逻辑。第 207 行实际是 `CloseButtonText = IsForceUpdate ? null : "稍后再说"`——只隐藏/显示关闭按钮，不记录被跳过的版本，下次检查仍会提示。「跳过此版本」是 FileTabs 自己的功能（`Services/UpdateService.cs:252` 的 `UpdateCheckOutcome.Skipped`、`Services/AppStorage.cs:157` 的 `SkippedUpdateVersion`），疑为混入。
- **正确说法**：Files-max 更新服务支持「强制更新」（`IsForceUpdate` 为 true 时隐藏「稍后再说」按钮，`FilesMaxUpdateService.cs:89-93,156,207`）；**不支持**「跳过此版本」。P2-11 中删去「跳过版本」，只保留「检查节流持久化 + 强制更新 + 特定通道直连」。

### M2. 网络项并不经过 `networkThumbnailSemaphore(4,4)`

- **原文**（第 127 行，第 4 节第 7 条）：
  > 网络项缩略图/图标走 `SemaphoreSlim(4,4)`（`ShellViewModel.cs:1849-2006`）
- **原文**（第 210 行，P0-5）：
  > 网络缩略图并发限 4（`ShellViewModel.cs:1849-2006`）
- **问题**：`LoadThumbnailAsync` 在 `isItemNetwork == true` 时于 `ShellViewModel.cs:1858-1891` 直接赋内置 SVG 通用图标（大图标视图下只额外取系统已缓存的图片缩略图）后 `return`（第 1890 行）。`networkThumbnailSemaphore` 定义在第 1849 行，仅在 1952、1995 行两个 `if (isItemNetwork)` 分支里 `WaitAsync/Release`，但这两个分支位于早退之后，**对网络项不可达**；另两处调用 `LoadThumbnailAsync`（第 2476、4502 行）不传 `isItemNetwork`，默认 `false`，同样不走信号量。因此该信号量实际不会限制任何网络项。
- **正确说法**：网络项在 `LoadThumbnailAsync` 入口直接使用内置通用图标并返回，不做逐项 Shell 图标/缩略图请求（大图标视图下仅取已缓存图片缩略图）；`ShellViewModel.cs:1849` 定义了 `networkThumbnailSemaphore(4,4)`，但网络项在 1890 行提前返回，相关 `if (isItemNetwork)` 分支不可达，当前不构成生效的并发限制。若报告仍想引用「并发限 4」，必须注明「代码存在但当前不可达」。

### M3. C++ 工程数量与解决方案文件不符

- **原文**（第 15 行，项目速览表「技术栈」）：
  > 解决方案含主 App、Storage/Shared/SourceGenerators/Controls/App.Server/BackgroundTasks 与 4 个 C++ 工程（Launcher、OpenDialog、SaveDialog）
- **问题**：`Files.slnx:36-44` 实际列出 **5 个** `.vcxproj`：`Files.App.Launcher.vcxproj`、`Files.App.OpenDialog.vcxproj`、`Files.App.OpenDialog.Win32.vcxproj`、`Files.App.SaveDialog.vcxproj`、`Files.App.SaveDialog.Win32.vcxproj`。括号里只列了 3 个名字，「4 个」既不是工程文件数（5）也不是目录/分组数（3）。
- **正确说法**：`… 与 5 个 C++ 工程文件（Launcher、OpenDialog 与 OpenDialog.Win32、SaveDialog 与 SaveDialog.Win32）`，或 `… 与 3 组 C++ 工程（Launcher、OpenDialog、SaveDialog）`。

### M4. NSIS 安装脚本 x64 检查行号错误

- **原文**（第 16 行，项目速览表「平台」）：
  > 安装脚本要求 x64 …… `installer/FilesMax.nsi:37-39`
- **问题**：`installer/FilesMax.nsi:37-39` 是 `InstallDir "$PROGRAMFILES64\Files Max"`、`InstallDirRegKey HKLM "${UNINSTALL_REG_KEY}" "InstallLocation"`、`RequestExecutionLevel admin`，与 x64 检查无关。真正的 x64 检查在 `.onInit` 内：`installer/FilesMax.nsi:80-84`（第 81 行 `${IfNot} ${RunningX64}`，失败则弹「仅支持 64 位 Windows 10 / Windows 11 系统」并 `Abort`）。
- **正确说法**：行号改为 `installer/FilesMax.nsi:80-84`（或精确到 `:81`）。

---

## 建议改（4 项，非阻断）

### m1. FileTabs 测试文件路径缺子目录

- **原文**（第 196 行，P0-3）：
  > 沿用现有可注入时钟的测试方式（`tests/BackgroundIoAndTrimmerTests.cs`）。
- **问题**：实际路径为 `tests/FileTabs.Tests/BackgroundIoAndTrimmerTests.cs`（仓库根下 `tests/` 只有 `FileTabs.Tests/` 一个子目录）。
- **正确说法**：`tests/FileTabs.Tests/BackgroundIoAndTrimmerTests.cs`。

### m2. 文件名少了 `.xaml`

- **原文**（第 236 行，P2-8）：
  > 重排只改容器/行列定义、不重建 `BrowserTab` 宿主（参考 `ShellPanesPage.cs:516-518`）
- **问题**：仓库中没有 `ShellPanesPage.cs`，该注释位于 `src/Files.App/Views/ShellPanesPage.xaml.cs:515-517`（`ArrangePanes` 内「keep surviving PaneTabHost instances continuously attached to RootGrid」注释）。
- **正确说法**：`ShellPanesPage.xaml.cs:515-517`。

### m3. README:24 未提 WPF

- **原文**（第 174 行，第 5 节引言）：
  > FileTabs 现状依据：`README.md:24`（WPF 宿主原生 `IExplorerBrowser`）……
- **问题**：`README.md:24` 原文只写「直接承载 Windows 原生的 `IExplorerBrowser` Shell 视图」，没有出现 WPF；WPF + WinForms 宿主 `IExplorerBrowser` 的表述在 `README.md:169`（技术栈）和 `Controls/BrowserTab.cs:14-21`（`ExplorerBrowser` + `WindowsFormsHost`）。
- **正确说法**：依据改为 `README.md:24,169`、`Controls/BrowserTab.cs:14-21`。

### m4. 标题栏菜单行号范围截断

- **原文**（第 44 行，第 2 节第 9 条）：
  > 标题栏菜单（窗格布局/新建标签/新建窗口/设置/关于/退出）……出处：`src/Files.App/UserControls/TabBar/TabBar.xaml:311-375`
- **原文**（第 80 行，第 3.2 节）：
  > 顶层标签栏/标题栏菜单 | 窗格布局切换（1/2 纵/2 横/3/4 宫格）、新建标签/窗口/设置/关于/退出……`src/Files.App/UserControls/TabBar/TabBar.xaml:311-375`、`src/Files.App/UserControls/TabBar/TabBar.xaml.cs:466-542`
- **问题**：`TabBar.xaml:311-375` 只覆盖到「新建窗口」；「设置」（380-387）、「关于 Files Max」（388-394）、「退出」（396-402）在其后，菜单整体到 404 行结束。`TabBar.xaml.cs:466-542` 也只到布局切换处理；`TitleBarNewTab_Click` / `TitleBarSettings_Click` / `TitleBarAbout_Click` / `TitleBarExit_Click` 在 544-563 行。
- **正确说法**：`TabBar.xaml:313-404`、`TabBar.xaml.cs:466-563`（或按条目分段引用）。

---

## 已核对通过的关键内容（抽样，供参考）

### Files-max 元数据（`gh api`，2026-12-26）

- `created_at=2026-12-24T01:25:40Z`、`pushed_at=2026-12-24T16:03:23Z`、`size=292612`、`stargazers_count=36`、`forks_count=2`、`open_issues_count=0`、`license=MIT`、`default_branch=main`，均与报告一致。
- `commits` 分页总计 7501 条；作者名 `applek`（GitHub 登录 `ghpym`）的提交 49 条，最早 `330fa633`（`Add up to 4-pane grid with independent per-pane tabs`，2026-12-22T07:29:51Z），最新 `33769d13`（2026-12-24T16:03:59Z = 北京时间 2026-12-25 00:03:59），与报告一致。
- `releases` = 0、`tags` = 0；仓库为 `files-community/Files` 的 fork。
- 引用提交存在且内容吻合：`c57e74d3`（新增 `ElevatedWindowDropTarget.cs` 228 行）、`d5539f5d`（`ShellDataObject.cs`）、`dc55f988`（网络枚举优化）、`88cf23f0`（`Program.cs` + `ServerHost.cs` 退出崩溃）、`697111d2`（`Program.cs` + `NavigationHelpers.cs` 多窗口）。

### Files-max 源码与行号

- 引用的 223 处 Files-max 文件/行号全部可解析；唯一「未命中」的是运行时/生成文件名（`ExecutablePath.txt`、`local-hook.local.ps1`、`NativeMethods.txt` 基名多义），代码中均有对应引用；`local-hook.local.ps1` 确实被 `.gitignore:12`（`*.local.ps1`）忽略。
- 多窗格与序列化：`ShellPanesPage.xaml.cs:26-42`（「holds 1 to 4 independent tabbed panes」、`MaxPanes = 4`）、`ArrangePanes` 511-595 与保留宿主注释 515-517、`OnNavigatedTo` 840-918、`BuildCurrentTabBarItemParameter` 920-953、`PaneNavigationArguments.cs:6-27`、`AppJsonSerializerContext.cs:6-8`、`PaneTabHost.xaml.cs:54-160`、`TabBar.xaml` 菜单 329-375 与 `TabBar.xaml.cs` 布局处理 507-542。
- 快照缓存与 SWR：`DirectorySnapshotCache.cs`（20 目录 / 12000 项、选项不匹配即丢弃、FNV-1a + XOR/sum 双哈希、本地批量 / 网络 `FindFirstFileEx(FIND_FIRST_EX_LARGE_FETCH)`）、`ShellViewModel.cs:1038,1058,2845-2867,2870-2893,2923-2942`。
- 目录枚举：`FastDirectoryEnumerator.cs:24-129`（`IsEligibleLocalPath` 32-38、64KB 批量、`ArrayPool`）、`Win32StorageEnumerator.cs:70-72,87-92,132-156,360`。
- 滚动位置：`BaseShellPage.cs:511-531,783-815`（`_savedScrollPositions` 256 条上限、恢复后跳过上级选中）、`DetailsLayoutPage.xaml.cs:184-244,326-345`、`GridLayoutPage.xaml.cs:257-315`。
- 就地导航与延迟 chrome：`BaseLayoutPage.cs:558-624`、`ModernShellPage.xaml.cs:106-140`。
- 图标：`GenericFileIconProvider.cs`（24 类分类数组、`MaxCachedPathIcons = 1024`、`ShouldUseGenericIconDirectly` 保留 exe/快捷方式/自定义图标/缩略图走 Shell）、`IconCacheService.cs:14-77`（`BitmapImage` 限 UI 线程 52-54）。
- 内存回收：`AppMemoryHelper.cs:8-99`（2s 静默、6s 间隔、最多 4 轮、<64MB 提前结束、`K32EmptyWorkingSet`）；触发点 `ShellViewModel.cs:1166-1167`、`BaseTabBar.cs:171`。
- 崩溃与退出：`AppLifecycleHelper.cs:413-475`（16 槽、跳过 `OperationCanceledException`、COM/SEH 抓栈）、`:515`、`:552-610`（`LastCrashedTabList` 防循环）；`Program.cs:160-193`（`SafeDispatcherQueueSynchronizationContext`）；`ServerHost.cs:53-73`（`Wait(2s)`）。
- 网络与布局：`DriveHelpers.cs:98-99,123,155`（30s）、`StorageNetworkService.cs:173-174,212`（5 分钟）、`LayoutPreferencesManager.cs:23-24,310,609,633`（2048 项、网络跳过 FRN/CreateFileW）；`ShellViewModel.cs:2021` 跳过网络 overlay 探测、`:2247-2252` 跳过 SMB 逐项 WinRT/FRN/ADS 往返。
- 更新服务：节流键 18-19、`DirectHttpClient` 23-30、`PublicHttpClient` 32,105-110、强制更新 89-93,156,207、`UseProxy=false` 直连调用 228/382、GitHub API 406-430；**唯一错误是 M1 的「跳过此版本」**。
- 打包：`Files.App.csproj:60-67`（`UnpackagedBuild`）、`226-263`（`FilterUnpackagedPublishFiles`）、`build-standalone.ps1`（106 行）、`build-installer.ps1`（143 行；钩子 18/67-68/111-112、卸载清单 73-88、SHA256 139-142）、`installer/FilesMax.nsi`（173 行；`generated-uninstall.nsh` 160）、`FilesLauncher.cpp:624-690`（`ExecutablePath.txt` → 注册表 → MSIX 别名）。
- `AGENTS.md:12,24-29,31-36,46-60,92` 与报告引用一致；`tests/` 下 22 个 `.cs` 文件；无 `docs/` 目录；`CLAUDE.md -> AGENTS.md` 符号链接。

### FileTabs 现状描述（对 `D:/Projects/FileTabs` master 核对）

- `README.md:24`（`IExplorerBrowser`）、`:59`（每标签保存滚动位置）、`:60`（双栏）、`:68` 起「扩展开关中心（默认全关，按需开启）」小节、`:82`（SHA-256）、`:104-112`（下载与校验）、`:169`（WPF + Lucide）均与引用一致。
- `Controls/BrowserTab.cs:14-21`（同一 Grid 叠放、切 Visibility 保留视图状态/滚动位置/历史）；`Models/TabHibernationPolicy.cs:6-8,12-17`（休眠丢滚动位置/选择/历史，重建成本说明）；`Services/AppStorage.cs:22-45,327-342,1097`（会话字段、双栏设置、`LogCrash`）。
- 全仓搜索 `VerticalOffset`/`ScrollPosition` 仅命中 `Controllers/FavoritesMenuController.cs:242` 与 `Models/FavoriteMenuLogic.cs:221`（收藏子菜单弹出偏移），报告「无按目录滚动保存」成立。
- `App/IdleMemoryTrimmer.cs:7-20`（隐藏 60 秒才瘦身）、`Views/MainWindow.xaml.cs:154` 唯一实例化点，报告「仅托盘 60 秒触发」成立。
- `App/App.xaml.cs:150-180,349-402,412-434`：`DispatcherUnhandledException` → `LogCrash` → `CrashRecoveryWindow`；`RestartApplication` 无重复崩溃熔断，成立。
- `Services/DirectoryListingCache.cs`：5 秒 TTL（118）、`TryGet` 过期即删（146-148）、`GetOrScan` 同步扫描/合并（155-186）、UNC `CanCache` 返回 false（162-166,244-248）、`Pending` 合并（131-200），与 P0-5/P1-6 描述一致。
- `Controllers/TabStripController.cs:194-212`（`NavigationCompleted` 同步做显示宿主/地址栏/遮罩/历史/视图记忆/双栏联动/`StartupTiming.Flush`/会话脏标记）一致。
- `Controllers/DualPaneController.cs:38-60`（副窗格不进标签条/会话）、`App/InstanceMessage.cs:32` + `App/ShellOpenBroker.cs:217-230`（单实例）、`Views/MainWindow.xaml.cs:346,713,752`（`IsClosing` 守卫）一致。
- `Services/UpdateService.cs:43-53,192-210,252,333-349`（latest.json、SHA-256、`Skipped`、下载哈希）与 `Views/SettingsWindow.xaml.cs:739`（启动前二次校验）一致。
- 扫描器三处：`Services/DirectoryListingCache.cs:35-97`（`FileSystemEnumerable`）、`Services/LocalDirectorySearchService.cs:235-245`（`FileSystemEnumerable`，`maxDurationMs` 182/224）、`Services/FolderInventoryService.cs:85-90`（`DirectoryInfo.GetFileSystemInfos()`）一致。
- `Models/BenchCommand.cs:14,243-274`（`--bench`、`DirectoryListingCache` 基准）、`Services/AddressSuggestionBuilder.cs:239-246`、`Controllers/FileCommandCoordinator.cs:164`、`Views/MainWindow.xaml.cs:445`、`Services/ShellFileOperations.cs:34`、`Services/FolderTemplateService.cs:79`（`.git` 仅出现在排除名单）、`Services/ShellViewQuery.cs:290-326,335,424-430`、`Services/ShellPointHitTest.cs:8-11`、`publish.ps1:6-9,49-80`、`app.manifest:1-23`、`installer.iss`（Inno Setup）均一致。
- `git diff --stat aca0220..master`：8 个文件（CHANGELOG、README×2、FileTabs.csproj、installer.iss、SettingsWindow.xaml、docs×2），与报告「仅 CHANGELOG / README / 版本号 / SettingsWindow.xaml / docs」吻合。

## 未覆盖 / 未验证

- 未构建、未运行 Files-max 与 FileTabs，性能收益与运行时行为未实测（与报告自身声明一致）。
- 报告标「未验证」的项（FileTabs 原生视图滚动恢复 API 可行性、退出期异步续延崩溃是否存在、直连/代理效果、构建脚本能否跑通）本次同样未验证，不构成问题。
- 行号核对基于 Windows 换行文本与浅克隆工作树；`Files.App/Program.cs`（266 行）与 `Files.App.Server/Program.cs`（113 行）同名，报告引用的行号范围与前者吻合。
