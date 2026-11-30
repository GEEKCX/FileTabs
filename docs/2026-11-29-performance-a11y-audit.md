# FileTabs 性能与体验审计（2026-11-29）

范围：`net10.0-windows` WPF 多标签文件管理器，源码全量只读审查 + 4 轮聚焦改进。
未改 TargetFramework、未换 WPF-UI 4.3.0 / WindowsAPICodePack-Shell 依赖、未动注册表与开机启动、未 commit。

## 基线（改动前）

构建 `dotnet build FileTabs.csproj` 成功（0 error / 4 个 NU1701 警告，属既有）。
测试 `dotnet test tests/FileTabs.Tests`：**127 passed**。

冷启动 `FILETABS_STARTUP_TRACE=1` 到「导航完成」：

| 里程碑 | 基线 |
| --- | --- |
| first-render | 919.3 ms |
| nav-parse-begin | 983.3 ms |
| nav-parse-end | 1414.5 ms |
| navigation-complete | **1510.5 ms** |

`--bench` quick（5 采样，mean）：`dir_enum_10k` 4.2 / `dir_enum_10k_cached` 0 / `folder_size_200` 19.8 /
`newfolder_collision_100` 8.7 / `fs_meta_stat_5k` 444.7 ms。

## 审计发现（按严重度）

| 严重度 | 类别 | 位置 | 现象 | 根因 | 处置 |
| --- | --- | --- | --- | --- | --- |
| **P1** | 性能-启动关键路径 | `BrowserTab.cs:377`，`MainWindow.xaml.cs:931` | 看到文件内容前要等 431 ms 的 shell 解析，而它排在 277 ms 的视图物化之后 | `StartInitialNavigation` → `ResolveAndNavigateAsync` 才发起解析，与 `tab-materialize` 首尾相接 | **已修（第 1 轮）**：解析提前到 `ActivateTab` 起跑，与物化重叠 |
| **P1** | 性能-UI 阻塞 | `BrowserTab.cs:502`（`NavigateTo`） | 地址栏导航到离线 UNC/慢网络盘时整窗冻结到 SMB 超时 | `NavigateTo` 在 UI 线程同步 `ShellObject.FromParsingName`；首导航特意挪去后台，后续导航漏了同一处理 | 未修（见下「未修复项」，需改签名，风险高于本轮上限） |
| **P2** | 体验-反馈 | `BrowserTab.cs:78,343` + `MainWindow.xaml.cs:706` | 大目录（WinSxS 实测枚举 3417 ms）加载遮罩过早收起，用户对着空白列表等 shell 的「正在处理…」 | `ItemsPresented` 事件**全库无订阅者**；遮罩只挂在 `NavigationCompleted` | 未修（会改变加载体验的既有行为，且需处理空目录永不触发的边界） |
| **P2** | 性能-缓存失效 | `BatchRenamePage.xaml.cs:160,260`、`DirectoryCleanupPage.xaml.cs:190` | 扩展中心批量重命名 / 目录清理后，地址栏补全最长 5 s、状态栏大小最长 30 s 仍显示旧数据 | 这两页直接调 `ShellFileOperations.*`，绕过了 `RunShellOperation` 里的成对 `Invalidate` | **已修（第 2 轮）**：失效下沉到 `ShellFileOperations` 本体 |
| **P2** | 体验-快捷键 | `MainWindow.xaml.cs:4007`（原） | 双栏下焦点在副窗格按 Ctrl+R/F5，刷的是主窗格 | R/F5 分支写死 `_active`，而副窗格 `ShellShortcutRequested` 也汇到同一入口 | **已修（第 3 轮）**：改走 `RefreshFocused()` |
| **P2** | 体验-可访问性 | `MainWindow.xaml` 全文 | 图标按钮在读屏/语音里报空名 | 全文件 0 处 `AutomationProperties.Name`，WPF 不把 ToolTip 映射为 UIA Name | **已修（第 4 轮）**：26 个按钮补齐 |
| P2 | 体验-错误提示 | `MainWindow.xaml.cs:1832` | 导航失败弹英文 HRESULT 原文（`The system cannot find... (0x80070002)`），不含路径 | `NavigateActive` catch 直出 `ex.Message`，标题还是英文 `Navigate failed` | 未修（文案改动建议与本地化方向一起定） |
| P2 | 体验-反馈 | `MainWindow.xaml.cs:3353` | 选中超大文件夹后状态栏「计算大小中…」在 15 s 后永久停留 | 轮询固定 100×150 ms，跑完既不回退文案也不隐藏 | 未修（需同时决定是否给 `BeginCompute` 加取消） |
| P3 | 体验-快捷键 | `MainWindow.xaml.cs:3917` | 焦点在 WPF 控件上时 F5 无效，但工具栏 ToolTip 承诺了「刷新 (F5)」 | `OnPreviewKeyDown` 只处理 Alt 系与纯 Ctrl，无修饰键 F5 不在任何链路 | **已修（第 3 轮附带）** |
| P3 | 性能-启动 | `DropPointManager.cs:173` | 启动时 UI 线程同步提取 exe 图标 | `Icon.ExtractAssociatedIcon` 同步调用 | 未修（收益约 10–40 ms，低于本轮价值门槛） |
| P3 | 性能-UI 阻塞 | `MainWindow.xaml.cs:4623` | 历史面板含 shell GUID 位置时每行首绑在 UI 线程解析一次 | `RecentLocationDisplay.DisplayTitle` 惰性触发 `FromParsingName` | 未修（盘符路径已快返，仅 GUID 行有成本） |

