# Arke 地址栏行研究：FileTabs 可学习的点

研究对象：Arke（Koimsurai/Arke，Rust + GPUI 文件管理器）v0.10.x 截图中标签栏下方那行——向上按钮、面包屑路径、项目计数/隐藏项提示、新建文件夹、排序、视图切换、窗格布局切换。

源码获取方式：`gh repo clone Koimsurai/Arke`（浅克隆到 `%TEMP%\arke-study`），以下所有行号均基于克隆时 `main` 分支的工作树。

---

## 1. 结论摘要：最值得学的 3 条

1. **行内项目计数 + 隐藏项提示**。Arke 在地址栏行右侧常驻「N 个项目 · 另有 M 个隐藏项（Ctrl+H 显示）」，计数在目录枚举时顺带统计（零额外遍历）。FileTabs 的总数目前只在「选中的全是文件夹」时才在底部状态栏出现（`MainWindow.xaml.cs:2706`），绝大多数时间用户看不到当前文件夹有多少项、有多少隐藏项。这是收益/成本比最高的一条。
2. **面包屑折叠省略 + 「…」可点开**。Arke 长路径从中间层开始折叠成「…」，永远保留盘符和当前文件夹，「…」本身是菜单、可点开直接跳到被隐藏的任何一层。FileTabs 的 `BuildBreadcrumbs` 全段渲染，长路径直接被右侧裁掉，深层导航只能回地址框编辑。这是 FileTabs 面包屑最明显的短板。
3. **面包屑段间/末尾 `›` 菜单**。段间 `›` 列出该层所有同级文件夹（当前项加粗）、末尾 `›` 列出当前文件夹的子文件夹，等于把「跨到兄弟目录」「下钻一层」做成一次点击。FileTabs 已有地址建议弹窗的目录枚举能力，复用即可。

一句话：Arke 这一行的核心设计是「**信息常驻 + 窄了按档位折叠而不是消失**」，FileTabs 目前是「**能省则省 + 藏进菜单/状态栏**」，值得学的正是前者的组织方式。

---

## 2. Arke 实现细节（带源码证据）

### 2.1 行的整体结构

**已证实**：这行在 Arke 源码里叫 pane row（窗格首行），由 `render_pane_row` 渲染：

- `crates/app/src/explorer_topbar.rs:375-457`（`Explorer::render_pane_row`）：行内顺序为 Up 按钮 → 路径槽（`flex_1`，最小宽 160px，分栏时 64px，见 `explorer_topbar.rs:53-59`）→ 过滤 chip（有搜索词时才出现，`explorer_topbar.rs:461`）→ 信息区（计数或选中操作）→ 竖分隔线 → 视图控制。
- Up 按钮的可用性由 `arke_core::path::parent` 是否存在决定（`explorer_topbar.rs:380-383`），传入 `ghost_button` 第三参数控制置灰。
- 截图中 Up 左侧的后退/前进/刷新按钮**不在这行**：模块文档（`explorer_topbar.rs:3-7`）说明后退/前进/刷新在标题行（tabs 在顶时）或侧栏头部行（tabs 在侧时），实际渲染在 `crates/app/src/workspace.rs:3575-3635`，同样以 `can_back`/`can_forward` 控制 `ghost_button` 置灰——截图里灰色 `>` 即此禁用态。

### 2.2 响应式折叠：行宽度不够时按档位退让

**已证实**：

- `crates/app/src/explorer_fold.rs:368`（`row_layout(room, path, parts)`）：把行内可折叠元素排成档位（全部显示 → Sort 折叠进「⋯」→ 视图切换器折叠成单个视图选项按钮 → 双栏开关折叠），返回**第一个**能保住路径栏最小宽度的布局；全都不行才 `collapse=true`（面包屑折叠层级）。注释原文："the roomiest layout that leaves the path bar `path` wide … or everything folded with the path bar collapsing levels"。
- 关键阈值都在 `explorer_topbar.rs:48-59`：路径栏 < 200px 进入 compact（只显示「… › 当前文件夹」，`path_compact_below`），行分配的最小宽 160px（`path_min`）、分栏 64px（`path_min_split`）。
- 计数区让路优先于按钮：`crates/app/src/explorer_view.rs:238-243`（`render_folder_actions`）注释 "the count is left out (`count` false) when the row is short of room (#474)"。

### 2.3 面包屑

**已证实**（模块文档 `crates/app/src/explorer_path.rs:1-22` + 实现）：

