# Changelog

All notable changes to this project are documented here.

The format is based on [Keep a Changelog](https://keepachangelog.com/en/1.1.0/),
and this project adheres to
[Semantic Versioning](https://semver.org/spec/v2.0.0.html). The project is
[MIT licensed](./LICENSE).

## [Unreleased]

### Added

- **Chrome 式快捷键**：新增 `Ctrl+1…9` 直达标签、`Ctrl+Shift+PgUp/PgDn` 移动标签、`Ctrl+Shift+A` 搜索标签、`Ctrl+D` / `Ctrl+Shift+D` / `Ctrl+Shift+B` / `Ctrl+Shift+O` 书签操作、`Alt+Home` 回主页、`Alt+D` / `Ctrl+E` / `Ctrl+K` / `Ctrl+F4` 等备用按键、`F6` 切换焦点、`Alt+F` 打开菜单、`Ctrl+Shift+W` 关闭窗口，以及地址栏内 `Alt+Enter` 在新标签打开。
- 新增 `Ctrl+Enter` 在新标签打开选中文件夹、`Ctrl+Shift+K` 复制标签、`Ctrl+=` / `Ctrl+-` / `Ctrl+0` 调整图标大小、`Alt+P` / `Alt+Shift+P` / `Ctrl+B` 开关窗格、`Ctrl+Shift+S` 开关双栏、`Alt+Shift+C` 复制路径、``Ctrl+` `` 打开终端、`Ctrl+,` 打开设置和 `F1` 查看快捷键。
- 固定标签、关闭其他 / 右侧标签和双栏联动可以自行绑定快捷键；命令面板收录了这些动作。

### Fixed

- 用键盘切换或新建标签、关闭历史记录和搜索后，焦点回到文件列表。
- 焦点在副窗格时，`Ctrl+L` 编辑副窗格的地址栏。
- 内置快速预览窗口按改绑后的快捷键关闭。
- 打开大目录时，加载提示会留到列表出现内容、确认目录为空，或导航失败之后，不再在列表还是空白时提前收起。超大目录枚举超过 3 秒时，也不会因为导航已经完成就收起提示；普通目录最多等 10 秒，虚拟位置最多等 3 秒，超时后直接显示。
- 保存的目录暂时打不开时，会话仍保留原路径，并在状态栏说明已显示“此电脑”；下次启动会再次尝试原位置。过期的导航失败不会改写这个路径。
- 打开位置、复制路径、打开搜索结果和文件操作失败时，改为中文说明，正文带上路径，并提供重试或打开此电脑。
- Everything 返回满 100 条时标明结果被截断；能读到总命中数时写出总数。
- 复制、移动、重命名和拖放到标签时，窗口在操作进行中仍可响应。覆盖确认、取消和撤销仍走系统文件操作。在覆盖确认或进度框里取消后不再弹出失败提示。操作进行中退出时会先询问，可以等操作完成后自动退出。
- 地址栏回车、启动路径、书签拖入和驱动器菜单不再在界面线程上同步探测可能断开的路径。
- 本地搜索扫描过程中向已有列表追加结果，不再整表替换，选中项和滚动位置保持稳定。
- 书签改动在后台按最新快照写入，退出时等待落盘；原子写和备份文件保持不变。

### Changed

- 切换标签的默认键改为 `Ctrl+Tab` / `Ctrl+Shift+Tab`，原来的 `Ctrl+←` / `Ctrl+→` 仍可使用。`Ctrl+D` 改为添加书签，删除文件用 `Delete`。`Ctrl+H` 再按一次关闭历史记录。
- 设置页的快捷键按类别分组，显示备用按键和固定按键，支持一键全部恢复默认；可绑定的组合扩展到数字、符号和功能键。菜单和工具栏提示显示当前绑定。
- 快速预览优先调用本机运行中的 QuickLook，在文件列表里按空格或 `Ctrl+Q` 即可打开，切换选中项时预览跟随，按 `Esc` 或回车关闭。QuickLook 未运行或调用失败时自动改用内置预览；云端占位文件仍走内置预览，不会触发下载。
- 批量重命名和撤销合并为一次系统文件操作提交，部分失败仍逐项报告。
- 一次删除多项时，快速回收站对每个磁盘只校验一次回收站内容和配额。
- 本地搜索并行读取目录，并在 30 秒内复用已扫描的内容；目录里有增删改名、执行文件操作或刷新后会重新扫描。
- 文件夹大小统计改为并行扫描；切换选择后，没人再等待的统计会停止。
- 搜索结果面板、历史记录抽屉和双栏在首次打开时才创建。上次退出时开着双栏，启动后仍会恢复双栏。

## [1.8.0] - 2026-12-26

### Added

- **只读 MCP stdio 服务（`--mcp-stdio`）**：基于 `System.Text.Json` 零依赖实现 `FileTabs.exe --mcp-stdio`（UTF-8 无 BOM NDJSON JSON-RPC 2.0），默认关闭（`EnableMcpServer`）；可在「设置 → 系统集成 → AI 与 MCP 集成」中开启（每次工具调用实时读取开关）并一键复制标准 `mcpServers` 配置。暴露 `get_state`、`list_commands`、`open_path`、`run_command` 四个纯只读/导航工具，不含任何文件系统写操作。详见 docs/integration.md。
- **VirusTotal 发布扫描与排障文档**：新增 `.github/workflows/virustotal.yml` 并在 `release.yml` 发布完成后自动调用（未配置 `VT_API_KEY` 时优雅跳过）；在 README 中英文版补充 VirusTotal 徽章、杀软误删 `FileTabs.exe` 后的精确 PowerShell 恢复命令，以及 Listary / Quicker / ALTRun / Everything 启动器协作排障表。

### Changed

- 设置页性能分组文案改为中性表述：导航与标题由「低端电脑 / 性能」改为「性能」，总开关由「低端电脑模式」改为「性能优先模式」，分组说明改为「减少动画与后台开销，适合配置较低的电脑。」，下拉推荐项标注由「低端建议」改为「低配建议」。

## [1.7.8] - 2026-12-26

### Added

- **低端电脑 / 性能设置**：设置新增「低端电脑 / 性能」分组，含「低端电脑模式」一键预设总开关 + 18 个独立设置项（共 19 个 settings.json key），覆盖面板精简、活视图上限、休眠阈值、文件夹大小自动统计、缩略图视图、悬停预取、地址补全、滚轮切视图、动画与阴影、分层弹窗、Everything 探测时机、本地搜索上限/时间预算/进度节流、壳层主题重发与重绘方式。详见 docs/low-end-pc-optimization.md。

### Changed

- 面包屑折叠算法按行为规格重写为独立实现，移除第三方源码引用，行为不变。

## [1.7.7] - 2026-12-21

### Fixed

- **桌面双击文件夹打开 VLC 等其他程序**：`Directory` / `Drive` 的 `open` 动词若带有 `ProgrammaticAccessOnly` 值，交互式 Shell 在解析默认动词时会跳过它，落到第一个可见动词（本机为 VLC 的「添加到播放列表」）。现在安装与启动升级会移除该值并保留备份供卸载还原，同时 `IsInstalled` 检测到该值时触发自修复。

## [1.7.6] - 2026-12-21

### Fixed

- **桌面双击文件夹先闪出原生资源管理器（#2）**：`Directory` / `Drive` 的默认打开动词改为 `open`，命令指向 `"FileTabs.exe" --shell-open "%1"`；`Folder\shell\open` 保持原样不动，控制面板等虚拟目录继续走系统原生逻辑。`--shell-open` 在 WPF 启动前先用隐藏窗口向 `IShellWindows` 瞬态注册浏览器桩（`IWebBrowserApp` / `IShellBrowser` / `IShellView`）：普通双击握手约 45ms 后直接通知运行中的 FileTabs 打开标签，全程不再创建原生资源管理器窗口；外部软件的「在文件夹中显示」（`SHOpenFolderAndSelectItems`）在握手窗口内回调 `IShellView::SelectItem` 时解析出选中项并转交主实例，高亮不再丢失，也不再返回 `E_ABORT`。旧版已开启重定向的安装启动时自动平滑升级。
- **仍需窗口接管的场景闪现 / 缩放晃动（#2）**：`ExplorerCaptureService` 新增 `EVENT_OBJECT_CREATE` 钩子，在桌面 `explorer.exe` 创建子窗口 `ShellTabWindowClass` 时（早于顶层 `CabinetWClass` 显示约 50–200ms）提前给尚未显示的顶层窗口设置全透明（`WS_EX_LAYERED` + `Alpha=0`）、隐藏任务栏按钮，并用 `DWMWA_TRANSITIONS_FORCEDISABLED` 关闭 Win11 弹出缩放过渡动画；控制面板归还窗口或停止接管时精确还原原始扩展样式。

## [1.7.5] - 2026-12-21

### Fixed

- **从外部软件 / 资源管理器打开后 FileTabs 不在最前台**：外部软件触发的重定向第二实例、`--api open` 与原生 Explorer 接管路径原先只做一次 `Activate()` 或用 AttachThreadInput 直接 `SetForegroundWindow`，在前台锁仍由发起程序持有（管理员进程或现代应用时 UIPI 拒绝输入队列附加）的情况下被系统静默拒绝，窗口只在任务栏闪烁，需要手动点任务栏切回。现在第二实例与 `--api open` 进程先调用 `AllowSetForegroundWindow` 把前台权限转交运行中的实例；主窗口改用新的 `ForegroundActivation.BringToForeground`，按「输入队列附加 → Alt 解锁前台锁 → SwitchToThisWindow」逐级兜底并用 `GetForegroundWindow` 读回确认；同时修复了静默启动设置 `ShowActivated=false` 后从未还原、导致后续重新 `Show()` 的窗口不自动激活的问题。
- **收藏夹菜单悬浮闪烁、子菜单错位**：一级卡片与二级子菜单拆成两个 `StaysOpen=True` 的独立 Popup，一级内容尺寸保持恒定，悬停切换不再触发 WPF 重定位；子菜单以悬停行为锚点向右展开，靠边由系统自动翻转；点击外部、切换窗口、拖动/最大化以及原生 shell 鼠标按下都会收起菜单，并取消未触发的延迟展开。
- **开机自启（静默启动）在保存最大化布局时崩溃**：`ShowActivated=false` 与 `WindowState=Maximized` 同时 `Show()` 会抛 `InvalidOperationException`，导致登录自启弹出报错。现在静默启动先以 `Normal` 状态创建并隐藏窗口，再恢复最大化；同时避免未布局时用 0 宽度覆盖正常窗口尺寸记录。

## [1.7.4] - 2026-12-20

### Fixed

- **长时间未使用的标签切回时等待数秒（#4）**：后台标签休眠原来只要标签不在「最近 3 个」里、空闲满 2 分钟就拆掉原生 shell 视图，切回时从零重建（本机实测约 0.5 秒，工作集被空闲瘦身修剪后约 1.4 秒，慢机器可达数秒）。现在改为配额制：**最近使用的最多 8 个标签始终保留视图**，只有超出配额且空闲最久的标签才会休眠，几个标签的常规场景切回零等待；另外指针在休眠标签上停留约 0.2 秒即后台预取重建视图，点击切回时通常已就绪。

## [1.7.3] - 2026-12-19

### Fixed

- **选中文件高亮消失**：`ThemeManager.ApplyShellTheme` 不再对 `SHELLDLL_DefView` 调用 `SetWindowTheme`（它承载文件列表，重设主题会让 DirectUI 列表不再绘制选中行底色；选中状态本身仍正常）。其余外层框架节点继续同步主题并刷新，保留底部状态栏修复。
- **底部状态栏深浅色切换残留**：同步应用 shell 子窗口主题并对相关 DirectUI 节点发送主题变更通知、强制重绘。

## [1.7.2] - 2026-12-19

### Added

- **终端类型新增 Herdr**：设置 → 标签页与浏览的终端下拉框加入 Herdr 选项，优先启动 `%LOCALAPPDATA%\Programs\herdr-app\herdr-app.exe`，找不到时回退到 Windows Terminal / 命令提示符。

### Fixed

- **运行时深色切回浅色后文件列表仍是深色（1.7.1 的修复不彻底）**：进程级 preferred app mode 只在 shell 新建视图时读取，旧 `ExplorerBrowser` 实例里重新导航仍按旧模式绘制。现在有效深浅变化时把各标签的原生视图整体拆掉重建（后台标签休眠、激活标签重建），副窗格走新的 `RebuildSecondaryForTheme`，并在 `ThemeManager.Apply` 补调 `RefreshImmersiveColorPolicyState` 刷新系统配色策略缓存。

### Changed

- **设置页「数据与更新」并入「关于」**：左侧导航去掉独立分类，数据目录、备份恢复、更新检查与自动更新开关改在「关于」页内作为子分区展示。

## [1.7.1] - 2026-12-19

### Added

- **设置页「扩展」分类与外部工具检测**：设置页列出全部内置扩展开关（默认关闭），确认后写回设置并同步工具栏与生命周期；系统集成区块新增外部工具小节，检测 Everything（运行中 / 已安装未运行 / 未找到）与 NekoDrop 安装路径，未检测到时提供下载页入口。

### Fixed

- **选中文件后工具栏剪切 / 复制 / 删除 / 重命名按钮一直是灰的**（#3）：`IShellItem::GetAttributes` 对文件（同时请求 `SFGAO_FOLDER` 与 `SFGAO_FILESYSTEM` 时前者不存在）返回 `S_FALSE(1)` 而不是 `S_OK(0)`，旧判定把 `S_FALSE` 当失败跳过该条目，使 `HasAnyFileSystemItem` 恒为 false。现在统一改为按 `hr >= 0` 判定成功。
- **运行时深色切浅色后文件列表仍是深色**：进程级 preferred app mode 只在 shell 新建视图时读取，已建好的 DirectUI 文件列表不会跟着重绘。现在主题实际深浅变化后，各标签会重新导航重建 shell 视图（复用窗格显隐切换的离开再回来链路）；冷启动行为不变。
- **文件夹重定向写入注册表后补充关联变更广播**：`NativeRedirect` 的安装 / 卸载 / 还原在改完注册表后调用 `SHChangeNotify(SHCNE_ASSOCCHANGED)`，让资源管理器刷新文件关联缓存。

### Changed

- **设置页系统集成说明补充**（#2）：注明「双击文件夹 / 驱动器时用 FileTabs 打开」保留系统默认动词（不破坏外部软件「在文件夹中显示」的选中高亮），在 Win11 上桌面双击仍会先拉起原生窗口再被接管、可能一闪而过；`NativeRedirect` 注释补充 Win11 25H2 动词解析说明。

## [1.7.0] - 2026-12-19

### Added

- **文件列表空白处双击收藏夹菜单**：在文件列表空白区域双击弹出 Listary 式菜单，提供快速访问 / 此电脑 / 我的文档 / 历史记录 / 当前打开的文件夹 / PowerShell / 命令 / 选项 8 个入口，可在 设置 → 标签页与浏览 →「在文件列表空白处双击弹出收藏夹菜单」关闭。
- **NekoDrop 互传扩展**：在扩展开关中心新增「NekoDrop 互传」内置入口，开启后点击工具栏按钮或扩展中心「打开」即启动本机原生 [NekoDrop](https://github.com/zheznanohana/nekodrop)：当前有选中的文件或文件夹时通过 `nekodrop.exe --send` 交给它发送，没有选中项时直接打开主界面；自动从运行进程、卸载注册表、App Paths、常见安装目录和 PATH 定位 NekoDrop，未安装时提示并可打开下载页面。
- **设置页「关于」新增 GitHub 仓库与问题反馈入口**：可直接打开 GitHub 仓库，或到 GitHub Issues 提交问题与建议；两处地址同时以文本形式展示，便于核对。

### Changed

- **设置页布局重构**：改为 Win11 风格左侧导航 + 右侧内容，保留原有 `x:Name` 与「确定才写入」语义。
- **设置页视觉与可访问性**：行标题字号提升到 14px 拉开层级；左侧导航项与普通按钮补上键盘焦点描边，设置页按钮重新进入 Tab 序列；导航项、开关与下拉框补齐无障碍名称；新标签页路径输入框改为自适应宽度，窄窗口下不再挤压标题列；快捷键提示与路径错误提示改用主题资源颜色，深浅主题对比度一致。
- **保存工作区对话框**：改用 `InputDialog` 替换原先由 `SessionCoordinator` 纯代码拼接的灰白弹窗。
- **设置页关闭前确认未保存更改**：点右上角关闭或 Alt+F4 时，若有未保存的改动会先确认是否放弃；「确定」照常保存，「取消」直接放弃，不再二次追问。

### Removed

- **移除「过滤当前目录」功能**：删除工具栏按钮、`Ctrl+Shift+F` 快捷键、结果浮条与结果列表、`DirectoryFilterController` / `DirectoryFilterLogic` 及相关测试，并清理 README、NOTES 与 IntegrationApi 中的相关文案和快照字段。

## [1.6.9] - 2026-12-18

### Added

- **双栏视图视觉改版**：分割条空闲时只显示一条 1px 居中细线，鼠标悬停时整条高亮、显示 `SizeWE` 光标与居中抓手，拖动期间保持高亮；活动窗格顶部加 2px 强调色边线，非活动窗格边框与导航栏降低对比度，焦点切换即时跟随。副窗格不再重复整棵原生导航树（快速访问 / 此电脑 / 网络），只保留顶部精简导航栏（后退 / 前进 / 向上 / 刷新 + 路径）。同时去掉每个窗格原生 shell 宿主窗口的 1px 深色边框。
- **按窗口宽度自适应的双栏布局**：窗口窄于 760px 时双栏自动折叠成单栏——只显示主窗格，副窗格隐藏但不销毁，拉宽后自动恢复；折叠阈值 740px、恢复阈值 780px（40px 滞回防抖），折叠/恢复不改已保存的副窗格宽度比例。折叠时主窗格的原生导航树也临时收起，内容区占满整窗，展宽后按设置恢复；状态栏提示「窗口较窄，副窗格已折叠」，双栏开关保持选中。搜索面板的宽度按「双栏当前是否真的在显示」计算。
- **双栏时临时隐藏预览 / 详细信息窗格**：两栏实际都在显示时，两个窗格的原生预览 / 详细信息窗格强制隐藏，退出双栏（或窄窗自动折叠回单栏）后按用户原设置恢复，不修改 `settings.json`。
- **设置项「双栏时暂时隐藏书签栏」**（`HideBookmarkBarInDualPane`，默认开启）：双栏两栏都显示时临时收起书签栏，不改「显示书签栏」的原始设置，退出双栏自动恢复；在设置窗口改完立即生效，无需重启。旧配置文件没有该字段时按开启处理。

## [1.6.8] - 2026-12-17

### Fixed

- **快速回收站删除大目录时界面卡死**：快速回收的目录大小统计、回收站配额扫描和现有 `$I` 版本检查原本在 UI 线程同步执行。现在这些工作放到后台线程并支持取消，取消时在任何文件被改动前生效；`DeleteToRecycleBinAsync` 逐个异步处理待删项，不满足条件时回退到 `IFileOperation`，并防止等待期间重复触发删除。同时清理了不再使用的 `RolledBack`/`Unrecoverable` 结果值。
- **设置保存与后台写队列并发**：`AppStorage.SaveSettings` 现在与后台写队列共用 `WriteLock`，不会交错覆盖同一个文件。
- **最近访问列表空元素**：集成接口读取最近访问记录时过滤 `null` 元素，避免配置文件异常时抛空引用。
- **目录大小共享计算竞态**：`FolderSizeCache` 改为先注册唯一任务再启动后台计算，并发请求只执行一次扫描；任务完成时只移除自己注册的那一项，不会误删同一目录的新任务。

## [1.6.7] - 2026-12-17

### Fixed

- **地址栏输入 `\` 或 `/` 崩溃**：只输入根分隔符时去掉分隔符后为空字符串，`KeepDirectoryShape` 越界抛出 `IndexOutOfRangeException`；现在直接解析为当前盘符根目录。
- **回收站删除失败时可能丢文件**：改为先写 `$I` 元数据再移动文件，任一步失败都会清理 `$I` 并保留源文件，不再出现“文件已移走但回收站里找不到”的状态。
- **设置与会话落盘**：JSON 根为 `null` 时按损坏处理并回退 `.bak`；集合属性为 `null` 时加载为空集合；`SaveSession` 走后台写队列保证顺序；写队列泵异常后自动重启；退出、系统关机、安装更新前统一刷新会话与窗口位置；最小化不再覆盖窗口正常位置。
- **快捷键与焦点**：忽略按键自动重复，避免长按方向键/快捷键重复触发；文本框内的左右方向键不再被外壳快捷键抢占；清空快捷键绑定后可以正常保存；设置页快捷键校验与路由能力一致；关闭标签、退出地址栏编辑、关闭筛选面板后焦点回到文件列表。
- **剪贴板与文件操作**：剪切移动成功后清空剪贴板并刷新粘贴按钮；关闭重命名弹窗后清除书签重命名的旧目标；打开终端不再对 UNC 路径做同步 `Directory.Exists`；双栏第二窗格创建失败时回滚可见性；批量重命名占位符单遍替换，文件名本身含 `{序号}` 等文本时不会被二次展开。
- **历史导航、搜索与缓存**：历史导航恢复限制重试次数并处理导航失败回滚；关闭搜索面板时取消在途搜索与本地搜索；共享目录大小/列表缓存不再被单个调用方的取消令牌污染；数据恢复期间暂停设置写入，取消恢复后恢复。
- **启动与后台任务**：崩溃处理器在创建主窗口前注册；单实例管道服务循环捕获异常并退避重试；退出期间不再触发更新检查。

## [1.6.6] - 2026-12-16

### Fixed

- **Ctrl+C / Ctrl+V 复制粘贴间歇性失效**：`BrowserTab.FocusShellView()` 枚举子窗口时命中的是外层 `DirectUIHWND`（浏览器框架，含导航窗格），而不是 `SHELLDLL_DefView` 之下的内层 `DirectUIHWND`（文件列表）；焦点落在框架窗口时 shell 会吞掉按键，点击工具栏按钮、外部软件定位文件或导航后按 Win 默认快捷键复制粘贴没有任何反应。现在新增 `ShellFocusTarget` 按窗口树层级优先选内层文件列表窗口，内层不存在时才回退外层与宿主 HWND。
- **外部软件定位文件不选中/重复重试**：`ShellViewQuery.INativeFolderView` 的 COM vtable 缺少 `GetSelectionMarkedItem`、`GetFocusedItem`、`GetItemPosition` 三个槽位，`TrySelectItemByPath` 实际调用到了 `GetAutoArrange`，导致定位后文件未被选中并触发日志中的 `Reveal gave up after 10 retries`。已按 `IFolderView` 完整顺序修正 vtable 并改调 `SelectAndPositionItems`。

## [1.6.5] - 2026-12-15

### Added

- **关闭主窗口时隐藏到系统托盘**：设置页「启动」区块新增 `CloseToTray` 开关（默认关闭）；开启后点击关闭按钮仅隐藏窗口并保留后台常驻与资源管理器接管，托盘右键「退出 FileTabs」与 Windows 关机/注销均正常放行并落盘会话；若最后一个标签被关闭后从托盘唤起，自动补开默认新标签。
- **外部软件定位文件高亮与 `/select` 命令行支持**：接管原生资源管理器窗口时保留单个目标文件选中态，复用 `ShellViewQuery.TrySelectItemByPath` 在标签页内自动选中、聚焦并滚动到该文件；命令行与单实例管道同步支持 `/select,"<file>"` 及直接传入文件路径。
- **后台标签休眠**：非活动超过 2 分钟且不在最近 3 个里的标签释放原生 shell 视图，再次激活时自动重建；8 标签场景实测释放约 8–17MB 工作集（取决于 GC 时机）。滚动位置、选中项与导航历史不保留。

### Fixed

- **外部软件「在资源管理器中打开」先弹原生窗口并卡顿数秒**：重构 `ExplorerCaptureService`——新增 `EVENT_SYSTEM_FOREGROUND` / `EVENT_OBJECT_UNCLOAKED` 三钩子在解析期间持续压制二次弹出、改用预热复用 `Shell.Application` 的专用 STA 线程与渐进退避轮询、识别到单选文件 0 宽限早停并提前发送 `WM_CLOSE`；同时补齐后台接管前景置顶与高优标签激活调度，并修复 `ShellViewQuery.ILFindLastID` 误从 `shlwapi.dll` 导入导致选中文件抛出 `EntryPointNotFoundException` 的缺陷。
- Windows 10 下系统浅色 + 应用深色时，内嵌 shell 文件列表仍为浅色：改用 `ForceDark` / `ForceLight` 固定进程主题，不再依赖 `AllowDark`。
- 窗口最小化时空闲瘦身不触发：WPF 最小化仍报告 `IsVisible=true`，现在同时监听 `StateChanged`。

## [1.6.4] - 2026-12-07

### Added

- **搜索筛选新增「程序」分类**：地址栏右侧搜索面板新增「程序」类型芯片，使用与 Everything 官方「可执行文件」筛选一致的扩展名集合（`bat;cmd;exe;msi;msp;scr`），Everything 检索与本地目录回退搜索共用同一规则。

### Changed

- **中英文 README 与展示素材更新**：补齐双栏截图、功能轮播动图 `demo.gif`、Win11 原生资源管理器对比说明以及 Windows SmartScreen 安全提示。

## [1.6.3] - 2026-12-05

### Fixed

- **深色模式文件列表仍为白底**：文件列表是 shell 视图在创建窗口句柄时读取进程级深色模式的，而原来设置得太晚（在句柄已存在之后），无法重绘已建好的列表。现在把进程级模式提前到主窗口构造期间、任何资源管理器视图创建之前生效。
- **搜索栏与地址栏配色不一致**：同一行的两个输入框，地址栏是蓝灰主题色，搜索栏却回落到 WPF-UI 的默认中性灰。现在搜索栏跟随地址栏配色，并随主题切换同步。
- **安装包构建失败**：CI 使用的 Inno Setup 只自带英文语言包，缺少简体中文语言文件导致编译中断。现在把官方简体中文语言包随仓库提交，中英双语向导可正常构建。

## [1.6.2] - 2026-12-05

### Added

- **窗口逻辑分层**：主窗口的业务逻辑拆成 12 个独立 Controller，主窗口显著瘦身并有测试守护。
- **统一地址栏**：命令、搜索与路径导航走同一套分类器；没有 Everything 时自动回退到本地目录搜索。
- **自动更新安全校验**：更新器从 `latest.json` 读取版本并按 SHA-256 校验安装包后才启动；安装包提供中英双语向导。
- **标签驱动发布流水线**：推送 `v*` 标签自动构建便携版、安装包、校验和与 WinGet 清单。

### Fixed

- 更新入口与批处理脚本中的路径处理加强，避免不可信版本字符串造成路径穿越。
- 下载完成到启动之间重新校验哈希，防止临时目录中的文件被替换。

## [1.6.1] - 2026-12-04

### Added

- **扩展开关中心**：工具栏右上角「扩展」改为下拉开关面板，6 个内置扩展（目录模板、批量重命名、目录清单、目录清理、DropPoint、QuickLook）默认全部关闭；开启后图标出现在「双栏视图」前方，开关状态持久化到 `settings.json`。
- **独立插件窗口**：4 个工具类扩展改为统一的非模态单实例小窗（`ExtensionHostWindow`），可一边对照文件列表一边操作；DropPoint 与 QuickLook 收编进同一套开关与命令面板检索。
- **窄窗口扩展溢出**：工具栏可用宽度不足时，超出部分的扩展图标折叠进 `»` 菜单，不挤压「双栏视图」和右侧系统按钮。

### Changed

- 扩展生命周期统一收口：`Ctrl+Q` / QuickLook 菜单项随开关启停；关闭 DropPoint 会立即注销 `Shift+CapsLock` 热键并隐藏托盘中转点，常驻托盘图标仍保留用于找回主窗口。
- 设置页移除重复的「启用拖放中转」开关，改为指向扩展开关中心的提示。
- 命令面板只列已启用的扩展，关闭后立即从检索结果消失。

## [1.6.0] - 2026-12-04

### Added

- **命令面板**：统一入口聚合窗口命令、扩展、工作区、标签与最近访问，键盘即可检索执行。
- **快速回收**：满足条件的删除直接原子搬入回收站并写好 `$I`，大批量删除显著提速；不满足条件时回退到 `IFileOperation`，失败场景可回滚。
- **双栏联动（同步浏览）**：可开关的跟随导航，用「预期导航」槽防止两栏互相跟随产生回环。
- **集成 API（v1，命名管道）**：外部程序可读取窗口状态快照、按命令驱动 FileTabs，协议与用法见 `docs/integration.md`。
- **OneDrive 云端占位防护**：识别 `RECALL_ON_OPEN` / `RECALL_ON_DATA_ACCESS` / `OFFLINE` 属性，避免预览或遍历时误触发按需下载。
- **后台 IO 降优先级**：文件夹大小等后台扫描期间把线程降为 `THREAD_MODE_BACKGROUND`，结束严格配对恢复，减少前台卡顿。
- **安装版改用目录发布**：`publish.ps1` 新增 `-Target Installer`，安装包直接打包 ReadyToRun 目录，省掉单文件版每次冷启动的自解压开销。

### Changed

- **快速预览（Quick Look）重构**：加载逻辑抽离为 `QuickLookLoader`，图片按显示尺寸解码、文本按 BOM 正确解码，云端占位文件不再被读取。
- 空闲瘦身：窗口隐藏到托盘持续 60 秒后清理补全/大小缓存并归还工作集，重新显示立即取消。

## [1.5.4] - 2026-12-02

### Added

- **快速预览（`Ctrl+Q`）**：选中单个图片或文本文件后打开浮层预览，支持 PNG/JPG/GIF/BMP/WEBP/TIFF 与常见纯文本 / 代码扩展名；大图限制解码宽度，UTF-16 文本按 BOM 解码。
- **双栏互拷**：`Ctrl+Shift+C` / `Ctrl+Shift+M` 把焦点窗格选中项复制 / 移动到另一窗格当前目录；「更多操作」菜单同步提供入口。
- **按文件夹记住视图**：每个文件夹单独记住详细信息 / 列表 / 图标等视图选择，最多 500 条，写入 `settings.json` 的 `FolderViews`；没有记录的文件夹交回 shell 自己的模板。

### Changed

- 原生 shell 视图的快捷键子类化现在区分 Shift：`Ctrl+Shift+C/M` 被窗口接管，普通 `Ctrl+C` 仍完整交给 shell。
- 修复 shell 焦点下 `Ctrl+Shift+T` 等组合解析成 `Shift+...` 的问题，现在按 `Ctrl+Shift` 正确匹配。

## [1.5.3] - 2026-12-02

可配置快捷键：设置页新增「快捷键」区块，全部窗口级快捷键可重新绑定；方向键默认行为调整为与资源管理器一致。

### Added

- **设置页「快捷键」区块**：13 个窗口级动作（新建 / 关闭 / 重开标签、左右切标签、后退 / 前进、历史、搜索、地址栏、工作区、刷新）均可点击后直接按下新组合重新绑定；支持 Esc 取消、Backspace 清除、单项重置与冲突提示。
- **快捷键持久化**：绑定随 `settings.json` 保存，旧配置缺失或损坏的项自动回退默认值；设置确定后立即生效，无需重启。

### Changed

- `Alt+←` / `Alt+→` 默认行为由切换标签改为**当前标签页后退 / 前进**。
- `Ctrl+←` / `Ctrl+→` 默认行为改为**切换到左侧 / 右侧标签页**。
- 原生 Shell 视图、WPF 控件焦点与顶层窗口钩子三条按键路径统一走同一份可配置映射，任意焦点位置行为一致。

### Fixed

- **设置页关于区块 Logo 发虚**：改用 256px PNG 并按显示尺寸解码，替代原先由 WPF 解码 ICO 32px 帧后放大的做法。

## [1.5.2] - 2026-11-30

交互与双栏一致性修复：解决地址栏按钮被遮挡、刷新未走原生 `IShellView.Refresh()`、窄窗口搜索无效及 6 处双栏副窗格遗漏/焦点错位问题。

### Fixed

- **地址栏右侧按钮不再被面包屑遮挡**：将 `AddressTail`（复制路径 / 刷新）移至 `BreadcrumbBar` 与 `AddressBox` 之上并显式设置 `Panel.ZIndex="2"`，修复点击两个按钮时被透明 `BreadcrumbBar` 拦截并误弹地址栏下拉建议的问题。
- **真正走原生 `IShellView.Refresh()` 刷新**：`ShellViewQuery.TryRefreshView` 通过 `IExplorerBrowser.GetCurrentView(IID_IShellView)` 直接调用 `IShellView.Refresh()`，并同步失效当前路径的目录列表与文件夹大小缓存；强制重新枚举文件列表的同时保留滚动位置、不污染导航历史。主/副刷新按钮、F5 / Ctrl+R 与新建文件夹后刷新均走此链路。
- **窄窗口搜索按钮与 `Ctrl+F` 恢复可用**：点击 `SearchToggleButton` 或按 `Ctrl+F` 时先展开被折叠的搜索栏再聚焦选中，失焦且为空时自动恢复折叠。
- **双栏焦点与设置全同步**：
  - 「新建文件夹」改为作用于当前焦点窗格（`FocusedTab`），建完后原生刷新并归还焦点。
  - 副窗格重命名提交后改为刷新焦点窗格并归还焦点。
  - `ForwardKeyToShellView` 改按 `FocusedTab` 转发 `Ctrl+C/X/V/A/Z/Y`，不再写死主窗格。
  - 左右栏焦点切换时同步更新新建/粘贴/文件操作按钮可用态。
  - 副窗格路径栏外包透明 `Border`，点击路径右侧或上下空白区域也可顺滑进入编辑；副窗格后退/前进/上一级/刷新按钮点完归还焦点。
  - 切换深浅主题（含设置弹窗保存）以及侧栏/命令栏/详细信息/预览窗格时，统一作用于所有标签页与副窗格（`AllTabs()`）。

## [1.5.1] - 2026-11-30

全面性能优化：消除大目录与全选 COM 物化卡顿、剥离 7.87 MB 图标程序集并压低冷启动耗时、全链路异步导航与零对象目录扫描。

### Changed

- **轻量 Shell 视图查询（`ShellViewQuery`）**：直接通过 `IFolderView` / `IShellItemArray` / `IShellItem` 执行 O(1) 计数与早停遍历，替换热路径中 `ExplorerBrowser.Items` / `SelectedItems` 的全量 `ShellObject` 物化；选择状态变更由连续 3 次 COM 查询合并为单次快照，`System32`（5,066 项）下 `Ctrl+A` 全选从约 1 秒降至亚毫秒级。
- **冷启动大幅瘦身**：内联 29 个实际使用的 Lucide 矢量路径为零视觉子树自绘控件 `LucideIcon`，移除 7.87 MB 的 `MahApps.Metro.IconPacks.Lucide` / `Core` 依赖；浅色启动跳过重复主题字典覆盖；将托盘图标初始化、DropPoint 启动、注册表维护及历史记录读取移出首帧关键路径；为 `AppStorage` 启用 `System.Text.Json` Source Generator。单文件 R2R 冷启动中位数 `first-render` 降至 **687.4 ms**、`navigation-complete` 降至 **1045.4 ms**（较原始基线缩短 30.8%）。
- **全链路异步导航**：`BrowserTab.NavigateToAsync` 与 `RenavigateCurrentLocation` 移至后台线程解析 `ShellObject.FromParsingName`，配合代际号 `_navigationGeneration` 防止后发先至竞态，访问离线 UNC / 慢网络盘不再冻结 UI；向上按钮直接复用已有 `Parent` 对象；面包屑与历史面板新增 Shell 名称缓存。
- **后台扫盘与缓存优化**：`FolderSizeCache` 改用 `FileSystemEnumerable<long>` 零 `FileInfo` 分配枚举，增加 2 并发限流与可取消支持，状态栏改用 `await` 替代 150 ms 轮询；`FolderSizeCache` 与 `DirectoryListingCache` 改为 O(N) 线性淘汰；地址栏补全增加盘符缓存并改用 `FileSystemEnumerable` 扫描。

### Fixed

- **Shell 子类化句柄清理**：`BrowserTab.ShellSubclassProc` 拦截 `WM_NCDESTROY` 即时调用 `RemoveWindowSubclass` 并移除静态映射，消除长会话导航累积死 HWND 与句柄复用错路由风险。
- **Explorer 窗口捕获钩子降噪**：`ExplorerCaptureService` 增加 `WINEVENT_SKIPOWNPROCESS` 跳过自身进程事件，并以 `stackalloc` 消除高频回调中的 `StringBuilder` 堆分配。

## [1.5.0] - 2026-11-29

视觉设计审计修复：9 项视觉缺陷 + 2 项搜索面板行为改进，全部来自 46 条候选缺陷的对抗验证审核。

### Fixed

- 面包屑分隔符恢复主题跟随：新增 `BreadcrumbSeparatorBrush` 资源键（浅色 `#6E7784` / 深色 `#8A96A3`），替换硬编码颜色；浅色下对比度从 2.64:1 提升到 4.6:1。
- 自定义按钮模板补禁用态：四套 ControlTemplate 各加 `IsEnabled=False` 触发器（透明度 0.4），后退/剪切/删除等按钮禁用时不再与可用状态无差别。
- 书签栏滚动条补深色定义：`ScrollThumbBrush` 加入主题色板（深色 `#5A6A7A`），此前是唯一没有深色值的资源键。
- 文件类书签图标改用主题色，浅色书签栏上不再几乎不可见（原对比度 1.06:1）。
- 面包屑分隔符补悬停反馈，与相邻路径段的悬停底色一致。
- 多标签时标签条可横向滚动（隐藏滚动条），激活/新建标签自动滚入可视区，窄窗口下不再有标签被裁掉。
- 状态栏改为常驻 26px 占位，选中内容淡入淡出，文件列表不再因选中状态跳动。

### Changed

- 双栏视图开关改为 ToggleButton，选中时以强调色填充，开关状态一目了然。
- 搜索触发后立即显示「搜索中…」并打开结果面板，不再有 2 秒无反馈的静默期。
- 搜索结果面板宽度按窗口动态计算：双栏时保留两个窗格的最小宽度，空间不足时面板收缩乃至折叠，窄窗口下不再互相挤压。

界面细节调整：工具栏图标统一为 Lucide 矢量图标，地址栏布局微调。

### Changed

- 全项目工具栏、标签页与扩展中心图标统一替换为 Lucide 矢量图标（`MahApps.Metro.IconPacks.Lucide`）。
  图标由几何数据渲染，不再依赖字体码位，避免个别符号在部分 Windows 字体集里显示为方块。
- 地址栏末端「复制路径」与「刷新」图标放大，按钮点击区域同步增大。
- 双栏视图图标改用 Lucide `Columns2`，保留与其余工具栏图标一致的线性风格。

### Removed

- 移除地址栏右侧的行内项目计数（「N 个项目」）；状态栏的选择计数不受影响。

## [1.4.2] - 2026-11-29

性能与可访问性改进：冷启动提速 22.5%、缓存失效统一、双栏刷新按焦点分发、图标按钮补可访问名。

### Added

- 工具栏 26 个纯图标按钮补齐 `AutomationProperties.Name`（值与 ToolTip 同文案），读屏与语音控制不再报空名；
  UI Automation 实测有名称按钮从 4/29 提升到 26/29（剩余 3 个是 WPF-UI 自带标题栏按钮）。

### Changed

- 首导航的 shell 解析提前到标签激活时起跑，与 ExplorerBrowser 物化并行，不再串行追加在关键路径上。
  5 次冷启动采样中位数 `navigation-complete` 1510.5 → 1170.5 ms（−340 ms，−22.5%）。

### Fixed

- 扩展中心的批量重命名与目录清理不再留下过期缓存：缓存失效从 `RunShellOperation` 下沉到
  `ShellFileOperations` 本体，直接调用该类的路径也会在写操作成功后清空目录列表与文件夹大小缓存。
- 双栏视图下，焦点在副窗格时 Ctrl+R / F5 现在刷新副窗格，而不是固定刷主窗格。
- 焦点落在 WPF 工具栏或书签栏时 F5 不再落空（工具栏 ToolTip 一直承诺「刷新 (F5)」）。

## [1.4.1] - 2026-11-28

稳定性修复与地址栏细节：行内项目计数、面包屑折叠与同级目录跳转，外加双栏开关可见性修复。

### Added

- 地址栏行内常驻显示当前文件夹的项目数，导航和切换标签时自动更新。
- 面包屑路径过长时从中间折叠为「…」，点击展开被隐藏的层级直接跳转；段间 `›` 可点开同级文件夹菜单。

### Fixed

- 修复行内项目计数在后台线程读取 shell COM 对象导致的崩溃（`InvalidComObjectException`），改为 UI 线程读取并兜底所有异常。
- 修复导航刚完成时项目数暂时为 0 导致计数永久不显示的问题（增加延迟重试）。
- 双栏视图开关移到工具栏右侧固定位置，窗口变窄时不再被裁掉。

## [1.3.1] - 2026-11-10

Everything 结果面板的类型/范围过滤，加上两个界面正确性修复。

### Added

- Everything 搜索结果支持按**文件类型**（文档 / 图片 / 视频 / 音频 / 压缩包 / 文件夹）和**范围**（此电脑、当前文件夹、盘符）过滤。

### Fixed

- 行复选框绘制不再触发动画裁剪，选中高亮在深色主题下保持文字可读。
- 目录清理页的陈旧统计与当前可选行保持同步，删除后自动重扫并更新计数。

## [1.4.0] - 2026-11-18

性能基建、注册表开关安全加固，以及工程自动化。借鉴 Arke 的性能实践，但保留原生 Explorer 视图路线。

### Added

- `--bench` 性能基准：quick/full 两档，报告 mean/p50/p95/min/max，setup（造数据）与 measure（实测）分列，支持 `--json` / `--out`。README 附实测表。
- `DirectoryListingCache`：地址栏目录枚举缓存（TTL 5s + 并发合并 + 2000 条上限），连续输入不再重复扫描。
- `ThreadGuard.AssertBackground`：`[Conditional("DEBUG")]` 的 UI 线程断言，Release 零开销，防止阻塞 IO 回到 UI 线程。
- GitHub Actions CI：push / PR 自动构建 + 跑全部测试（windows-latest，.NET 10）。
- LICENSE 改为 MIT；新增本 CHANGELOG。
- 注册表重定向开关支持 `--dry-run`：只读预览将写入的键，绝不修改注册表。

### Changed

- `FolderSizeCache` 增加 2000 条容量上限与过期清理（原来静态字典无上限，长跑会持续膨胀）。
- 版本号 1.3.1 → 1.4.0。

### Fixed

- 新建文件夹的重名探测原来在 UI 线程无上限循环，网络盘/离线 UNC 可能卡死；改为后台执行 + 1000 次上限 + 防重入。
- 控制面板页面（所有 CPL，含"电源选项"）不再被 Explorer 窗口捕获功能吞掉，路径解析后立即用 SW_SHOW 归还窗口。
- 缓存淘汰在并发 `Invalidate(null)` 时的竞态（可能抛 `Sequence contains no elements`），改为基于 `TryRemove` 的并发安全实现。