### 明确「未发现」的方向

`Dispatcher.Invoke` 同步调用 0 处；UI 线程 `Thread.Sleep` 0 处（仅 `ExplorerCaptureService.cs:235` 后台重试，合法）；
文件列表图标无逐项提取（由 shell 渲染）；WPF 列表虚拟化未缺失；`ThemeApplied` 已退订；
两个静态缓存均有 2000 上限 + TTL；`ShellSubclassOwners` 在 `HandleDestroyed`/`Dispose` 清理；
启动时不同步枚举目录（`RestoreSession` 只建元数据标签）。

## 已修复项与实测

### 第 1 轮 — 启动解析与视图物化重叠

改 `BrowserTab`：新增 `PrewarmNavigation()` / `ParseShellLocationAsync()` / `ClearPrewarm()`，
`ResolveAndNavigateAsync` 命中预热直接复用；`ActivateTab` 在 `BeginInvoke(EnsureTabMaterialized)` **之前**发起预热。
解析失败返回 `null` 而非抛出，避免无人 `await` 的故障 Task 变成 `UnobservedTaskException`。

5 次冷启动采样（每次独立 scratch profile）：

| run | first-render | nav-parse-reuse | nav-parse-end | navigation-complete |
| --- | --- | --- | --- | --- |
| 1 | 858.5 | 898.8 | 1008.1 | 1100.7 |
| 2 | 902.7 | 948.9 | 1077.3 | 1170.5 |
| 3 | 915.3 | 958.8 | 1121.5 | 1215.1 |
| 4 | 884.6 | 923.6 | 1063.8 | 1151.2 |
| 5 | 894.3 | 938.5 | 1099.4 | 1198.3 |

中位数 **1170.5 ms**，相比基线 1510.5 ms **减少 340 ms（−22.5%）**。
`nav-parse-reuse` 紧贴 `first-render`，证明解析已与物化并行，不再串行追加在关键路径上。

### 第 2 轮 — 缓存失效下沉

`ShellFileOperations` 新增私有 `InvalidateReadCaches()`，在 `Rename` 与 `Run`（覆盖 copy/move/delete）
的 `PerformOperations` 成功且未 abort 之后调用；`MainWindow.RunShellOperation` 里重复的两次 `Invalidate` 删除。
新增回归测试 `RenameDropsCachedListingAndFolderSize`（真实 STA rename 后断言两个缓存条目消失）。

测试：**128 passed**。

### 第 3 轮 — 刷新作用于焦点窗格

`HandleWindowShortcut` 的 R/F5 分支由写死 `_active` 改为 `RefreshFocused()`
（= `DualPaneLogic.ResolveFocusedTab`）；`OnPreviewKeyDown` 补 `F5 + 无修饰键` 分支，
修复焦点在 WPF 工具栏/书签栏时 F5 落空。

### 第 4 轮 — 可访问名

`MainWindow.xaml` 给 26 个带 ToolTip 的按钮注入 `AutomationProperties.Name`（值与 ToolTip 同文案，
下划线按 UIA 访问键语义剔除），另补 `MenuButton` 与 `ExtensionsButton`。

UI Automation 实测（同一进程、同一时刻枚举所有 Button 后代）：

| | 有名称 | 无名 |
| --- | --- | --- |
| 改动前 | 4 / 29 | **25** |
| 改动后 | **26 / 29** | 3 |

剩余 3 个是 WPF-UI 自带的 `TitleBarMinimizeButton` / `TitleBarMaximizeButton` / `TitleBarCloseButton`，
由框架提供、不在本项目 XAML 内，未强行覆盖。

## 核心流程验收（真实窗口驱动）

通过 UI Automation + `SendInput` 真鼠标点击驱动运行中的实例（scratch profile，未触碰用户数据）：

| 流程 | 证据 |
| --- | --- |
| 启动并浏览目录 | 导航到 `src`，地址栏显示路径、行内计数「3 个项目」 |
| 切双栏 | UIA 调用「双栏视图」按钮成功；左栏 `src`（sub / renamed.txt / b.txt），右栏此电脑盘符列表 |
| 重命名 | 选中 `a.txt` → 调「重命名」→ `RenameBox` 置值 → Enter；磁盘 `a.txt` → `renamed.txt`，列表同步更新、计数仍为 3 |
| 删除 | 选中 `b.txt` → 调「删除到回收站」；磁盘 `b.txt` 消失，应用存活 |
| 复制/粘贴 | 选中 `renamed.txt` → 「复制」→ 右栏导航至 `dst` → 「粘贴」；磁盘 `dst\renamed.txt` 出现 |