- **交互全表**：段点击导航；空白末尾点击进入编辑（也有 Ctrl+L、Alt+D）；段间 `›` 列出其左侧层级的所有文件夹（当前项加粗）供跳同级；末尾 `›` 列出当前文件夹的子文件夹；折叠「…」列出被隐藏的层级；首段前的 `›` 列出 Home、Documents、每个驱动器（附剩余空间）和打开过的网络共享（#354）。菜单默认开在栏下方，下方没空间时开在上方。
- 实现：`roots_chevron`（`explorer_path.rs:823`）、`tail_chevron`（`explorer_path.rs:839`）、`render_path_bar`（`explorer_path.rs:873`）。末尾保留至少 40px 空白（`path_blank_min`，`explorer_path.rs:28-30`）保证任何时候都有地方点进编辑态。
- **长路径省略策略**（两层）：
  - 层级折叠：`crumbs_to_hide`（`explorer_path.rs:764-786`）→ `collapse_crumbs`（`crates/app/src/explorer_layout.rs:329-381`）。算法：总宽放得下则全部显示；否则从中间层（偏向盘符一侧取整）开始，左右交替扩展隐藏范围，优先保留靠近当前文件夹的层级；边界永不折叠盘符（首段）和当前文件夹（末段）；实在放不下就隐藏到只剩「… › 当前文件夹」且当前文件夹名截断。
  - 单段截断：`crumb_elements`（`explorer_path.rs:992-1050`）给每段设 `flex_shrink` 权重——中间层 1000（最先缩）、当前文件夹 1（最后缩）、「…」和盘符 0（永不缩）。注释解释盘符不缩是因为宽度决策用上一帧测量值，缩过的盘符在 resize 中会闪烁消失（#538）。
- **编辑态与自动补全**：输入时下方列出匹配文件夹，Up/Down 选择、Tab 补全、Enter 前往，上限 `MAX_SUGGESTIONS = 8`（`explorer_path.rs:36`）。目录枚举始终在后台线程，结果带请求 id，过期结果直接丢弃（模块文档 `explorer_path.rs:21-22`）。

### 2.4 项目计数与隐藏项提示

**已证实**：

- 文本拼装：`crates/app/src/explorer_view.rs:897-960`（`info_parts`）。普通文件夹：`model.entries.len()` 格式化为「N 个项目」（i18n key `info.items`）；过滤时变「N / M」；`hidden_count > 0` 时追加一条，紧凑栏用短文案（`info.hidden_short`），否则用全文案。
- Ctrl+H 提示文案：`crates/app/locales/app.yml:3879-3882`，`info.hidden` 的 zh-CN 正是截图上的「另有 %{count} 个隐藏项（Ctrl+H 显示）」。
- **计数方式：不是 UI 遍历，是枚举时顺带统计**。`crates/core/src/service.rs:519-547`：目录枚举循环里 `hidden_count += 1`，随列表一起走完排序、计时（`service.rs:563` 的 tracing 日志 "listed {} entries ({hidden_count} hidden)"），打包进 `IoEvent::Listing` 事件；UI 侧 `crates/app/src/explorer.rs:2333`（`handle_io`）收到快照时一行 `self.hidden_count = hidden_count` 存下。即：**零额外遍历、零增量维护，跟目录快照同生命周期**。

### 2.5 视图切换、排序、窗格布局

**已证实**：

- **视图切换器**：`crates/app/src/explorer_view.rs:358-395`（`render_view_switcher`）：列表/网格/列三键分段控件（segmented），凹槽轨道 + 当前视图凸起 pill 高亮，末尾跟一个 chevron 按钮（`render_view_options(true)`）下拉视图选项 flyout——即截图中「三图标 + 下拉箭头」。空间不够时整个切换器折叠成单个视图选项按钮（`render_view_controls`，`explorer_view.rs:314-356`："the switcher gives way to the view options button alone"）。分栏时切换器永远折叠（"Split panes are half width: the switcher is always folded"）。
- **排序按钮**：`crates/app/src/explorer_sortopts.rs:117-190`（`render_sort_options`）：排序图标 + 方向小箭头（升序旋转 -90° 朝上、降序 +90° 朝下，`explorer_sortopts.rs:124-139`）——即截图中的 `N ↓` 形态；按下开 flyout，内容为 7 个排序列（`SORT_COLUMNS`，`explorer_sortopts.rs:31-40`）+ 升/降序两项，当前项勾选，flyout 保持打开可连续选列和方向。模块文档（`explorer_sortopts.rs:1-9`）说明动机：图标/列视图没有列头，这是它们的排序入口。
- **窗格布局按钮**：预览窗格开关 `explorer_view.rs:3080-3089`（`preview_button`）、分栏开关 `explorer_view.rs:3115-3160`（`split_button`）：toggle 态背景高亮（`wash_strong`）表示开启。截图最右侧两个图标即预览+分栏（Arke 无单/双窗格二选一，分栏是开/关 toggle）。

