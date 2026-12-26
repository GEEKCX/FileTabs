# Files-max 调研报告：对 FileTabs 值得学习的东西

> 调研对象：<https://github.com/ghboke/Files-max>（本地浅克隆 `33769d13c5bfdcd36840f25b3a7d72b54caa0f36`，2026-12-25 00:03:59 +0800）
> 对照对象：FileTabs（`D:/Projects/FileTabs`，本报告引用行号基于 `legion/charlie` 工作树 `aca0220`；已核对 `aca0220..master` 差异仅涉及 CHANGELOG / README / 版本号 / SettingsWindow.xaml / docs，本报告引用的源文件在 master 上一致）
> 方法：只读调研，不构建、不装依赖、不下载模型；仓库元数据用 `gh api` 于 2026-12-26 查询。每条论断后附克隆仓库内路径与行号；无法从仓库证实的标注「未验证」。

---

## 1. 项目速览

| 项 | 结论 | 出处 |
| --- | --- | --- |
| 是什么 | **Files Max**：基于开源项目 [files-community/Files](https://github.com/files-community/Files) 深度优化的 Windows 文件管理器，由「果核剥壳」维护；新增 1~4 宫格独立标签、目录打开速度/交互优化、独立免安装版 | `.github/README.md:14`、`.github/README.md:18-26`、`.github/README.md:32-56` |
| 与上游关系 | fork 自 Files；仓库保留了上游全部历史（截至 2026-12-26 `gh api --paginate` 计得 7501 个 commit），Files-max 自身改动集中在 2026-12-22 07:29Z ~ 2026-12-24 16:03Z 的 49 个 `applek` 提交（首个 `330fa633` 多宫格，末个 `33769d13`） | `gh api repos/ghboke/Files-max/commits`（2026-12-26）；`LICENSE-MIT:1-3` |
| 技术栈 | C# / .NET 10（`net10.0-windows10.0.26100.0`，最低 Windows 10.0.19041），**WinUI 3 / Windows App SDK**；CsWin32 + `Microsoft.Extensions.*` + CommunityToolkit.Mvvm + Sentry；解决方案含主 App、Storage/Shared/SourceGenerators/Controls/App.Server/BackgroundTasks 与 5 个 C++ 工程文件（`Files.App.Launcher`、`OpenDialog` 与 `OpenDialog.Win32`、`SaveDialog` 与 `SaveDialog.Win32`）；独立版用 **NativeAOT + 自包含 Windows App SDK**；打包用 NSIS + 7-Zip | `AGENTS.md:3`、`Directory.Build.props:6-12`、`Files.slnx:13-71`、`src/Files.App/Files.App.csproj:50,60-68`、`src/Files.App/Properties/PublishProfiles/win-x64.pubxml`、`src/Files.App/Files.App.csproj:159` |
| 平台 | README 声明支持 64 位 Windows 10 / Windows 11；安装脚本要求 x64（`.onInit` 中 `${IfNot} ${RunningX64}` 不满足即弹窗并 `Abort`，`installer/FilesMax.nsi:80-84`），解决方案另含 arm64/x86 配置 | `.github/README.md:14`、`installer/FilesMax.nsi:80-84`、`Files.slnx:2-6` |
| 许可证 | 主许可 **MIT**（`LICENSE-MIT`）；仓库另含 **MPL-2.0** 文本，部分源文件头标 `SPDX-License-Identifier: MPL-2.0`（如 `IconCacheService.cs`）；GitHub API 识别为 MIT；第三方组件见 NOTICE | `LICENSE-MIT:1-3`、`LICENSE-MPL:1-2`、`src/Files.App/Services/Storage/IconCacheService.cs:2`、`.github/NOTICE.md:1-4` |
| 活跃度 | 仓库创建于 2026-12-24T01:25:40Z；最近 push 2026-12-24T16:03:23Z；单维护者集中开发 2 天（49 个提交）；无 release、无 tag；默认分支 `main`；`size` 约 292612 KB | `gh api repos/ghboke/Files-max`（2026-12-26）、`gh api .../releases`、`gh api .../tags` |
| Star 数 | **36 stars**，2 forks，0 open issues（查询时间 2026-12-26；项目创建仅 2 天，数字会变化） | `gh api repos/ghboke/Files-max` |
| 文档位置 | 没有 `docs/` 目录；说明在 `.github/README.md`、开发规范在 `AGENTS.md`（`CLAUDE.md` 为指向 `AGENTS.md` 的符号链接） | 仓库根目录列表、`AGENTS.md:1-60` |

---

## 2. 功能清单

以下只列 **Files-max 相对上游的改动**（49 个 `applek` 提交）与 README 声明，并给出源码证据。

1. **多宫格 1~4 窗格 + 每窗格独立标签**：单窗格 / 左右双窗 / 上下双窗 / 三窗格 / 2×2 四宫格；每窗格自带标签栏，可独立新建/切换/关闭标签；窗格布局切换放在标题栏菜单。`ShellPanesPage` 文档注释即「holds 1 to 4 independent tabbed panes」。  
   出处：`src/Files.App/Views/ShellPanesPage.xaml.cs:26-42`、`src/Files.App/Views/ShellPanesPage.xaml.cs:511-595`、`src/Files.App/UserControls/PaneTabHost.xaml.cs:54-115`、`src/Files.App/UserControls/TabBar/TabBar.xaml.cs:511-542`、`src/Files.App/UserControls/TabBar/TabBar.xaml:336-360`、`.github/README.md:18`
2. **窗格布局与每窗格标签持久化**：`PaneNavigationArguments` 记录 `Panes`（每窗格 `TabPaths` + `SelectedTabIndex`）、`ShellPaneArrangement`、`ActivePaneIndex`，重启后恢复。  
   出处：`src/Files.App/Data/EventArguments/PaneNavigationArguments.cs:6-32`、`src/Files.App/Utils/Serialization/AppJsonSerializerContext.cs:6-8`、`src/Files.App/Views/ShellPanesPage.xaml.cs:840-953`、`.github/README.md:18`
3. **目录导航提速**：本地目录用 `GetFileInformationByHandleEx(FileFullDirectoryInfo)` 64KB 批量读；每标签 LRU 目录快照（20 目录、单目录上限 12000 项）命中即 0ms 显示，后台 SWR 指纹校验；同布局目录就地导航，不重建页面；延迟清空旧列表防白屏；延迟非关键 chrome 更新。  
   出处：`src/Files.Storage/Helpers/FastDirectoryEnumerator.cs:24-129`、`src/Files.App/Utils/Storage/Helpers/DirectorySnapshotCache.cs:33-97`、`src/Files.App/ViewModels/ShellViewModel.cs:2845-2942`、`src/Files.App/Views/Layouts/BaseLayoutPage.cs:558-624`、`src/Files.App/Views/Shells/ModernShellPage.xaml.cs:106-140`、`.github/README.md:19`
4. **返回上级/后退记住滚动位置**：按目录保存垂直偏移（每标签最多 256 条，超限清空），导航完成后恢复；`LayoutUpdated` 单次执行 + 版本号防抖，恢复期间关闭 `BringIntoViewOnFocusChange`。  
   出处：`src/Files.App/Views/Shells/BaseShellPage.cs:511-531`、`src/Files.App/Views/Shells/BaseShellPage.cs:803-815`、`src/Files.App/Views/Layouts/DetailsLayoutPage.xaml.cs:184-244`、`src/Files.App/Views/Layouts/GridLayoutPage.xaml.cs:257-315`、`.github/README.md:20`
5. **Win11 Fluent SVG 通用图标 + 图标缓存**：内置 24 类 SVG 通用图标，标准文件夹/普通文件不再走 Shell COM 取图标；按扩展名+尺寸+DPI 缓存，按路径+修改时间+尺寸+DPI 做 1024 项 LRU；可执行文件/快捷方式/自定义图标/大图缩略图仍用真实 Shell 图标。  
   出处：`src/Files.App/Helpers/UI/GenericFileIconProvider.cs:15-100`、`src/Files.App/Helpers/UI/GenericFileIconProvider.cs:143-230`、`src/Files.App/Services/Storage/IconCacheService.cs:14-77`、`src/Files.App/Utils/Storage/Enumerators/Win32StorageEnumerator.cs:132-156`、`.github/README.md:21`
6. **Git 集成默认关闭**：开发者选项里开关，默认 `false`，避免后台 Git 仓库状态扫描拖慢打开目录。  
   出处：`src/Files.App/Services/Settings/DevToolsSettingsService.cs:15-20`、`src/Files.App/ViewModels/Settings/DevToolsViewModel.cs:24-31`、`src/Files.App/Utils/Storage/Enumerators/Win32StorageEnumerator.cs:87-90`、`.github/README.md:22`
7. **管理员模式拖放修复**：原生 OLE `IDropTarget` / `IDropTargetHelper`、`IDragSourceHelper2` 拖拽图像、`WM_DROPFILES`、桥接 `WM_MOUSEMOVE` 到 `SHDoDragDrop` 等一串提交。  
   出处：`src/Files.App/Utils/Shell/ElevatedWindowDropTarget.cs`（新增 228 行，提交 `c57e74d3`）、`src/Files.App/Utils/Shell/ShellDataObject.cs`（`d5539f5d` 等）、`.github/README.md:23`
8. **独立免安装版体验**：NativeAOT 独立 `Files.exe`；支持多窗口（`-NewWindow`）、设为系统默认文件管理器（C++ Launcher 运行时解析目标 exe）、开机自启、设置内重启、应用内更新检查。  
   出处：`build-standalone.ps1:43-90`、`src/Files.App/Program.cs:78-130`、`src/Files.App.Launcher/FilesLauncher.cpp:624-690`、`src/Files.App/Services/App/FilesMaxUpdateService.cs:19-32,121-145`、`.github/README.md:24`
9. **界面与稳定性打磨**：标题栏菜单（窗格布局/新建标签/新建窗口/设置/关于/退出）、快速双击打开文件夹、退出期崩溃修复（0xC0000409）、空闲内存回收、大目录/网络路径内存与 IO 优化。  
   出处：`src/Files.App/UserControls/TabBar/TabBar.xaml:310-405`、`src/Files.App/Views/Layouts/BaseLayoutPage.cs:1651-1745`、`src/Files.App/Program.cs:160-193`、`src/Files.App/Helpers/Application/AppMemoryHelper.cs:8-99`、`.github/README.md:25`
10. **精简发布体积**：独立版发布时过滤 PDB、非 UI winmd、Copilot+/AI/NPU 负载、多余 MUI 语言（仅保留 zh-CN/zh-TW/en-us）、多余 AppTiles 资源。  
    出处：`src/Files.App/Files.App.csproj:226-263`、`.github/README.md:26`
11. **中文 NSIS 安装包 + 7z 便携包**：`build-installer.ps1` 生成精确卸载文件列表（避免盲删 `$INSTDIR`）、可选本地打包钩子、输出 SHA256；`installer/FilesMax.nsi` 中文 MUI2、管理员安装到 `Program Files`。  
    出处：`build-installer.ps1:73-95,136-140`、`installer/FilesMax.nsi:1-60,160-163`、`.github/README.md:46-56`

> 继承自上游 Files 的常规功能（标签页、多布局、压缩包、预览、搜索、Git 属性等）不在本次改动范围内，本报告不逐项展开。

---

## 3. 架构地图（关键模块 + 文件路径）

### 3.1 解决方案分层

| 项目 | 职责 | 出处 |
| --- | --- | --- |
| `src/Files.App` | WinUI 3 主程序：窗口、页面、ViewModel、设置、更新、打包资源 | `AGENTS.md:46`、`Files.slnx:51-63` |
| `src/Files.Storage` | 存储实现、Win32 互操作与 `NativeMethods.txt`；含本仓新增的 `FastDirectoryEnumerator` | `AGENTS.md:48`、`Files.slnx:14-18`、`src/Files.Storage/Helpers/FastDirectoryEnumerator.cs:27` |
| `src/Files.Shared` | 共享扩展、属性、通用代码 | `AGENTS.md:52`、`Files.slnx:19-23` |
| `src/Files.SourceGenerators` | Roslyn 源生成器/分析器 | `AGENTS.md:51`、`Files.slnx:13` |
| `src/Files.App.Controls` | 共享控件（如 `GridSplitter`） | `Files.slnx:31-34`、`src/Files.App/Views/ShellPanesPage.xaml.cs:22` |
| `src/Files.App.Server` | 应用服务（独立版进程内 `InitializeInProcess` / `ShutdownInProcess`） | `src/Files.App/Program.cs:53-55,174-176`、`src/Files.App.Server/ServerHost.cs:53-73` |
| `src/Files.App.BackgroundTasks` | 打包版后台任务（独立版不引用） | `src/Files.App/Files.App.csproj:194-195` |
| `src/Files.App.Launcher`、`src/Files.App.OpenDialog`（含 `.Win32`）、`src/Files.App.SaveDialog`（含 `.Win32`） | C++ 启动器与系统文件对话框扩展（共 5 个 `.vcxproj`） | `Files.slnx:36-44`、`src/Files.App.Launcher/FilesLauncher.cpp:624-690` |
| `tests/Files.App.UITests`、`tests/Files.InteractionTests` | UI/交互测试；`AGENTS.md` 明确说目前没有适合 AI 的测试集，只要求构建通过 | `AGENTS.md:56-60,90-92`、`tests/`（22 个 `.cs` 文件） |

### 3.2 关键运行模块

| 模块 | 作用 | 文件路径 |
| --- | --- | --- |
| 入口与单实例/多窗口 | 解析命令行、`-NewWindow`、重定向到已有实例、启动 WinUI 应用；自定义 `SafeDispatcherQueueSynchronizationContext` | `src/Files.App/Program.cs:44-195` |
| 应用生命周期/崩溃 | 全局未处理异常、`FirstChanceException` 环形缓冲、保存会话、崩溃重启与防循环、重启应用 | `src/Files.App/Helpers/Application/AppLifecycleHelper.cs:393-610`、`src/Files.App/App.xaml.cs:62-65` |
| 主窗口 | 激活参数路由、标题、窗口图标、拖放目标初始化 | `src/Files.App/MainWindow.xaml.cs:24-300` |
| 多窗格容器 | 1~4 个 `PaneTabHost` 的创建、排列（星号行/列 + GridSplitter）、销毁、会话恢复与序列化 | `src/Files.App/Views/ShellPanesPage.xaml.cs:26-953`、`src/Files.App/Views/ShellPanesPage.xaml:27-39` |
| 每窗格标签宿主 | 每窗格独立标签集合、`ModernShellPage` 实例管理、标签切换可见性 | `src/Files.App/UserControls/PaneTabHost.xaml.cs:54-160` |
| 顶层标签栏/标题栏菜单 | 窗格布局切换（1/2 纵/2 横/3/4 宫格）、新建标签/窗口/设置/关于/退出、标题栏按钮配色同步 | `src/Files.App/UserControls/TabBar/TabBar.xaml:310-405`（菜单 `MenuFlyout` 328-403）、`src/Files.App/UserControls/TabBar/TabBar.xaml.cs:470-563` |
| 页面外壳 | `BaseShellPage` 管导航栈、滚动位置字典、加载状态；`ModernShellPage` 管就地导航与延迟 chrome 更新 | `src/Files.App/Views/Shells/BaseShellPage.cs:511-531,783-815`、`src/Files.App/Views/Shells/ModernShellPage.xaml.cs:106-140` |
| 布局页 | 详细信息/大图标布局：列表虚拟化、滚动恢复、快速双击打开文件夹 | `src/Files.App/Views/Layouts/BaseLayoutPage.cs:534-624,1651-1745`、`src/Files.App/Views/Layouts/DetailsLayoutPage.xaml.cs:184-244,326-345`、`src/Files.App/Views/Layouts/GridLayoutPage.xaml.cs:257-315` |
| 目录 ViewModel | 目录枚举编排、快照缓存命中/SWR、延迟清空、图标预热、网络项通用图标快速路径（入口即返回，不经并发信号量）、性能日志 | `src/Files.App/ViewModels/ShellViewModel.cs:1038-1120,1849-2030,2820-2958,3135-3192` |
| 目录枚举 | 本地快速枚举（64KB 批量）、Win32 条目构造、图标缓存接入、Git 开关 | `src/Files.Storage/Helpers/FastDirectoryEnumerator.cs:24-129`、`src/Files.App/Utils/Storage/Enumerators/Win32StorageEnumerator.cs:54-180` |
| 快照缓存 | 每标签 LRU 快照、选项匹配、FNV-1a 双哈希指纹、磁盘指纹计算（本地批量/网络 FindFirstFileEx） | `src/Files.App/Utils/Storage/Helpers/DirectorySnapshotCache.cs:10-296` |
| 图标 | 24 类 SVG 通用图标、扩展名→分类映射、路径图标 LRU；按扩展名/尺寸/DPI 的字节与 `BitmapImage` 缓存 | `src/Files.App/Helpers/UI/GenericFileIconProvider.cs:15-230`、`src/Files.App/Services/Storage/IconCacheService.cs:14-77` |
| 网络与布局偏好 | 网络盘分类 30s 缓存、共享认证 5 分钟缓存；布局偏好 2048 项缓存，网络路径跳过同步 `CreateFileW`/FRN 探测 | `src/Files.App/Utils/Storage/Helpers/DriveHelpers.cs:98-165`、`src/Files.App/Services/Storage/StorageNetworkService.cs:173-227`、`src/Files.App/Helpers/Layout/LayoutPreferencesManager.cs:23-24,300-310,597-640` |
| 内存回收 | 2s 静默窗口、最多 4 轮 GC、`K32EmptyWorkingSet` | `src/Files.App/Helpers/Application/AppMemoryHelper.cs:8-99` |
| 设置 | 通用/布局/DevTools 等 JSON 设置服务（Git 开关默认 false） | `src/Files.App/Services/Settings/DevToolsSettingsService.cs:15-20` |
| 更新检查 | GitHub `releases/latest` 或私有 API；直连 HttpClient（`UseProxy=false`）；节流间隔持久化；强制更新；Launcher 自更新 | `src/Files.App/Services/App/FilesMaxUpdateService.cs:19-32,121-145,292-430` |
| 启动器 | 独立版解析目标 exe：`ExecutablePath.txt` → 注册表 `Uninstall\FilesMax\InstallLocation` → MSIX | `src/Files.App.Launcher/FilesLauncher.cpp:624-690` |
| 打包 | `build-standalone.ps1`（C++ Launcher + `dotnet publish -p:UnpackagedBuild=true`）、`build-installer.ps1`（NSIS + 7z + 精确卸载列表 + 本地钩子）、`installer/FilesMax.nsi`、`portable/scripts/*` | `build-standalone.ps1:1-106`、`build-installer.ps1:1-143`、`installer/FilesMax.nsi:1-173`、`portable/使用说明.txt:1-14` |

### 3.3 启动/导航数据流（简）

`Program.Main`（`Program.cs:48-195`）→ `App`（`App.xaml.cs:62-65`）→ `MainWindow`（`MainWindow.xaml.cs:100-300`）→ `MainPage` → `ShellPanesPage`（多窗格，`ShellPanesPage.xaml.cs:240-331`）→ 每窗格 `PaneTabHost`（`PaneTabHost.xaml.cs:88-118`）→ `ModernShellPage` / `BaseShellPage`（`BaseShellPage.cs:803-815`）→ 布局页（`DetailsLayoutPage` / `GridLayoutPage`）→ `ShellViewModel`（快照缓存 → `Win32StorageEnumerator` / `FastDirectoryEnumerator` → 图标缓存/SVG 图标）。会话保存走 `AppLifecycleHelper.SaveSessionTabs`（`AppLifecycleHelper.cs:393-410`），恢复走 `MainPageViewModel`（`MainPageViewModel.cs:274-336`）+ `ShellPanesPage.OnNavigatedTo`（`ShellPanesPage.xaml.cs:840-918`）。

---

## 4. 值得借鉴的工程决策（每条附出处）

1. **先给即时反馈，再后台校验：目录快照 LRU + 指纹 SWR**  
   每个标签页持有一个 `DirectorySnapshotCache`（`ShellViewModel.cs:1038`）：最多 20 个目录、单目录 ≤12000 项（`DirectorySnapshotCache.cs:39-40`）；键按路径规范化，选项（排序/分组/隐藏/系统文件/dot 文件/Git 开关）不匹配即丢弃（`DirectorySnapshotCache.cs:10-20,48-72`）。命中后同步恢复列表并触发 `StartBackgroundSnapshotRevalidation`（`ShellViewModel.cs:2845-2867,1070-1120`）：后台重新计算磁盘指纹，只有变化才失效并低优先级刷新。指纹是名称/类型/大小/修改时间的 FNV-1a 哈希，再组合成 XOR+sum 双哈希（`DirectorySnapshotCache.cs:124-150,275-295`），本地路径走批量枚举，网络/非本地回退 `FindFirstFileEx(..., FIND_FIRST_EX_LARGE_FETCH)`（`DirectorySnapshotCache.cs:152-263`）。快照只在枚举完成、未取消、≤12000 项时写入（`ShellViewModel.cs:2923-2942`）。  
   **可借鉴点**：缓存键必须包含影响结果的视图选项；过期判断用轻量指纹而不是整目录重建；网络与特殊路径显式禁用。

2. **按目录记忆滚动位置，恢复只做一次**  
   `BaseShellPage` 用 `Dictionary<string,double>`（大小写不敏感，256 条上限，超限清空）按路径保存滚动偏移（`BaseShellPage.cs:511-531`），离开页面时保存（`DetailsLayoutPage.xaml.cs:326-345`、`GridLayoutPage.xaml.cs:298-315`），列表加载完成后恢复（`BaseShellPage.cs:806-815`）。恢复实现是「挂一次 `LayoutUpdated` → 夹取偏移 → `ChangeView(..., disableAnimation:true)` → 低优先级恢复 `BringIntoViewOnFocusChange`」，并用 `_scrollRestoreVersion` 防止并发/过期恢复（`DetailsLayoutPage.xaml.cs:184-244`、`GridLayoutPage.xaml.cs:257-296`）。恢复成功后不再执行「选中上级文件夹并 `ScrollIntoView`」（`BaseShellPage.cs:807-858`）。  
   **可借鉴点**：用版本号让「恢复」可被新的导航取消；恢复期间临时关掉焦点驱动的自动滚动，避免列表自己跳。

3. **同布局目录就地导航，避免整页重建**  
   同一布局类型（Details/Grid）之间切换目录时走 `NavigateInPlace`：只重置 ViewModel 状态、重新设工作目录、刷新列表，不 `Frame.Navigate` 重建页面（`BaseLayoutPage.cs:558-624`、`ModernShellPage.xaml.cs:108-118`）。  
   **可借鉴点**：把「页面实例生命周期」和「目录数据生命周期」解耦，减少视觉树卸载/重挂带来的菜单失效和闪烁。

4. **非关键 UI 更新延后到低优先级，并用序号丢弃过期任务**  
   就地导航先启动目录枚举，把工具栏动作、标签标题/图标、侧栏同步等推迟到 `DispatcherQueuePriority.Low`；若期间又发生新导航（`_inPlaceChromeSeq != seq`）则直接跳过（`ModernShellPage.xaml.cs:111-140`）。  
   **可借鉴点**：任何「异步回来后更新 UI」的地方都带序列号/版本号，避免旧导航覆盖新导航；慢操作先启动，装饰性更新后置。

5. **慢路径防白屏：延迟清空 + 单次 Reset**  
   目录枚举开始时不立即清空可见列表，而是 250ms 后才清（`ShellViewModel.cs:2870-2893`），本地目录通常在 250ms 内完成并一次性原子替换；≤10000 项的目录不做中间批次刷新，只发一次 Reset（`Win32StorageEnumerator.cs:70-72`）。  
   **可借鉴点**：对慢目录（网络盘）与快目录采用不同策略；避免「先清空再填充」造成的闪烁和滚动条多次跳动。

6. **本地目录一次打开、64KB 批量枚举**  
   `FastDirectoryEnumerator` 用 `CreateFile(FILE_LIST_DIRECTORY, FILE_FLAG_BACKUP_SEMANTICS)` 打开目录一次，循环 `GetFileInformationByHandleEx(FileFullDirectoryRestartInfo / FileFullDirectoryInfo)` 每次取 64KB，`ArrayPool` 复用缓冲，返回 `FastDirectoryEntry` 值类型记录，并检查取消（`FastDirectoryEnumerator.cs:24-129`）。上层只对 `X:\` 本地路径启用（`FastDirectoryEnumerator.cs:32-38`），并为 ≤10000 项跳过中间刷新、>256 项跳过逐目录 desktop.ini 本地化查询（`Win32StorageEnumerator.cs:70-72,91-92`）。  
   **可借鉴点**：把「目录枚举」从逐项内核往返改为批量缓冲；值类型 + 池化缓冲减少分配；先限定本地路径，网络保持原有路径。

7. **网络路径分层优化：分类/认证缓存 + 通用图标快速路径 + 跳过重型探测**  
   盘符是否网络按根路径缓存 30s（`DriveHelpers.cs:98-165`）；网络共享认证成功结果按 share 根缓存 5 分钟（`StorageNetworkService.cs:173-227`）；网络项在 `LoadThumbnailAsync` 入口直接使用内置通用 SVG 图标并在 1890 行 `return`（`isItemNetwork == true`，`ShellViewModel.cs:1858-1891`；大图标视图且开启缩略图时仅对图片文件取 `ReturnOnlyIfCached` 的已缓存缩略图，1870-1888），不做逐项 Shell 图标请求。`ShellViewModel.cs:1849` 定义了 `networkThumbnailSemaphore = new SemaphoreSlim(4, 4)`，但只在 1952、1995 行的 `if (isItemNetwork)` 分支里 `WaitAsync/Release`（1950-1965、1993-2007），位于 1890 行早退之后，**对网络项不可达**；其余调用点中 :2101（方法内定时重试）、:2476、:4502 不传 `isItemNetwork`（默认 `false`）；:2238（`LoadExtendedItemPropertiesAsync` 主加载路径，2234 行计算 `isItemNetwork` 后显式传入）传入了 `isItemNetwork`，但同样在 1890 行早退，因此都不走该信号量，它当前不构成生效的并发限制。网络项还跳过 Shell overlay COM 探测与部分扩展属性（`ShellViewModel.cs:2021` 及提交 `dc55f988`）；网络路径的布局偏好跳过同步 `CreateFileW`/FRN 探测（`LayoutPreferencesManager.cs:608-616`），并缓存路径偏好最多 2048 条（`LayoutPreferencesManager.cs:23-24,633-635`）。  
   **可借鉴点**：网络盘上最贵的是「每个条目一次同步探测」；把按盘/按共享的不变量缓存起来，把逐项 COM/IO 降并发或跳过。

8. **图标分层：内置 SVG 通用图标 + 按路径 LRU**  
   `GenericFileIconProvider` 内置 24 类 Win11 Fluent SVG（`GenericFileIconProvider.cs:15-23,168-180`），通过扩展名映射表选择分类（`GenericFileIconProvider.cs:196-230`）；标准文件夹和普通文件直接使用内置图标，不调用 `IShellItemImageFactory`/`SHGetFileInfo`，但可执行文件、快捷方式、`.ico/.cur`、自定义文件夹图标、图片/视频/PDF 缩略图仍走真实 Shell（`GenericFileIconProvider.cs:143-166`）。另有按路径+修改时间+尺寸+DPI 的 1024 项 LRU（`GenericFileIconProvider.cs:24-100`）和按扩展名+尺寸+DPI 的 `byte[]`/`BitmapImage` 缓存（`IconCacheService.cs:14-77`），`BitmapImage` 只允许 UI 线程访问（`IconCacheService.cs:50-55`）。  
   **可借鉴点**：通用图标与真实图标分层，避免网络盘逐项取图标；缓存键包含 DPI 与修改时间，防止尺寸/内容变化后命中旧图。

9. **重功能默认关闭（Git 集成）**  
   `DevToolsSettingsService.ShowGitIntegration` 默认 `Get(false)`（`DevToolsSettingsService.cs:15-20`），枚举器只在开启时才探测 Git 仓库（`Win32StorageEnumerator.cs:87-90,360`），并作为快照选项参与缓存键（`DirectorySnapshotCache.cs:20`、`ShellViewModel.cs:1058`）。  
   **可借鉴点**：把可能触发额外 IO 的增强功能做成默认关闭的选项，并让它参与缓存失效维度。

10. **空闲内存回收：等安静、分轮、可被新活动取消**  
    `AppMemoryHelper.RequestTrim` 由热路径 `NotifyActivity` 推迟，等 2s 无活动才做 GC；最多 4 轮、每轮间隔 6s，若工作集减少不足 64MB 提前结束；最后 `K32EmptyWorkingSet` 把工作集还给系统（`AppMemoryHelper.cs:8-99`）。触发点在清空 ≥100 项目录（`ShellViewModel.cs:1166-1167`）和关闭标签（`BaseTabBar.cs:171`）。  
    **可借鉴点**：内存回收不能打断用户操作；用「静默窗口 + 活动推迟 + 多轮收敛」替代一次性强制 GC。

11. **崩溃诊断：保留最近的 FirstChanceException，尤其 COM/SEH 的现场栈**  
    `RecordFirstChanceExceptions` 用 16 槽环形缓冲记录非 `OperationCanceledException` 的异常；对 `COMException`/`SEHException` 在抛出时立即抓 `Environment.StackTrace`，因为到未处理异常处理器时栈可能为空（`AppLifecycleHelper.cs:413-475`）。崩溃报告里附加最近异常摘要（`AppLifecycleHelper.cs:513-515`）。  
    **可借鉴点**：WPF/Shell COM 互操作项目同样容易拿到空栈的 COM 异常；在 `FirstChanceException` 时留现场成本很低。

12. **崩溃重启防循环**  
    崩溃时先保存当前标签会话，再比较 `LastCrashedTabList` 与当前会话；若相同则清空会话避免无限重启，否则标记 `RestoreTabsOnStartup` 并启动新进程（`AppLifecycleHelper.cs:552-610`）。  
    **可借鉴点**：自动重启必须有「同一份会话不重复崩」的熔断条件。

13. **退出期异步续延保护**  
    自定义 `SafeDispatcherQueueSynchronizationContext`：`Post` 用 `TryEnqueue`，队列已关闭时不抛异常，解决退出时 pending continuation 触发 `0xC0000409`（`Program.cs:160-193`，提交 `88cf23f0`）；进程内服务关闭改为 `Wait(TimeSpan.FromSeconds(2))` 限时等待（`ServerHost.cs:53-73`）。  
    **可借鉴点**：进程退出阶段 UI 调度器/服务可能先于异步任务结束；续延投递应做「已关闭即丢弃」，关闭等待要限时。

14. **多窗格布局序列化 + 重排时保留宿主实例**  
    `PaneNavigationArguments` 把每个窗格的标签路径列表、选中索引、排列方式、活动窗格索引一起序列化（`PaneNavigationArguments.cs:6-32`，`AppJsonSerializerContext.cs:6-8`），`ShellPanesPage` 在 `OnNavigatedTo` 按保存状态重建窗格与标签（`ShellPanesPage.xaml.cs:840-918`），再序列化回 `TabBarItemParameter` 供会话保存（`ShellPanesPage.xaml.cs:920-953`）。切换布局时 `ArrangePanes` 只移除旧 splitter、保留 `PaneTabHost` 实例持续挂在 `RootGrid` 上，注释说明这是为了避免视觉树卸载重载和 WinUI `MenuFlyout`/`ContextFlyout` 状态损坏（`ShellPanesPage.xaml.cs:516-518,763-794`）。  
    **可借鉴点**：布局重排只改 Grid 附加属性/行列定义，不重建内容控件；持久化结构按「窗格→标签」两层建模。

15. **独立版发布与打包工程化**  
    `UnpackagedBuild=true` 时切 `WindowsPackageType=None`、`WindowsAppSDKSelfContained=true`、`SelfContained=true` 并定义 `UNPACKAGED_BUILD`（`Files.App.csproj:60-68`）；发布后 `FilterUnpackagedPublishFiles` 过滤 PDB、非 `Microsoft.UI*` winmd、AI/NPU 负载、多余语言与资源（`Files.App.csproj:226-263`）；`build-standalone.ps1` 先重编 C++ Launcher 再 `dotnet publish -p:UnpackagedBuild=true -p:PublishProfile=win-x64`（`build-standalone.ps1:43-90`）。`build-installer.ps1` 按暂存目录实际文件生成精确的 `Delete`/`RMDir` 卸载脚本，避免 `RMDir /r $INSTDIR` 误删（`build-installer.ps1:73-95`、`installer/FilesMax.nsi:160-163`），并留 gitignore 的 `local-hook.local.ps1` 前置/后置钩子（`build-installer.ps1:18,67-68,111-112`）。Launcher 运行时按 `ExecutablePath.txt` → 注册表 `Uninstall\FilesMax\InstallLocation` → MSIX 顺序解析目标 exe（`FilesLauncher.cpp:624-690`）。  
    **可借鉴点**：发布裁剪用显式过滤清单并写注释说明保留原因；卸载按实际文件清单而非递归删目录；打包私有步骤（签名等）通过本地钩子隔离出仓库。

16. **更新检查的节流与直连通道**  
    检查间隔/上次检查时间持久化到本地设置（`FilesMaxUpdateService.cs:18-19,304-306,341-349`）；私有更新接口与更新日志走 `SocketsHttpHandler { UseProxy = false }` 的直连客户端（`FilesMaxUpdateService.cs:23-30,228,382`），GitHub API 走公共客户端（`FilesMaxUpdateService.cs:32,105-110,406-430`）；支持强制更新（`IsForceUpdate` 为 true 时 `DownloadMandatoryUpdatesAsync` 直接下载、更新弹窗的 `CloseButtonText` 置空以隐藏「稍后再说」按钮，`FilesMaxUpdateService.cs:89-94,155-156,207,319`）；**不支持「跳过此版本」**（全仓搜索无跳过版本逻辑；该功能属于 FileTabs 自身：`Services/UpdateService.cs:252` 的 `UpdateCheckOutcome.Skipped`、`Services/AppStorage.cs:157` 的 `SkippedUpdateVersion`）。  
    **可借鉴点**：把检查节流状态持久化；对特定下载/查询通道按需直连（代理环境下的回退思路）。

17. **风险区清单与互操作规范（流程层）**  
    `AGENTS.md` 把文件操作、Shell 集成、拖放、预览处理器、压缩包操作、设置持久化、本地化列为高风险区（`AGENTS.md:12`）；禁止新增 `DllImport`/`ComImport`，优先 CsWin32/`LibraryImport` 与已有封装（`AGENTS.md:24-29`）；限制运行时反射以保 AOT/裁剪（`AGENTS.md:31-36`）。  
    **可借鉴点**：高风险区清单和「interop 统一入口」规则可直接借用到 FileTabs 的代码评审清单（不必引入 AOT）。

---

## 5. 学习清单（对照 FileTabs 现状，按优先级排序）

> FileTabs 现状依据：`README.md:24`（直接承载原生 `IExplorerBrowser` Shell 视图）、`README.md:169`（技术栈：WPF + WinForms 宿主 `IExplorerBrowser`）、`Controls/BrowserTab.cs:16-20,26-27`（每个标签一个 `ExplorerBrowser` 实例与 `WindowsFormsHost` 宿主）、`README.md:59-60`（多标签/双栏）、`Controllers/SessionCoordinator.cs`、`Controllers/DualPaneController.cs`、`Services/DirectoryListingCache.cs`、`App/IdleMemoryTrimmer.cs`、`App/App.xaml.cs`。以下「工作量」为按本仓库规模的经验估计，未实际排期。

### P0-1 按目录记忆滚动位置并恢复（含返回上级、标签休眠/重启）

- **是什么**：每个目录记住滚动偏移（或锚点条目），离开时保存、回到该目录时恢复；Files-max 用 per-ShellPage `Dictionary<path, offset>` + 导航完成后单次 `LayoutUpdated` 恢复 + 版本号防抖（`BaseShellPage.cs:511-531,803-815`、`DetailsLayoutPage.xaml.cs:184-244,326-345`）。
- **为什么值得**：FileTabs 的滚动位置目前只靠「标签保活时 ExplorerBrowser 不销毁」维持（`Controls/BrowserTab.cs:19` 注释）；一旦标签被休眠（`Models/TabHibernationPolicy.cs:6-8` 明确写「scroll position, selection and navigation history are lost」）或重启后恢复会话，滚动位置就丢了；`session.json` 也只存路径/标题/固定状态/最近关闭（`Services/AppStorage.cs:22-38`）。README 第 59 行的「每个标签独立保存…滚动位置」在休眠/重启场景不成立。FileTabs 目前没有任何按目录的滚动保存/恢复实现（全仓搜索 `VerticalOffset`/`ScrollPosition` 只命中收藏菜单弹出位置等无关 UI：`Controllers/FavoritesMenuController.cs:242`、`Models/FavoriteMenuLogic.cs:221`）。
- **怎么落到 FileTabs**：新增 `FolderScrollMemory`（纯逻辑：LRU 上限、锚点路径选择、偏移夹取，便于单测）；在 `BrowserTab` 离开目录前（`NavigateTo*`/`NavigationLog` 后退/前进/上级、休眠前）读取当前视图顶项或偏移，在 `NavigationCompleted`（`Controllers/TabStripController.cs:194-212`）后恢复。原生 Shell 视图可复用现有 COM 封装思路：`Services/ShellViewQuery.cs:290-326` 已用 `IFolderView.SelectAndPositionItems` + `SVSI_ENSUREVISIBLE` 定位条目，`Services/ShellPointHitTest.cs:8-11` 已说明现代 Shell 视图 `IFolderView::GetItemPosition` 返回 `E_NOTIMPL`、改用 MSAA。**读取顶项/恢复滚动不改变选择的具体 API 组合需先做原型验证（未验证）**，可考虑 MSAA 取首个可见项 + `SelectAndPositionItems` 定位（是否可只定位不选中需实测）。
- **工作量**：中（约 0.5–1.5 天：原生侧原型 + 纯逻辑实现与单测 + 手工验证详细信息/大图标/双栏/休眠）。
- **风险**：Shell DirectUI 列表滚动 API 不稳定或版本差异；恢复时可能改变选中项；不同视图模式/窗口尺寸下偏移不可直接复用（需要锚点条目兜底）；与休眠/会话恢复的时序冲突。

### P0-2 崩溃诊断与重启防循环

- **是什么**：`FirstChanceException` 环形缓冲记录最近异常（跳过 `OperationCanceledException`），对 `COMException`/`SEHException` 在抛出时抓现场栈；崩溃日志附最近异常摘要；崩溃重启前比对上次崩溃会话，相同则不再重启（`AppLifecycleHelper.cs:413-475,552-610`）。
- **为什么值得**：FileTabs 已有完整的 UI 崩溃处理：`DispatcherUnhandledException` 先同步落盘再弹 `CrashRecoveryWindow`（`App/App.xaml.cs:150-180,349-399`），但 `LogCrash` 只记录当前异常（`App/App.xaml.cs:353-355`、`Services/AppStorage.cs:1097`）；FileTabs 大量使用 COM（`IExplorerBrowser`/`IFolderView`/`IFileOperation`），COM 异常在 WPF 处理器里栈可能为空。且 `RestartApplication`（`App/App.xaml.cs:412-434`）没有「同一会话重复崩溃不再重启」的熔断。
- **怎么落到 FileTabs**：在 `App.OnStartup` 早期挂 `FirstChanceException`（容量 16、线程静态重入保护、跳过取消异常）；`LogCrash` 附加环形缓冲摘要；在 `AppSettings`/`AppStorage` 记录上次崩溃的会话指纹（如标签路径列表哈希），重启前相同则跳过重启并清空会话。环形缓冲与防循环判断写成纯逻辑单测（可加到 `tests/FileTabs.Tests/`）。
- **工作量**：小（约 2–4 小时）。
- **风险**：`FirstChanceException` 触发频繁，必须限制记录与字符串化开销；处理器内不能再抛异常；崩溃日志含路径/标题，注意沿用现有脱敏/日志策略（现有 `AppStorage.LogCrash` 行为需确认）。

### P0-3 空闲内存回收触发点扩展与活动推迟

- **是什么**：`AppMemoryHelper` 在关标签、清空大目录（≥100 项）后请求回收；等 2s 无活动才 GC，最多 4 轮（每轮间隔 6s，工作集减少 <64MB 提前结束），最后 `K32EmptyWorkingSet`（`AppMemoryHelper.cs:8-99`、`BaseTabBar.cs:171`、`ShellViewModel.cs:1166-1167`）。
- **为什么值得**：FileTabs 的 `IdleMemoryTrimmer` 只在「隐藏到托盘后持续 60 秒」才执行（`App/IdleMemoryTrimmer.cs:7-20`）；关闭标签或完成大目录搜索/清单/补全缓存后不会主动回收。FileTabs 已缓存目录列表（`Services/DirectoryListingCache.cs`）、文件夹大小（`Services/FolderSizeCache.cs`）等，关闭标签也会释放原生 COM 视图，增加触发点收益直接。
- **怎么落到 FileTabs**：在 `TabStripController` 关标签路径、清空大缓存/大列表后调用 `IdleMemoryTrimmer` 的「请求一次瘦身」；把当前 60 秒托盘计时与新的「静默窗口 2 秒 + 活动推迟」结合（滚动/切换标签/输入时调用 `NotifyActivity` 推迟）；沿用现有可注入时钟的测试方式（`tests/FileTabs.Tests/BackgroundIoAndTrimmerTests.cs`）。
- **工作量**：小（约 2–4 小时）。
- **风险**：在用户操作间隙做阻塞式 GC/清空工作集可能造成卡顿，必须保留静默窗口和活动推迟；清空工作集后切回休眠标签要重新缺页（`Models/TabHibernationPolicy.cs:12-17` 已说明重建成本，需与休眠配额一起调参）。

### P0-4 自有目录扫描减少分配 / 批量枚举

- **是什么**：Files-max 用 `GetFileInformationByHandleEx` 64KB 批量枚举替代逐项 `FindNextFile`，并避免在 UI 线程做同步探测（`FastDirectoryEnumerator.cs:24-129`、`Win32StorageEnumerator.cs:54-80`、`ShellViewModel.cs:3135-3192`）。
- **为什么值得**：FileTabs 自己的扫描器有三处：地址栏补全的 `DirectoryListingScanner` 用 `FileSystemEnumerable`（`Services/DirectoryListingCache.cs:35-97`）；本地搜索用 `FileSystemEnumerable`（`Services/LocalDirectorySearchService.cs:235-245`）；目录清单 `FolderInventoryService` 用 `DirectoryInfo.GetFileSystemInfos()`，每项分配 `FileSystemInfo`（`Services/FolderInventoryService.cs:85-90`）。大目录（如 System32）或网络盘上，清单/搜索/补全的耗时与 GC 压力都在这里。
- **怎么落到 FileTabs**：第一步先把 `FolderInventoryService` 改成 `FileSystemEnumerable<FileSystemEntry>`（或抽一个与 `DirectoryListingScanner` 共用的扫描器）消除逐项 `FileSystemInfo` 分配；第二步评估本地路径批量枚举（可封装为 `NativeDirectoryBatchEnumerator`），用现有 `--bench` 基准入口（`Models/BenchCommand.cs:243-274` 已对 `DirectoryListingCache` 做基准）对比收益后再决定是否引入 P/Invoke。网络路径保留现有实现。
- **工作量**：中（约 0.5–1 天，含基准对比与单测）。
- **风险**：批量枚举的 P/Invoke 细节（长路径、reparse point、取消、错误码）；`FileSystemEnumerable` 已有过滤/异常处理语义，替换时需保持「不完整扫描不缓存」等现有约束（`Services/DirectoryListingCache.cs:23-28,43-46`）；收益需实测，避免为扫描路径引入难维护的原生代码。

### P0-5 网络路径（UNC/SMB）分类缓存与网络项快速路径

- **是什么**：网络盘分类按根路径缓存 30s（`DriveHelpers.cs:98-165`）；共享认证结果缓存 5 分钟（`StorageNetworkService.cs:173-227`）；网络项在 `LoadThumbnailAsync` 入口直接使用内置通用 SVG 图标并返回（`ShellViewModel.cs:1858-1891`；`networkThumbnailSemaphore(4,4)` 定义于 `ShellViewModel.cs:1849`，但相关分支 1950-1965、1993-2007 位于早退之后，当前不构成生效限制）；网络路径跳过同步 FRN/`CreateFileW` 探测（`LayoutPreferencesManager.cs:608-616`）。
- **为什么值得**：FileTabs 的 `DirectoryListingCache` 对 UNC 路径明确「永不缓存，每个调用者各自扫描」（`Services/DirectoryListingCache.cs:114-118,162-166,244-248`），地址栏每敲一个字符都可能重新扫网络目录；本地搜索/目录清单在 UNC 上也没有并发/盘类型缓存。FileTabs 主列表由原生 Shell 负责，但自有扫描/补全在 SMB 上会反复触发慢 IO。
- **怎么落到 FileTabs**：新增轻量 `NetworkPathCache`（按根路径缓存 `IsNetwork` 30s，供扫描服务与补全复用）；对 UNC 的目录扫描加「同一次输入会话内短时复用 + 文件操作失效」（`DirectoryListingCache.Invalidate` 调用点已存在：`Controllers/FileCommandCoordinator.cs:164`、`Views/MainWindow.xaml.cs:445`、`Services/ShellFileOperations.cs:34`），并给并发扫描加信号量；注意不要缓存不可达网络盘为「空目录」。
- **工作量**：小–中（约 0.5 天）。
- **风险**：网络盘内容变化感知延迟（缓存 TTL 内显示旧数据）；不可达 UNC 的探测本身会阻塞，需放在后台线程并保留超时（`LocalDirectorySearchService` 已有 `maxDurationMs` 模式可参考）；与现有失效逻辑保持一致。

### P1-6 目录列表 SWR 快照缓存（用于 FileTabs 自有扫描/补全）

- **是什么**：per-tab LRU 快照 + 过期后先返回旧值、后台计算指纹校验、变化才刷新（`DirectorySnapshotCache.cs:33-97,124-263`、`ShellViewModel.cs:1070-1120,2845-2867,2923-2942`）。
- **为什么值得**：FileTabs `DirectoryListingCache` 是 5 秒硬过期：过期后下一次 `GetOrScan` 必须同步等扫描完成（`Services/DirectoryListingCache.cs:118,146-160`），且没有「选项变化」维度。SWR 可以把补全/命令面板/清单的等待时间降到接近 0，同时不长期显示旧数据。注意：FileTabs 主列表是原生 Shell 视图，**不能**直接套用 Files-max 的「快照直接填列表」；价值在自有扫描消费者（`Services/AddressSuggestionBuilder.cs:239-246`、`Models/BenchCommand.cs:247-274`）。
- **怎么落到 FileTabs**：给 `DirectoryListingCache` 增加可选的「过期保留 + 后台校验」模式：记录扫描选项（是否含隐藏项/属性过滤）作为缓存键的一部分；后台用轻量指纹（名称/类型/大小/修改时间，参考 `DirectorySnapshotCache.ComputeFingerprint`）比对，变化时失效并通知调用方；仅本地路径启用，UNC 保持不缓存。
- **工作量**：中（约 0.5–1 天）。
- **风险**：指纹漏字段会显示旧列表（需覆盖所有影响展示/过滤的字段）；后台校验增加额外 IO；与现有 `Invalidate` 调用点和 `Pending` 合并逻辑（`Services/DirectoryListingCache.cs:131-200`）并发正确性需测试覆盖。

### P1-7 导航完成后的非关键 UI 更新延后 + 序列号

- **是什么**：就地导航先启动目录枚举，工具栏/标签标题/侧栏等装饰性更新延后到低优先级，并用序号丢弃过期更新（`ModernShellPage.xaml.cs:111-140`）。
- **为什么值得**：FileTabs 的 `TabStripController.CreateTab` 里 `NavigationCompleted` 处理在 UI 线程同步做多件事：显示宿主、同步地址栏、隐藏 loading 遮罩、记录历史、套用视图记忆、双栏联动、`StartupTiming.Flush`、标记会话脏（`Controllers/TabStripController.cs:194-212`）。其中部分（历史落盘节流、会话脏标记、`ApplySavedFolderView` 的原生 COM 设置）可以延后到 `DispatcherPriority.Background`，让列表先响应；带版本号防止旧导航的延后任务覆盖新状态。**收益未在 FileTabs 上实测（未验证）**。
- **怎么落到 FileTabs**：在 `NavigationCompleted` 回调里记录 `tab` 的导航版本号；把非关键更新包进 `Dispatcher.BeginInvoke(DispatcherPriority.Background, ...)` 并先检查版本号/标签是否仍活动；保留隐藏遮罩与地址栏同步在关键路径。
- **工作量**：小（约 2–4 小时 + 手工验证）。
- **风险**：延后更新可能与下一次导航竞态（版本号必须严格递增）；过度延后会放大「地址栏/标题显示旧值」的窗口；收益不明确时不要扩大范围。

### P2-8 多窗格 1~4 宫格 + 每窗格独立标签（产品级功能）

- **是什么**：1~4 窗格、每窗格独立标签条、布局切换菜单、布局/标签持久化、重排保留宿主实例（`ShellPanesPage.xaml.cs:26-42,301-331,511-595,840-953`、`PaneTabHost.xaml.cs:54-160`、`TabBar.xaml.cs:511-542`、`PaneNavigationArguments.cs:6-32`）。
- **为什么值得**：FileTabs 目前只有「主标签条 + 一个副窗格」，副窗格不进标签条也不进会话（`Controllers/DualPaneController.cs:38-60`），设置里只持久化 `ShowSecondPane`/`SecondPanePath`/宽度/联动（`Services/AppStorage.cs:327-342`，启动时恢复见 `Views/MainWindow.xaml.cs:475-476`）。3–4 宫格是 Files-max README 的首项卖点，但属于产品决策而非纯工程优化。
- **怎么落到 FileTabs**：不建议直接改 4 窗格。若要做，先把「窗格宿主」抽象为持有自己的标签集合（参考 `PaneTabHost`），会话结构从平铺 `Tabs` 扩展为按窗格分组并保留旧格式兼容；重排只改容器/行列定义、不重建 `BrowserTab` 宿主（参考 `ShellPanesPage.xaml.cs:516-517` 的 `ArrangePanes` 注释）；先实现「主窗格 + 副窗格都进会话」的小版本，再评估多窗格。
- **工作量**：大（数天，涉及标签条、会话、焦点仲裁、文件操作分发、双栏联动、休眠策略）。
- **风险**：每个 `BrowserTab` 是一个原生 `ExplorerBrowser` COM 视图，多窗格多标签会放大内存与启动开销（FileTabs 已有 `TabHibernationPolicy` 配额问题，`Models/TabHibernationPolicy.cs:12-17`）；快捷键、拖放、双栏联动、状态栏/文件操作按焦点分发逻辑复杂化。

### P2-9 多窗口支持（`-NewWindow` 思路）

- **是什么**：独立版下所有「新窗口」入口都给 `Process.Start(ProcessPath)` 传 `-NewWindow`，入口处解析该参数跳过「重定向到已有实例」（`Program.cs:78-130`、`NavigationHelpers.cs` 提交 `697111d2`）。
- **为什么值得**：FileTabs 目前是单实例互斥（`App/InstanceMessage.cs:32`，`App/ShellOpenBroker.cs:217-230`），不支持同时开两个独立窗口；Files-max 把「新窗口」做成显式参数，避免和「在已有窗口开新标签」的默认行为混淆。
- **怎么落到 FileTabs**：需要把单实例逻辑从「一个进程一个窗口」改为「一个进程可建多个 MainWindow」，并处理设置/会话文件的并发写与实例消息路由；属于架构级改动。
- **工作量**：大（数天）。
- **风险**：`AppStorage` 单例/缓存、会话落盘、热键/托盘/单实例激活、`IntegrationApi` 管道都需要按窗口隔离，改动面大。

### P2-10 退出期异步续延保护

- **是什么**：自定义 `SynchronizationContext`，`Post` 用 `TryEnqueue` 在调度器关闭时静默丢弃；服务关闭限时等待（`Program.cs:160-193`、`ServerHost.cs:53-73`，提交 `88cf23f0`）。
- **为什么值得**：FileTabs 多处 `async void`/异步回调在窗口关闭后调用 `Dispatcher.BeginInvoke`，多数已有 `IsClosing` 守卫（如 `Views/MainWindow.xaml.cs:346,713,752`、`Controllers/DualPaneController.cs:47`），但不能保证全部路径；Files-max 的 0xC0000409 退出崩溃是真实案例。**FileTabs 是否存在同类崩溃未验证**。
- **怎么落到 FileTabs**：先检查现有异步续延是否有统一的关闭期守卫（可加 `SourceGuardTests` 类静态检查）；必要时安装一个包装的 `SynchronizationContext` 或在 `Dispatcher.BeginInvoke` 包装层统一吞掉 `TaskCanceledException`/关闭期异常。
- **工作量**：小（2–4 小时，若只做包装层）。
- **风险**：过度吞异常会掩盖真实 UI 错误；自定义 `SynchronizationContext` 影响全局调度语义，需要充分测试；无证据前不建议先改。

### P2-11 更新检查节流/强制更新/直连通道

- **是什么**：检查间隔与上次检查时间持久化（`FilesMaxUpdateService.cs:18-19,304-306,341-349`）、支持强制更新（`IsForceUpdate` 为 true 时隐藏「稍后再说」按钮，`:89-94,155-156,207,319`；不支持跳过版本）、私有接口/更新日志走 `UseProxy=false` 直连客户端（`:23-30,228,382`）。
- **为什么值得**：FileTabs 已有 `UpdateService`：`latest.json` 清单 + 下载/启动前 SHA-256 校验 + 跳过此版本（`Services/UpdateService.cs:43-53,192-210,252,333-349`），已经覆盖核心安全要求；Files-max 的增量主要是「自动检查节流持久化」与「特定通道直连」。代理环境下直连是否更稳需实测（未验证）。
- **怎么落到 FileTabs**：如需减少启动时 GitHub 请求，可持久化上次检查时间/间隔（已有 `Skipped` 逻辑可复用）；直连通道按需评估，不要默认绕过用户系统代理。
- **工作量**：小（2–3 小时）。
- **风险**：直连在需要代理的网络环境会失败；节流间隔过长会延迟安全更新提示。

### P2-12 工程规范借鉴（高风险区清单 / interop 封装）

- **是什么**：`AGENTS.md` 列出高风险区（文件操作、Shell 集成、拖放、预览处理器、压缩包、设置持久化、本地化），并要求 native interop 统一走 CsWin32/`LibraryImport`/已有封装、避免随意 `DllImport`/`ComImport`（`AGENTS.md:12,24-29`）。
- **为什么值得**：FileTabs 大量直接 `DllImport`（如 `Services/ShellViewQuery.cs:335+`）与 COM vtable 封装（`Services/ShellViewQuery.cs:424-430`）；统一封装入口与高风险区评审清单能降低回归风险。AOT/裁剪规则（`AGENTS.md:31-36`）对 WPF 项目不适用，不必照搬。
- **怎么落到 FileTabs**：在项目 `AGENTS.md`/评审清单里增加「Shell 互操作高风险区」与「新增 P/Invoke 需集中在 NativeMethods/封装层并带单测」；不改现有代码。
- **工作量**：小（文档/流程）。
- **风险**：无代码风险；过度约束可能增加小改动成本。

### 不直接适用 / 已对齐的项（避免误学）

| Files-max 做法 | 对 FileTabs 的判断 | 依据 |
| --- | --- | --- |
| 快照直接填充文件列表、就地导航、单次 Reset、延迟 250ms 清空、第二次鼠标按下打开文件夹、恢复时关闭 `BringIntoViewOnFocusChange` | FileTabs 主列表是原生 `IExplorerBrowser`，由 Shell 自己绘制和虚拟化，这些针对自绘 WinUI `ListView` 的优化不直接适用 | FileTabs `README.md:24,169`、`Controls/BrowserTab.cs:16-20,26-27` |
| Win11 SVG 通用图标、路径图标 LRU、扩展名图标缓存 | FileTabs 文件图标由原生 Shell 视图提供，标签/书签用 Lucide 图标；只有未来做自绘列表时才有参考价值 | FileTabs `README.md:24`、`README.md:59`；Files-max `GenericFileIconProvider.cs:143-166` |
| Git 集成默认关闭 | FileTabs 自身没有 Git 仓库状态集成；`git` 只出现在目录模板排除项（`Services/FolderTemplateService.cs:79`）与 README 对原生右键菜单的描述（`README.md:26`）。原则一致：FileTabs 扩展开关默认全关（`README.md:68-69`） | FileTabs `Services/FolderTemplateService.cs:79`、`README.md:26,68-69` |
| NativeAOT 独立版、发布裁剪、NSIS 精确卸载文件列表 | FileTabs 是 WPF + ReadyToRun 目录发布 + Inno Setup，卸载日志由 Inno 管理；无需照搬 NSIS 生成脚本。可借鉴的是打包私有钩子隔离与 SHA256 输出（FileTabs 已有 `checksums.sha256`） | FileTabs `publish.ps1:6-9,49-80`、`README.md:82,104-112`；Files-max `build-installer.ps1:18,67-68,111-112` |
| 管理员模式拖放修复 | FileTabs `app.manifest` 未声明提权，拖放由原生 Shell 视图处理；该问题在 FileTabs 未观察到（未验证），不适用 | FileTabs `app.manifest:1-23` |
| 多宫格标题栏布局切换 UI | FileTabs 已有双栏按钮与联动；3–4 宫格见 P2-8，属产品决策 | FileTabs `README.md:60`、`Controllers/DualPaneController.cs:38-60` |

---

## 附：验证边界与未验证项

- 本报告所有 Files-max 行号基于本地浅克隆 `33769d13` 的工作树文件；提交级归属通过 `gh api repos/ghboke/Files-max/commits/<sha>` 查询（2026-12-26）。
- 未构建、未运行 Files-max，也未运行 FileTabs 测试；性能收益均为依据源码机制与注释的推断，未在 FileTabs 上实测，标注「未验证」。
- 未验证项：Files-max 的滚动恢复在 FileTabs 原生 `IExplorerBrowser` 上的具体 API 可行性（P0-1）；FileTabs 是否存在退出期异步续延崩溃（P2-10）；网络直连/代理策略效果（P2-11）；Files-max 构建/安装脚本能否在本机跑通（未执行，只读阅读）。
- 仓库元数据（stars/forks/created/pushed）为查询时刻快照，会随时间变化。