全程无崩溃，`app.log` 干净（仅正常的 capture/droppoint 记录）。

## 未修复项与理由

1. **`NavigateTo` 的 UI 线程同步 `FromParsingName`**（P1）。修它要把 `NavigateTo` 改成 async 续接，
   影响 5 个调用点（`MainWindow.xaml.cs:830/901/1211/1268/1823`）的异常语义与 `_isNavigating` 时序。
   第 3 轮上限内做这个改动，风险高于收益；建议单独立一轮，配合 `generation` 竞态测试。
2. **`ItemsPresented` 接线**（P2）。需要处理「空目录永不触发」与「导航失败」两个边界，
   且会改变用户已经习惯的加载节奏，属体验行为变更。
3. **导航失败文案本地化**（P2）。单改一处会与其余英文标题不一致，应整体定文案口径。
4. **文件夹大小轮询超时文案**（P2）。需同时决定 `FolderSizeCache.BeginCompute` 是否加 `CancellationToken`。
5. **托盘图标异步提取**（P3）。收益 10–40 ms，低于本轮价值门槛。

## 需用户确认的方向性改动

1. **后台标签休眠**：目前每个物化过的标签常驻一个 `ExplorerBrowser` HWND 直到关闭（无泄漏，增量随标签数线性）。
   若改为后台超时拆视图、激活重建，会丢失后台标签的滚动位置与选中态 —— 交互范式变化。
2. **首帧 <600 ms 的激进拆分**：XAML 解析 231 ms + 首次布局 160 ms。要把首帧不可见块
   （`SearchResultsPanel` / 历史面板 / `SplitPaneHost`）改成按需构建，涉及结构重排。
3. **应用内长操作进度条**：当前依赖 shell 自带进度对话框（含取消），改成应用内进度属交互范式变更。

## 无法验证的项

| 项 | 缺什么 |
| --- | --- |
| `FromParsingName` 431 ms 的内部分解（SHParseDisplayName vs CodePack 包装 vs shell32 首次初始化） | 需 ETW/xperf 或子打点；本轮优化不依赖该答案 |
| XAML 231 ms 中各子树占比 | 需 WPF Performance Suite / VS 诊断 |
| 每开一个标签的内存增量 | 需运行时工作集采样 |
| 深色主题实际渲染对比度 | 代码侧核算达标（约 10:1 / 5:1），需截图取色确认 |
| `--bench` 绝对值的跨时段可比性 | 见下「bench 说明」 |

## bench 说明（重要）

改动后复测 `--bench` quick，全部维度约为基线的 1.7–2.0 倍（`fs_meta_stat_5k` 445 → 778 ms）。
为排除自身改动影响，用 `git stash` 暂存全部改动、在原版代码上**同一时段**复测：
原版同样为 `fs_meta_stat_5k` 888.8 ms、`dir_enum_10k` 7.2 ms —— **与本轮改动无关，是机器负载整体上升**
（造数据的 `setup_ms` 同步翻倍，而 `BenchCommand.cs` 未被修改）。故 bench 只用于验证「未引入额外回归」，不用于跨时段比较绝对值。

## 后续闭环（2026-11-30 / v1.5.1）

上表「未修复项」中的性能条目已在 v1.5.1 全部闭环，并额外解决了一批深层瓶颈：

- **#1 `NavigateTo` 同步 `FromParsingName`**：已改为 `BrowserTab.NavigateToAsync`（及 `RenavigateCurrentLocation` 异步化），带 `_navigationGeneration` 竞态保护与 3 个单元测试覆盖。
- **#4 文件夹大小轮询超时**：`FolderSizeCache` 改为 `FileSystemEnumerable<long>` + 2 并发限流 + `GetOrComputeAsync(CancellationToken)`，状态栏直接 `await` 并取消旧任务，去掉 150 ms 轮询。
- **#5 托盘图标启动同步提取**：前台启动已后移至 `DispatcherPriority.ApplicationIdle`；同时将历史记录读取与注册表迁移移到后台。
- **新增根治项**：新增 `ShellViewQuery` 绕开 `ExplorerBrowser.Items` / `SelectedItems` 的全量 `ShellObject` 物化；内联 29 个 Lucide 图标移除 7.87 MB `MahApps.Metro.IconPacks.Lucide`；为 `AppStorage` 启用 JSON Source Generator；`ShellSubclassProc` 补齐 `WM_NCDESTROY` 句柄清理；`ExplorerCaptureService` 加 `WINEVENT_SKIPOWNPROCESS` 与 `stackalloc`。
- **单文件 R2R 复测中位数**（3 次独立隔离 profile）：`first-render` **687.4 ms**，`navigation-complete` **1045.4 ms**（相比原始基线 1510.5 ms 累计减少 **465 ms / −30.8%**）；测试 **126 passed**。