### 2.6 状态保存

**已证实**：

- 全局默认：`crates/app/src/settings.rs:637-644`：`sort_by`、`sort_descending`、`default_view`（新标签的默认），以及 `remember_per_folder` 开关（注释："Remember the view and sort for each folder (`folder_views.rs`), like Windows File Explorer"）。
- 按文件夹记忆：`crates/app/src/folder_views.rs:1-50`：独立文件 `%APPDATA%\Arke\folder_views.json`（不塞进 settings.json 的理由写在模块文档：最多 1000 条会淹没手编的设置文件；视图变化频率远高于设置变化，而 settings 每次全量重写；本机路径不应随设置导出；损坏只丢视图不丢设置）。容量 `MAX_FOLDERS = 1000` LRU，写盘 `SAVE_DELAY = 500ms` 合并突发，读写全部在后台线程，启动等 60ms（`STARTUP_WAIT`）应用已到货的记忆。
- 键盘可达性（附带发现）：`crates/app/src/explorer_toolbar.rs`（全文件）——F6 把键盘焦点交给这一行（单一 tab stop，`aria_active_descendant` 标注当前按钮），←/→/Home/End 在按钮间移动，Space/Enter 触发，Escape 先关 flyout 再回列表；Tab/Shift+Tab 逐按钮走完离行。

### 2.7 未找到 / 与截图对不上的部分

- 截图中面包屑末尾 `>` 若被理解为「展开更多层级」：源码中它确实是 `tail_chevron`（子文件夹菜单），**已证实**；但「首段前 `›` = 驱动器+常用位置菜单」在截图宽度下不一定可见，未在截图中辨认，不作断言。
- 截图信息区文案为「216 个项目·另有 57 个隐藏项」，对应 `info.items` + `info.hidden` 两条拼接（`info_parts` 用 `join(" · ")`，`explorer_view.rs:927`），**已证实**。
- v0.10.1 tag 与 main  HEAD 之间若有行为差异未逐一核对（浅克隆无历史，仅按 HEAD 取证）。

---

## 3. FileTabs 现状对照

### 3.1 当前地址栏行的构成（源码证据）

FileTabs 的「地址栏行」是命令区第二行（`MainWindow.xaml:475-648`，Grid.Row=2 的 DockPanel）：

- 左侧：后退 / 前进 / 上一级按钮 + 分隔条（`MainWindow.xaml:476-491`），可用性由 `NavigationLog.CanNavigateBackward/Forwardward` 同步（`MainWindow.xaml.cs:1210-1215`）。
- 地址区 `AddressArea`（`MainWindow.xaml:580-647`）：面包屑 `BreadcrumbItems`（ItemsControl + 水平 StackPanel，段 = `›` + Label，`MainWindow.xaml:622-643`）；编辑态 `AddressBox`（TextBox，带 `AddressSuggestPopup` 地址建议，`MainWindow.xaml:549-576`）；右端 `AddressTail` 覆盖式放「复制路径 + 刷新」，不挤占路径宽度（`MainWindow.xaml:586-604`）；空白处单击进入编辑、右键菜单复制/编辑（`MainWindow.xaml.cs:1445-1451`、`MainWindow.xaml:614-621`）。
- 右侧：搜索框（固定 228px，`MainWindow.xaml:493-504`）+ 窄窗口时收纳成的搜索图标（`MainWindow.xaml:507-512`）。

面包屑构建：`BuildBreadcrumbs`（`MainWindow.xaml.cs:1290-1382`）把解析路径按 `\` 切成全部段（盘符显示 `C:\`、UNC、shell GUID 虚拟位置单段处理，`MainWindow.xaml.cs:1301-1338`），段点击跳转（`BreadcrumbPart_Click`，`MainWindow.xaml.cs:1453`）。

### 3.2 逐条对照：Arke 有、FileTabs 没有

| Arke 的细节 | FileTabs 现状 | 证据 |
|---|---|---|
| 行内常驻「N 个项目 · 另有 M 个隐藏项」 | 无行内计数。总数只在「选中项全为文件夹」时出现在**底部**状态栏（`"已选择 N 个项目" + "{totalCount} 个项目 · 含 M 个文件夹"`），平时隐藏、交给 shell 原生状态栏 | `MainWindow.xaml.cs:2667-2718` |
| 面包屑从中间折叠成「…」，保盘符+当前层 | 无折叠。全段渲染，长路径超出部分直接被裁掉（水平 StackPanel 无省略策略） | `MainWindow.xaml.cs:1290-1382`、`MainWindow.xaml:622-643` |
| 段间 `›` 同级菜单 / 末尾 `›` 子文件夹菜单 / 首段前驱动器菜单 | 均无。段本身可点，段间分隔符只是静态 `›` 文本 | `MainWindow.xaml:630-640` |
| 排序按钮（图标+方向箭头，flyout） | 无排序按钮。排序依赖 Details 视图列头（shell 自带）；设置里只有搜索结果排序开关 `SearchSortByName` | `AppStorage.cs:84` |
| 三键 segmented 视图切换（当前视图高亮） | 视图切换在**第一行** ViewModeButton 的下拉菜单（8 种视图 + 预览/详细信息窗格开关），无行内即时切换、无当前视图高亮 | `MainWindow.xaml:336-364` |
| 视图/排序持久化（全局默认 + 按文件夹记忆） | `AppSettings` 无视图模式字段（grep 无 ViewMode 持久化），视图选择不落盘；但有双栏持久化先例（`ShowSecondPane`/`SecondPanePath`/`SecondPaneWidthRatio`，含 `DualPaneLogic.ClampWidthRatio` 夹取） | `AppStorage.cs:71-121`、`AppStorage.cs:144-176` |
| 新建文件夹按钮在地址栏行内 | 有此功能但在**第一行**（`NewFolderButton`），可用性同步已有（`CanModifyCurrentFolder()`，`MainWindow.xaml.cs:1216`） | `MainWindow.xaml:365-368` |
| 单/双窗格切换在行末（toggle 高亮） | 有（`SecondPaneButton`）但在**第一行**，注释自述「开关状态不反映在图标上」 | `MainWindow.xaml:400-405` |
| 「Ctrl+H 显示隐藏项」提示 | 无此快捷键；且 **Ctrl+H 已被「最近访问」占用**（`RecentLocationsButton` ToolTip "最近访问 (Ctrl+H)"） | `MainWindow.xaml:457-461` |
| 行级键盘导航（F6/←→/Home/End） | 无对应机制；副窗格路径栏连 Ctrl+L 都明确不接（注释「副窗格不接 Ctrl+L」） | `MainWindow.xaml.cs:1140-1141` |
| 副窗格完整面包屑 | 副窗格是简化路径条：TextBlock 单击进编辑、Enter/Escape 提交取消，无面包屑、无补全 | `MainWindow.xaml.cs:1140-1154` |

FileTabs 有、值得肯定的既有设计（不必动）：`AddressTail` 覆盖式按钮不挤占路径（与 Arke 的「路径栏保最小宽」同一思路的另一种解法）；编辑态/浏览态双态切换与地址建议弹窗，对应 Arke 的编辑态+自动补全。

---

## 4. 落地建议（按收益/成本排序）

### 4.1 建议学

**① 行内项目计数 + 隐藏项提示 —— 收益高 / 成本低~中**
- 学什么：地址栏行右侧常驻「N 个项目 · 另有 M 个隐藏项」，挤了先隐计数保按钮（Arke 的 `count` 档位）。
- 为什么：FileTabs 用户现在几乎永远看不到总数（状态栏只在全选文件夹时出现，`MainWindow.xaml.cs:2685-2689`）；隐藏项数量更是完全不可见——「这个文件夹里有没有被隐藏的东西」是排查文件问题时的高频疑问。
- 怎么落地：`MainWindow.xaml` 第二行地址区右侧加一个 `TextBlock`（风格沿用 `FileTabs.ChromeMutedTextBrush`）；计数来源复用 `UpdateStatusBar` 已经在用的 `browser.Items.Count`（`MainWindow.xaml.cs:2706`），导航完成时刷新。隐藏项计数 Arke 是在枚举层顺带统计（`core/service.rs:519-547`）；FileTabs 的列表来自 shell view，拿隐藏数需要探测可行手段（如视图标志或枚举统计），**此半句属推测，落地前需验证**。注意 Ctrl+H 提示文案不能照抄：该快捷键已被最近访问占用（`MainWindow.xaml:459`），要么换键要么只写「另有 M 个隐藏项」。
- 成本：低~中（UI 一行文本是低成本；隐藏项计数取决于 shell API 探测结果）。

**② 面包屑折叠省略（「…」可点开）—— 收益高 / 成本中**
- 学什么：宽度不够时从中间层折叠成「…」，永远保盘符+当前文件夹；「…」本身是个菜单，点开列出被隐藏的层级直接跳。
- 为什么：FileTabs 深路径（5 层以上）面包屑直接被裁成半截，用户失去的是**中间层的跳转入口**；「…」菜单比回地址框重新输入便宜得多。
- 怎么落地：改 `BuildBreadcrumbs`（`MainWindow.xaml.cs:1290`）的输出：在 `BreadcrumbBar.SizeChanged` 时按 `BreadcrumbItems` 可用宽度计算隐藏区间（Arke 的 `collapse_crumbs` 算法约 50 行，`explorer_layout.rs:329-381`，纯几何计算可直接移植成 C#）；在 `BreadcrumbItems` 模板里加一个「…」段，点击弹 `ContextMenu`/`Popup` 列隐藏层。FileTabs 已有测量机制先例（`AddressTail` 固定 56px 预留，`MainWindow.xaml:613`）。
- 成本：中（宽度测量 + 折叠计算 + 一个弹出菜单）。

**③ 面包屑段间/末尾 `›` 菜单 —— 收益高 / 成本中~高**
- 学什么：段间 `›` 列同级文件夹（当前项加粗），末尾 `›` 列子文件夹；首段前可加驱动器/常用位置菜单。
- 为什么：跨到兄弟目录（`D:\Projects\FileTabs` → `D:\Projects\OtherRepo`）现在要「上一级再点」，Arke 是一次点击；这与 FileTabs「减少导航步数」的标签快切思路同源。
- 怎么落地：把 `MainWindow.xaml:631` 的静态 `›` TextBlock 换成可点的小按钮，点击弹菜单；枚举目录复用地址建议（`AddressSuggestPopup`）已有的能力；当前项加粗。末尾 `›` 可先不做（和 ② 的「…」菜单价值重叠），优先做段间。
- 成本：中~高（每个 `›` 一个弹出菜单 + 目录枚举 + 后台加载；shell 目录枚举要处理慢盘）。

**④ 视图切换的行内即时入口 + 当前态高亮 + 持久化 —— 收益中 / 成本中**
- 学什么：不必照搬三键 segmented（FileTabs 有 8 种视图，Arke 只有 3 种）；学「常用视图一键切 + 当前视图高亮 + 选择落盘」。最小做法：在 `ViewModeButton` 图标上反映当前视图，菜单勾选态已有（`IsCheckable`），再把选择写进 `AppSettings`。
- 为什么：FileTabs 视图藏在第一行菜单里且不记忆（`AppSettings` 无视图字段）；「每次开新窗口都要重选视图」是真实的重复成本。设置落盘在 FileTabs 有现成管道（`AppSettings` + `DualPaneLogic` 的先例）。
- 怎么落地：`AppSettings` 加视图字段（可选再加分栏时的副窗格独立字段）；`ViewModeMenuItem_Click` 里落盘；启动/导航时应用。
- 成本：中（字段 + 应用点接线；若做「按文件夹记忆」则升到高——建议先做全局默认）。

**⑤ 排序按钮（图标+方向箭头 + flyout）—— 收益中 / 成本中**
- 学什么：地址栏行加排序按钮，flyout 列排序列+升降序，按钮上小箭头反映当前方向（`explorer_sortopts.rs:124-139` 的形态）。
- 为什么：图标视图下 FileTabs 没有任何排序入口（只有 Details 列头）；「按大小/时间找文件」在图标视图要切视图才能做。
- 怎么落地：shell view 的排序设置手段需探测（IFolderView2 或 shell 视图消息），**此句属推测**；UI 部分照 flyout 常规做法。
- 成本：中（UI 低，shell 排序 API 探测不定）。

**⑥ 窄行响应式折叠档位 —— 收益中 / 成本中~高**
- 学什么：Arke `row_layout` 的「按档位整体折叠、优先保路径栏」思想：窄窗口时计数先隐、排序并入「⋯」、视图切换器缩成单按钮，而不是各按钮硬裁。
- 为什么：FileTabs 目前只有搜索框有窄窗收纳（`SearchToggleButton`）；第一行按钮多，窄窗口下确实会挤。FileTabs 若做，用 `SizeChanged` + 面板显隐分档即可，不需要 Arke 的测量-双帧机制。
- 成本：中~高（分档设计 + 各档切换接线；收益取决于用户窗口宽度分布，建议排在 ①②③ 之后观察）。

### 4.2 不建议学（技术栈差异导致不划算）

- **GPUI 即时布局机制本身**：`path_slot` 的 canvas 测量 + `window.on_next_frame` 双帧 settle（`explorer_path.rs:797-805`）、`measure()` canvas（`explorer_topbar.rs:92-105`）、搜索框手测文本宽度动画（`explorer_topbar.rs:126-185`）。这些是 GPUI 没有约束布局系统的手工补偿；WPF 的 measure/arrange + `SizeChanged` 天然提供等价能力，照搬只会引入复杂度。**学思想（保路径最小宽、按档位折叠），不学机制。**
- **行级键盘 ring / `aria_active_descendant` 手工管理**（`explorer_toolbar.rs` 全文件）：GPUI 无障碍层的手工实现。WPF/UIA 有现成的自动化模式，`KeyboardNavigation` + `AutomationProperties` 起点高得多；除非有明确无障碍需求，整套复刻不划算。
- **`folder_views.json` 独立文件 + 后台线程读写全套**：Arke 拆文件的四条理由（`folder_views.rs:3-11`）都源于「1000 条 LRU + settings 全量重写」的规模；FileTabs `AppSettings` 单文件当前量级下收益低。若未来做按文件夹记忆，在 `AppStorage` 加一个字典字段 + 写盘去抖即可，不必照搬线程模型。
- **面包屑「点击空白结束编辑时拖动窗口」等标题行行为**（`explorer_topbar.rs:323-347` 的 `window_control_area`）：Arke 无系统标题栏才需要；FileTabs 用 WPF 标题栏集成，不适用。
- **i18n 体系**（`rust_i18n` + `app.yml`）：FileTabs 目前中文单语硬编码，单语产品引入 i18n 框架是纯成本。

---

## 5. 证据状态说明

**已证实**（直接读到源码，均给路径）：
- pane row 结构与各元素：`explorer_topbar.rs:375-457`
- 后退/前进/刷新按钮位置与禁用态：`workspace.rs:3575-3635`、`explorer_topbar.rs:3-7`
- 响应式折叠档位与阈值：`explorer_fold.rs:368-389`、`explorer_topbar.rs:48-59`
- 面包屑交互全表与实现：`explorer_path.rs:1-22`、`:823`、`:839`、`:873-945`、`:992-1050`
- 折叠算法：`explorer_layout.rs:329-381`
- 计数/隐藏项拼装与文案：`explorer_view.rs:897-960`、`locales/app.yml:3879-3887`
- 隐藏项枚举层统计与事件传递：`core/service.rs:519-547`、`explorer.rs:2333`
- 视图切换器/排序按钮/窗格按钮：`explorer_view.rs:314-395`、`:3080-3160`、`explorer_sortopts.rs:31-40`、`:117-190`
- 持久化：`settings.rs:637-644`、`folder_views.rs:1-50`
- 键盘导航：`explorer_toolbar.rs`（全文件）

**推测**（从行为/结构推断，未经源码或运行验证）：
- FileTabs 侧隐藏项计数的可行 API 路径（4.1①）；shell view 排序设置手段（4.1⑤）。
- Arke 折叠算法在 resize 过程中的实际视觉表现（源码注释描述了 #538 闪烁问题及修复动机，未运行验证）。

**未找到 / 未断言**：
- 截图首段前是否有驱动器 `›`（宽度下不可辨认，源码存在但不在断言范围）。
- v0.10.1 发布 tag 与 main HEAD 的差异（浅克隆，按 HEAD 取证）。
- FileTabs 的视图选择是否依赖 Windows shell 自身的「记住每个文件夹的视图」设置生效（属系统行为，未在 FileTabs 源码内找到对应落盘，只断言「FileTabs 自身无持久化字段」）。
