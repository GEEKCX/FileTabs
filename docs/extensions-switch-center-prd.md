# FileTabs 扩展开关中心与独立插件窗口 PRD

## AI 速读卡

- **产品一句话**：将 FileTabs 原有的合体式「扩展中心」重构为按需启用的「扩展开关中心」，全部 6 个内置扩展默认关闭，开启后在「双栏视图」按钮前方生成独立图标入口并拉起各自专属窗口或浮层。
- **核心循环**：点工具栏「扩展」弹出开关中心 Popup -> 拨动扩展开关 -> 「双栏视图」前方即时出现对应图标按钮 -> 点击图标按插件特性拉起独立小窗、自定义浮窗或 Popup -> 用完关闭且主窗口保持极简。
- **目标平台**：Windows 10 / 11 桌面端（FileTabs 现有 .NET 10 + WPF + WPF-UI 4.3.0 工程）。
- **硬约束**：6 个扩展默认全部关闭；已开启扩展的图标按钮必须位于「双栏视图」（`SecondPaneButton`）前方；目录模板/批量重命名/目录清单/目录清理全部采用独立小窗；DropPoint 与 QuickLook 收编进扩展开关中心；窄窗口（最小宽度 520px）下不得裁切「双栏视图」及右侧系统按钮。
- **推荐默认**：扩展开关中心本身采用锚定在「扩展」按钮下方的 `Popup`；通用独立小窗走 `IExtensionHost` + `ExtensionHostWindow` 单实例外壳；架构预留 `Window` / `Popup` / `Custom` 三种承载模式；开关状态统一保存在 `AppSettings` 字典/版本化结构中。
- **发挥空间**：开关中心卡片视觉层次、开关切换微动效、超出宽度的溢出菜单交互细节、单实例窗口激活闪烁提示、图标与文案打磨。
- **P0 验收**：全新配置启动后工具栏零多余扩展图标 -> 打开开关中心拨开任意扩展 -> 图标立即出现在「双栏视图」前方且重启后持久化 -> 点击 6 个扩展均能正确拉起对应独立窗口且关闭开关后图标与热键立即失效。
- **最容易翻车**：(1) 520px 窄窗口下多扩展图标把工具栏撑爆或挤掉「双栏视图」；(2) DropPoint 仍残留设置页双开关或关闭后未注销 `Shift+CapsLock` 全局热键；(3) `QuickLook` / 批量重命名在双栏模式下读错 `_active` 而非 `FocusedTab` 选中项。
- **超预期机会**：(1) 工具栏扩展图标支持在开关中心拖拽或上下按钮微调排序；(2) 独立插件小窗记住用户上次拖动后的尺寸与位置；(3) 扩展开关中心顶部显示「已启用 N / 6」计数并在无选中文件点击 QuickLook 或批量重命名时给出轻提示而非静默无反应。

---

## 第一章：产品概述

FileTabs 扩展开关中心 是一款面向 Windows 多标签文件管理器的模块化扩展调度层，让高频文件操作用户能够按个人习惯逐一启用所需插件并一键直达独立插件窗口，而无需在臃肿的固定工具栏或层层嵌套的合体大弹窗之间反复切换。

### 1.1 差异化对比表

| 功能 | 竞品（Windows 资源管理器 / Files / Directory Opus） | 本产品（FileTabs 扩展开关中心） | 实现方式 |
|---|---|---|---|
| 默认工具栏洁净度 | Windows 资源管理器不支持按需挂载内置工具；Directory Opus 工具栏默认按钮密集且定制路径复杂（基于公开信息的推断） | 6 个内置扩展默认全部关闭，工具栏开箱即用零冗余；只为你打开的能力占位置 | `AppSettings` 默认空启用集，工具栏仅动态渲染已启用扩展图标 |
| 扩展承载形态 | 多数文件管理器将附加工具统一塞进固定模态对话框或独立菜单项，无法区分工具轻重 | 架构层原生区分 `Window`（独立小窗）、`Popup`（轻浮层）、`Custom`（专属浮窗），按插件特性匹配最佳形态 | `ExtensionFeature` 声明 `Presentation` 元数据，调度器按类型分发宿主容器 |
| 拖放中转与预览收编 | 类似 DropPoint、QuickLook 往往需要额外安装独立常驻软件并分别管理托盘与热键 | DropPoint 拖放中转与 QuickLook 快速预览统一收编为内置扩展，一处开关同时托管按钮、热键与生命周期 | 将现有 `DropPointManager` 与 `QuickLookWindow` 接入统一 `ExtensionsRegistry` 生命周期钩子 |
| 单实例非模态协作 | 传统模态工具弹窗（含 FileTabs 旧版 `ExtensionsWindow.ShowDialog`）会阻塞主窗口浏览与核对 | 独立插件小窗默认非模态运行且同插件单实例复用，允许边对照主窗口文件列表边操作 | `ExtensionHostWindow` 维护按 `FeatureId` 索引的活动窗口表，用事件回调替代关闭后返回值 |

### 1.2 三类用户画像

1. **极简效率党（开发者 / 文字工作者）**
   - **角色**：每天频繁在十几个项目目录之间切换的重度键盘与标签页用户。
   - **核心目标**：保持主界面清爽，仅开启 QuickLook 与目录清理，其余工具不占屏幕像素。
   - **对现有工具最大的不满**：旧版每次用工具都要先点「扩展」弹出 `880×680` 大窗再选左侧栏；不用的 DropPoint 按钮默认常驻工具栏。
   - **让他们愿意切换的那一个功能**：默认全部关闭，勾选 QuickLook 后在「双栏视图」前出现专属眼睛图标，同时 `Ctrl+Q` 随开关启停。

2. **批量整理高频用户（设计师 / 运营 / 资料归档员）**
   - **角色**：每天需要按命名规范建项目目录、批量改名素材、导清单交接、跨全屏窗口拖文件。
   - **核心目标**：一键点开目录模板、批量重命名、DropPoint，且能一边对照双栏文件列表一边操作。
   - **对现有工具最大的不满**：旧版扩展中心是模态弹窗，打开批量重命名或目录模板时无法切回主窗口看目录内容。
   - **让他们愿意切换的那一个功能**：工具栏一键直达各自独立小窗，非模态不阻塞主窗口，且双栏视图下自动作用于当前焦点窗格。

3. **插件扩展维护者（FileTabs 后续功能迭代的开发者 / AI Agent）**
   - **角色**：后续往 FileTabs 里持续增加轻量工具（如哈希校验、目录统计摘要、路径复制预设）的工程师。
   - **核心目标**：新增一个插件时无需修改多处 XAML、设置页和工具栏硬编码。
   - **对现有工具最大的不满**：此前扩展页、DropPoint、QuickLook 分散在 `ExtensionsRegistry`、`SettingsWindow`、`MainWindow` 三套完全不同的注册与开关体系中。
   - **让他们愿意切换的那一个功能**：在 `ExtensionsRegistry` 注册一条 `ExtensionFeature` 即可自动获得开关中心条目、工具栏动态按钮、命令面板检索与窗口/Popup 宿主调度。

### 1.3 可行性边界

| 在范围内（及原因） | 明确排除在外（及原因） |
|---|---|
| 将旧版 `ExtensionsWindow` 替换为下拉式「扩展开关中心」Popup（直接复用 `MainWindow` 现有 Popup 顶层窗口机制，可覆盖 Win32 `ExplorerBrowser` 区域） | 第三方外部 DLL / 脚本插件动态加载市场（超出本期范围，会引入 ABI 兼容、安全沙箱与签名成本） |
| 全部 6 个内置扩展默认关闭：目录模板、批量重命名、目录清单、目录清理、DropPoint、QuickLook（用户已明确要求且现有业务逻辑全部在仓内） | 重写 4 个已有扩展页面内部业务逻辑（`FolderTemplateService`、`BatchRenameService`、`FolderInventoryService`、`DirectoryCleanupService` 保持稳定，仅替换宿主接口） |
| 4 个工具类扩展采用独立小窗；DropPoint 与 QuickLook 保持其专属无边框/预览窗实现；架构层预留 `Popup` 承载模式供后续轻量插件复用 | 为目录清单精简重做 Popup 版 UI（用户已明确目录清单保持独立小窗形态） |
| 窄窗口自动溢出折叠机制，保障 520px 最小窗口宽度下「双栏视图」和右侧系统按钮不被裁切 | 工具栏扩展图标的自由跨区拖拽（允许在开关中心调序作为 P2，不改主工具栏原生按钮顺序） |
| 移除设置页中重复的「启用拖放中转」开关，统一收口到扩展开关中心，并保持常驻系统托盘图标不随 DropPoint 关闭而消失 | DropPoint 独立子进程模式（延续既有 `droppoint-prd.md` 边界，主进程退出即释放托盘点） |

### 1.4 约束分层

| 硬约束 | 推荐默认 | 发挥空间 |
|---|---|---|
| 全部 6 个扩展默认关闭（全新安装或首次进入新版开关体系时工具栏无任何扩展图标） | 开关中心本身做成锚定在 `ExtensionsButton` 下方的 `Popup`（宽约 360px） | 开关中心卡片的排版间距、分组标题、悬停背景色与 ToggleSwitch 过渡动画 |
| 已开启的扩展图标按钮必须排在「双栏视图」（`SecondPaneButton`）按钮前方 | 扩展图标组与「双栏视图」之间放一条 `FileTabs.CommandSeparator`（无已启用扩展时自动折叠该分隔线） | 超出工具栏可用宽度时的溢出菜单样式（例如 `»` 图标按钮 + 下拉列表） |
| 目录模板、批量重命名、目录清单、目录清理全部使用独立小窗；DropPoint 与 QuickLook 收编进扩展开关中心 | 4 个工具扩展走统一 `IExtensionHost` + `ExtensionHostWindow` 非模态单实例外壳，架构预留 `ExtensionPresentation.Popup` | 独立小窗默认尺寸微调、记住用户上次关闭前窗口大小 |
| 任何窗口宽度（含 `MinWidth=520`）下不得挤出或裁切「双栏视图」、更多操作、最近访问、扩展按钮 | 将右侧原带文字的 `ExtensionsButton`（约 60px）精简为 30px 纯图标 `FileTabs.CommandButton`，释放工具栏横向空间 | 为 `batch-rename`、`folder-template`、`quick-look` 补充高辨识度内联 Lucide 矢量图标（避免与左侧重命名 `Pencil` 撞车） |
| 开关关闭即停用：工具栏图标隐藏、DropPoint 注销 `Shift+CapsLock` 全局热键并关闭已有托盘点、QuickLook 停用 `Ctrl+Q` 与更多菜单入口 | 扩展开启后同时出现在工具栏与 `Ctrl+Shift+P` 命令面板；关闭后同步从命令面板隐藏 | 在开关中心顶部展示已启用数量，或在无选中文件点击 QuickLook / 批量重命名时弹出轻量非阻塞提示条 |
| 双栏视图下所有扩展上下文必须读取 `FocusedTab` 而非仅 `_active` | `AppSettings` 用字典/对象结构按 `Id` 持久化扩展状态，并通过 `AppStorageJsonContext` 源生成器序列化 | 独立小窗内增加「刷新当前目录/选中项」快捷按钮（便于非模态下切完目录直接重算） |

---

## 第二章：整体布局与导航

### 2.1 主窗口顶部命令栏布局（Row 0，总高 30px，最小窗口宽度 520px）

```text
+---------------------------------------------------------------------------------------------------+
| 主窗口顶部命令栏（宽 520px ~ 100%，高 30px）                                                       |
| +-----------------------------------+  +-------+  +---------------------------------------------+ |
| | 左侧固定文件操作区（约 296px）     |  | 弹性  |  | 右侧功能与系统区（Auto，靠右对齐）         | |
| | 视图 新建 | 剪 复 粘 删 改 | 终 属 |  | 留白  |  | +------------------+ +---+ +------------+ | |
| |                                   |  |  (*)  |  | | 已启用扩展图标区 | | | | | 视图与系统 | | |
| |                                   |  |       |  | | 模 改 清 扫 拖 预 | | | | | 双 联 … 史 扩| | |
| +-----------------------------------+  +-------+  | +------------------+ +---+ +------------+ | |
|                                                   +---------------------------------------------+ |
+---------------------------------------------------------------------------------------------------+
                                                                                              |
                                                                              点击「扩展」入口  v
                                                    +-----------------------------------------------+
                                                    | 扩展开关中心 Popup（宽 360px，最大高 480px）   |
                                                    | 标题：扩展管理            已启用 2 / 6        |
                                                    | --------------------------------------------- |
                                                    | (图标) 目录模板              (打开)   (关 O ) |
                                                    |        把重复目录结构保存为可复用模板          |
                                                    | (图标) 批量重命名            (打开)   ( O 开) |
                                                    |        按模板批量改名并预览冲突                |
                                                    | (图标) 目录清单              (打开)   (关 O ) |
                                                    |        导出目录内容为 CSV/Markdown/JSON       |
                                                    | (图标) 目录清理              (打开)   (关 O ) |
                                                    |        扫描空目录、大文件与超期文件            |
                                                    | (图标) DropPoint 拖放中转    (打开)   ( O 开) |
                                                    |        跨窗口悬浮拖放中转站 (Shift+CapsLock)  |
                                                    | (图标) QuickLook 快速预览    (打开)   (关 O ) |
                                                    |        单选文件一键预览图片与文本 (Ctrl+Q)     |
                                                    +-----------------------------------------------+
```

### 2.2 信息架构与导航树

```text
MainWindow（主窗口）
+-- 上排命令栏（Grid.Row=0）
|   +-- 左侧固定文件操作区（Column 0：视图、新建、剪复粘删改、终端、属性）
|   +-- 弹性留白区（Column 1：*，用于实时测算可用宽度）
|   +-- 右侧区域（Column 2）
|       +-- 扩展图标区（ItemsControl / StackPanel：仅渲染已启用且未溢出的扩展按钮）
|       +-- 扩展溢出按钮（»，仅当已启用扩展超出可用宽度时可见，点击弹出溢出菜单）
|       +-- 分隔线（FileTabs.CommandSeparator，仅当至少启用 1 个扩展时可见）
|       +-- 双栏视图（SecondPaneButton）
|       +-- 双栏联动（SyncPaneButton，仅双栏开启时可见）
|       +-- 更多操作（ToolbarMenuButton，内含「快速预览」项且随 quick-look 开关显隐）
|       +-- 最近访问（RecentLocationsButton）
|       +-- 扩展管理（ExtensionsButton，点击开关「扩展开关中心 Popup」）
+-- 扩展宿主层
    +-- ExtensionSwitchCenterPopup（锚定 ExtensionsButton 的下拉开关面板）
    +-- ExtensionHostWindow（按 FeatureId 单实例托管独立小窗类扩展）
    +-- ExtensionPopupHost（按需锚定对应工具栏按钮的轻浮层宿主，供后续 Popup 类扩展使用）
    +-- Custom Hosts（DropPointManager 托管 DropPointWindow；MainWindow 托管 QuickLookWindow）
```

### 2.3 核心交互导航流

```text
用户点击「扩展」按钮（或按命令面板触发「管理扩展」）
    |
    v
打开「扩展开关中心 Popup」（锚定在 ExtensionsButton 正下方）
    |
    +-- 拨动某扩展开关为「开」
    |       |
    |       +--> 写入 AppSettings 并立即落盘
    |       +--> 主工具栏在「双栏视图」前方渲染图标按钮（含宽度溢出判定）
    |       +--> 激活附带生命周期（DropPoint 注册热键+更新托盘；QuickLook 解锁 Ctrl+Q 与菜单）
    |       +--> 命令面板（Ctrl+Shift+P）纳入该扩展
    |
    +-- 拨动某扩展开关为「关」
    |       |
    |       +--> 写入 AppSettings 并立即落盘
    |       +--> 从工具栏移除该图标（若已无开启项，同步隐藏分隔线）
    |       +--> 清理活动实例与附带钩子（关闭已开的独立窗口/托盘点/预览窗；注销全局热键）
    |
    +-- 点击工具栏扩展图标（或开关中心内已启用条目的「打开」按钮）
            |
            +-- Presentation == Window --> 打开或激活该 Id 的单实例 ExtensionHostWindow
            +-- Presentation == Popup  --> 锚定该图标按钮下方弹出 ExtensionPopupHost
            +-- Presentation == Custom --> 调用专属启动器（DropPointManager / ShowQuickLook）
```

**布局合理性说明**：右侧工具栏已有明确的功能梯度（视图切换 -> 更多操作 -> 历史 -> 扩展管理），将已启用的扩展图标放在「双栏视图」前方并用分隔线区隔，既不打断左侧高频文件操作肌肉记忆，又让右侧系统入口位置恒定不动；开关中心采用 `Popup` 则消除了旧版 `880×680` 大窗的打断感。

---

## 第三章：核心模块详细设计

### 第 3.1 节 扩展开关中心（Extension Switch Center Popup）

#### a) ASCII 图

```text
默认状态（首次打开，全部关闭）:
+-------------------------------------------------------+
|  扩展管理                                已启用 0 / 6  |
|  开启后图标将固定在「双栏视图」前方                      |
|  ---------------------------------------------------  |
|  (树) 目录模板                               ( 关 O ) |
|       把重复的文件目录结构保存为可复用模板              |
|  ---------------------------------------------------  |
|  (替) 批量重命名                             ( 关 O ) |
|       按模板批量改名，执行前预览冲突                    |
|  ---------------------------------------------------  |
|  (表) 目录清单                               ( 关 O ) |
|       导出目录内容为 CSV、Markdown 或 JSON             |
|  ---------------------------------------------------  |
|  (扫) 目录清理                               ( 关 O ) |
|       找出空文件夹、大文件和长期未改动的文件            |
|  ---------------------------------------------------  |
|  (点) DropPoint 拖放中转                     ( 关 O ) |
|       跨窗口置顶拖放中转站（Shift+CapsLock）            |
|  ---------------------------------------------------  |
|  (眼) QuickLook 快速预览                     ( 关 O ) |
|       单选文件一键预览图片与文本（Ctrl+Q）              |
+-------------------------------------------------------+

已启用部分扩展状态（含快捷启动）:
+-------------------------------------------------------+
|  扩展管理                                已启用 2 / 6  |
|  开启后图标将固定在「双栏视图」前方                      |
|  ---------------------------------------------------  |
|  (树) 目录模板                      (打开)   ( O 开 ) |
|       把重复的文件目录结构保存为可复用模板              |
|  ---------------------------------------------------  |
|  (眼) QuickLook 快速预览            (打开)   ( O 开 ) |
|       单选文件一键预览图片与文本（Ctrl+Q）              |
|  ... 其余 4 项为关闭态（无「打开」按钮） ...            |
|  ---------------------------------------------------  |
|  (底部演进预留区：当前 <= 10 个扩展时折叠隐藏；         |
|   未来扩展增多或升级为分类扩展商店时在此挂载「浏览全部   |
|   扩展…」入口，点击打开独立扩展管理大窗)               |
+-------------------------------------------------------+
```

> **列表高度与演进设计**：扩展卡片区使用 `ScrollViewer`（最大高度 `420px`），底部预留独立 `Footer` 槽位（本期扩展数 <= 10 时默认 `Collapsed`）。这样日常保持轻量下拉开关体验，未来扩展增长到 10 个以上或需要分类/搜索/脚本扩展管理时，只需在底部挂载「浏览全部扩展…」打开独立管理窗，无需推倒重做。

#### b) 交互流程

```text
用户点击工具栏 ExtensionsButton
    |
    v
校验 Popup 当前开关状态
    |
    +-- 已打开 --> 关闭 Popup（点击同一按钮可切换收起）
    |
    +-- 未打开 --> 读取 ExtensionsRegistry.Snapshot() 与当前启用态 --> 展示 Popup
                      |
                      +-- 正常路径 A：用户拨动开关（关 -> 开）
                      |       --> 更新内存状态 --> 持久化 settings.json
                      |       --> 触发扩展 OnEnabled 生命周期钩子
                      |       --> 刷新工具栏图标区与分隔线
                      |       --> 该行右侧显示「打开」按钮，顶部计数 +1
                      |
                      +-- 正常路径 B：用户点击已启用项的「打开」按钮
                      |       --> 先关闭开关中心 Popup --> 再启动目标扩展（避免遮挡窗口）
                      |
                      +-- 失败路径 1：settings.json 写入失败（磁盘只读或权限异常）
                      |       --> 保持当前会话内存态生效，记录 AppStorage.Log，顶部显示非阻塞警告条
                      |       --> 提示「配置保存失败，重启后可能恢复原状态」
                      |
                      +-- 失败路径 2：DropPoint 开启时注册全局热键 Shift+CapsLock 冲突
                              --> 工具栏按钮与托盘菜单仍正常启用，记录日志
                              --> 在 DropPoint 条目下方显示副文案「快捷键已被其他程序占用，可使用工具栏按钮唤起」
```

#### c) 状态清单

- **折叠态（默认）**：触发条件为主窗口初始启动、点击 Popup 外部任意区域（含 Win32 Shell 文件列表区）或按 `Esc`；视觉标识为 `ExtensionsButton` 处于未按下态；退出条件为点击 `ExtensionsButton`。
- **展开全关态**：触发条件为首次打开开关中心且 6 项均为关闭；视觉标识为顶部显示「已启用 0 / 6」，所有条目开关处于关闭位置，不显示「打开」按钮；退出条件为拨动任意开关或收起 Popup。
- **展开部分启用态**：触发条件为至少 1 个扩展处于开启态；视觉标识为顶部显示「已启用 N / 6」，已启用行开关呈主题强调色且行内出现「打开」按钮；退出条件为全部关闭或收起 Popup。
- **保存异常告警态**：触发条件为持久化 `AppStorage.SaveSettings` 抛 I/O 异常；视觉标识为顶部副标题下方出现淡橙色提示行；退出条件为下次保存成功或收起 Popup。

#### d) 依赖关系

- **读取**：`ExtensionsRegistry.Snapshot()`、`AppSettings.Current.Extensions`、`DropPointManager` 热键注册状态。
- **写入**：`AppSettings.Current.Extensions`、`AppStorage.SaveSettings()`；单向通知 `MainWindow` 刷新工具栏、命令面板缓存与生命周期钩子。

#### e) 待决问题

无（开关中心自身形态为 `Popup`、6 项默认全关均已明确）。

---

### 第 3.2 节 主工具栏动态扩展按钮区与窄窗口溢出

#### a) ASCII 图

```text
宽窗口（>= 760px，启用 4 个扩展，无溢出）:
... 终端 属性 |      <弹性留白>      | (树) (替) (点) (眼) | (双栏) (更多) (历史) (扩展)

窄窗口（520px ~ 620px，启用 4 个扩展，可用扩展槽位仅够放 1 个，其余自动折叠）:
... 终端 属性 | <留白> | (树) (») | (双栏) (更多) (历史) (扩展)
                               |
                 点击 (») 弹出  v
                      +----------------------------+
                      | (替) 批量重命名             |
                      | (点) DropPoint 拖放中转     |
                      | (眼) QuickLook 快速预览     |
                      | -------------------------- |
                      | 管理扩展…                  |
                      +----------------------------+

全部关闭态（默认出厂外观）:
... 终端 属性 |           <弹性留白>           | (双栏) (更多) (历史) (扩展)
（无扩展图标，也无多余分隔线）
```

#### b) 交互流程

```text
触发重算（主窗口 SizeChanged / 扩展开关变化 / 双栏联动按钮显隐变化）
    |
    v
纯逻辑函数 ExtensionToolbarLayout.ComputeVisibleCount(availableWidth, enabledCount, slotWidth=30, overflowButtonWidth=26)
    |
    +-- enabledCount == 0
    |       --> 隐藏扩展区、溢出按钮、前置分隔线
    |
    +-- 全部放得下（visibleCount == enabledCount）
    |       --> 按顺序渲染全部已启用图标，显示分隔线，隐藏溢出按钮
    |
    +-- 空间不足（visibleCount < enabledCount）
    |       --> 渲染前 visibleCount 个图标 + 显示「»」溢出按钮 + 显示分隔线
    |       --> 溢出项进入「»」ContextMenu，点击菜单项与直接点击工具栏图标走同一启动方法
    |
    +-- 失败路径 1：极端窄窗（availableWidth < overflowButtonWidth + separatorWidth）
    |       --> visibleCount = 0，仅保留「»」溢出按钮，确保「双栏视图」和右侧系统按钮零裁切
    |
    +-- 失败路径 2：扩展图标资源 Kind 缺失或解析失败
            --> 回退默认 `Blocks` 图标，不抛异常阻塞工具栏渲染
```

#### c) 状态清单

- **隐藏态（全关）**：触发条件为已启用扩展数为 0；视觉标识为「双栏视图」左侧无扩展按钮及分隔线；退出条件为开启任意 1 个扩展。
- **完整展示态**：触发条件为启用数 >= 1 且工具栏剩余宽度 >= 全部图标总宽；视觉标识为所有已启用图标以 30×30 纯图标按钮平铺在「双栏视图」前方并带分隔线，悬停显示「扩展名称（快捷键）」ToolTip；退出条件为窗口变窄或增开更多扩展。
- **溢出折叠态**：触发条件为可用宽度不足以平铺所有已启用图标；视觉标识为保留前 N 个图标 + 紧跟 `»` 溢出按钮（ToolTip「更多已启用扩展」）；退出条件为拉宽主窗口或关闭部分扩展。
- **激活高亮态**：触发条件为某独立小窗或 Popup 扩展当前正处于打开状态；视觉标识为对应工具栏按钮可呈现轻描边或底色提示（推荐默认）；退出条件为对应窗口/Popup 关闭。

#### d) 依赖关系

- **读取**：`AppSettings.Current.Extensions`、已启用 `ExtensionFeature` 列表、`MainWindow` 命令栏当前可用宽度、`SyncPaneButton.Visibility`。
- **写入**：工具栏按钮集合可见性与溢出菜单项；点击事件流向统一调度器 `LaunchExtension(featureId, anchorElement)`。

#### e) 待决问题

无。

---

### 第 3.3 节 独立插件窗口外壳（`IExtensionHost` + `ExtensionHostWindow`）与多模态调度

#### a) ASCII 图

```text
统一独立插件小窗外壳（以「目录清单」640 x 520 为例）:
+-------------------------------------------------------------------+
| (表) 目录清单                                          ─  □  ×    |
+-------------------------------------------------------------------+
|  +-------------------------------------------------------------+  |
|  | 目录清单                   当前目录：D:\Projects\FileTabs     |  |
|  | 格式: CSV（Excel 表格）v  (✓)子目录 (✓)文件夹 (✓)文件 ( )隐藏 |  |
|  +-------------------------------------------------------------+  |
|  +-------------------------------------------------------------+  |
|  | 扫描结果                                    已就绪 (刷新目录) |  |
|  | 相对路径                        | 大小    | 修改时间         |  |
|  | MainWindow.xaml                 | 64 KB   | 2026-12-04 15:57 |  |
|  | ...                                                         |  |
|  +-------------------------------------------------------------+  |
|                                                         (导出…)   |
+-------------------------------------------------------------------+

后续 Popup 类轻量插件预留形态（ExtensionPresentation.Popup）:
... (轻插件图标) | (双栏) ...
         |
         v  锚定在该按钮正下方，StaysOpen=False
+------------------------------------+
| 轻插件内容区（如目录统计 / 快捷复制） |
| 宽 280~360px，无二级模态弹窗        |
+------------------------------------+
```

**6 个内置扩展的宿主映射清单：**

| 扩展 ID | 名称 | 图标（`LucideIconKind`） | 承载模式 | 默认尺寸 / 最小尺寸 | 模态与实例策略 |
|---|---|---|---|---|---|
| `folder-template` | 目录模板 | `FolderTree`（新增内联图标） | `Window` | 620×580 / 520×440 | 非模态，单实例复用 |
| `batch-rename` | 批量重命名 | `ReplaceAll`（新增内联图标） | `Window` | 640×560 / 540×420 | 非模态（配刷新选中项）或模态，单实例复用 |
| `folder-inventory` | 目录清单 | `Table2`（已有） | `Window` | 640×520 / 540×420 | 非模态，单实例复用 |
| `folder-cleanup` | 目录清理 | `BrushCleaning`（已有） | `Window` | 720×580 / 620×460 | 非模态，单实例复用 |
| `droppoint` | DropPoint 拖放中转 | `Grip`（已有） | `Custom` | 190×190 无边框置顶 | 委托 `DropPointManager`（最多 3 个托盘点） |
| `quick-look` | QuickLook 快速预览 | `Eye`（新增内联图标） | `Custom` | 960×680（随工作区 90% 限幅） | 委托 `QuickLookWindow`（单实例切换开/关） |

#### b) 交互流程

```text
MainWindow.LaunchExtension(featureId, anchorElement)
    |
    v
查询 ExtensionsRegistry 获取 feature，并捕获 BuildExtensionsContext()（基于 FocusedTab）
    |
    +-- feature.Presentation == Window
    |       |
    |       +-- _openExtensionWindows 已有该 Id 且可见
    |       |       --> 最小化则还原 Normal --> Activate() 置顶激活
    |       |
    |       +-- 尚未打开
    |               --> 创建 ExtensionHostWindow(feature, context) { Owner = this }
    |               --> 订阅 OpenPathRequested -> OpenPathInNewTab(path)
    |               --> 订阅 RefreshRequested  -> RefreshTab(focusedTab)
    |               --> 订阅 Closed -> 从 _openExtensionWindows 移除并取消后台任务
    |               --> 非模态 Show()
    |
    +-- feature.Presentation == Popup
    |       --> 锚定 anchorElement（或回退 ExtensionsButton）弹出 ExtensionPopupHost
    |
    +-- feature.Presentation == Custom
    |       --> 调用 feature.LaunchCustom(MainWindow, context)
    |
    +-- 失败路径 1：用户正在后台扫盘（目录清理/目录清单）时直接关闭窗口或停用开关
    |       --> 触发 host.Closed 事件 --> CancellationTokenSource.Cancel() 安全中止后台线程，零 UI 跨线程回写异常
    |
    +-- 失败路径 2：创建页面或启动自定义扩展抛异常
            --> 捕获异常写入 AppStorage.Log，弹出友好提示框而不导致 MainWindow 崩溃
```

#### c) 状态清单

- **未打开态**：触发条件为初始状态或窗口关闭后；视觉标识为无该插件窗口实例；退出条件为点击工具栏图标、开关中心「打开」或命令面板激活。
- **运行态（单实例）**：触发条件为窗口成功 `Show()`；视觉标识为带对应图标与标题的独立小窗，位于主窗口之上但不阻断主窗口浏览；退出条件为用户关闭窗口、主窗口退出或在开关中心关闭该扩展。
- **重唤激活态**：触发条件为窗口已打开时用户再次点击工具栏图标；视觉标识为窗口从后台或最小化状态恢复并获得焦点；退出条件为焦点移走或关闭。
- **宿主回调响应态**：触发条件为插件页面触发 `RequestOpenPath`（如目录模板新建完成）或 `RequestRefresh`（如批量重命名/目录清理执行完成）；视觉标识为主窗口实时打开新标签或刷新焦点窗格；退出条件为回调执行完毕。

#### d) 依赖关系

- **读取**：`ExtensionsRegistry`、`FocusedTab`（当前目录与 Shell 选中路径）、现有 4 个 `UserControl` 页面（`FolderTemplatePage`、`BatchRenamePage`、`FolderInventoryPage`、`DirectoryCleanupPage`）。
- **写入**：`_openExtensionWindows` 活动窗口映射表、主窗口标签页打开与焦点窗格刷新。

#### e) 待决问题

1. **批量重命名在非模态下的快照刷新**：如果用户先打开「批量重命名」小窗，再回主窗口改选了另一批文件，建议在小窗顶部提供「重新读取选中项」按钮（推荐默认）；若希望保持最小改动，也可让 `batch-rename` 单项设为模态 `ShowDialog()`。

---

### 第 3.4 节 DropPoint 与 QuickLook 收编改造

#### a) ASCII 图

```text
DropPoint 生命周期联动示意:
+---------------------------+        开启        +----------------------------------------+
| 扩展开关中心: DropPoint    | -----------------> | 1. 工具栏「双栏视图」前出现 Grip 图标   |
| (默认关闭)                 |                    | 2. 注册全局热键 Shift+CapsLock         |
|                           |                    | 3. 系统托盘右键菜单增加「新建托盘点」    |
|                           |        关闭        | -------------------------------------- |
|                           | -----------------> | 1. 工具栏图标隐藏                      |
|                           |                    | 2. 注销全局热键并关闭所有已打开托盘点    |
|                           |                    | 3. 托盘右键移除「新建托盘点」(托盘常驻)  |
+---------------------------+                    +----------------------------------------+

QuickLook 触发与兜底示意:
用户点击工具栏 Eye 图标 / 按 Ctrl+Q / 点「更多操作 -> 快速预览」
    |
    +-- quick-look 扩展处于「关闭」态 --> 快捷键不响应，工具栏图标与更多菜单项均隐藏
    |
    +-- quick-look 扩展处于「开启」态
            +-- 焦点窗格恰好单选 1 个真实文件/文件夹 --> 打开或关闭 QuickLookWindow
            +-- 未选中任何项 / 多选 / 选中虚拟项     --> 点击图标时给出轻提示（不静默吞掉）
```

#### b) 交互流程

```text
启动 FileTabs（App.xaml.cs）
    |
    v
始终调用 DropPoints.EnsurePersistentTray() 保证常驻托盘
    |
    +-- IsExtensionEnabled("droppoint") == true
    |       --> DropPoints.Start(main) 注册全局热键与托盘菜单项
    |
    +-- IsExtensionEnabled("droppoint") == false（默认）
            --> 不注册全局热键，托盘文案显示「FileTabs」，无「新建托盘点」菜单项

用户在设置页（SettingsWindow）浏览「行为」分区
    |
    v
不再展示独立的「启用拖放中转」复选框，替换为一行只读提示：
「拖放中转、快速预览等扩展请在工具栏右上角「扩展」中按需开启。」

失败路径 1：用户关闭 DropPoint 开关时屏幕上已有 2 个包含暂存文件的托盘点
    --> 立即调用 DropPoints.ApplySettings() 关闭全部托盘点并释放窗口资源（不删除任何源文件）

失败路径 2：用户启用 QuickLook 后未选中文件直接点击工具栏 Eye 图标
    --> 若按旧逻辑静默 return，用户会误以为按钮坏了
    --> 改为在状态提示/气泡显示「请先在文件列表中选中单个文件再预览」（键盘 Ctrl+Q 仍保持静默以免误触打扰）
```

#### c) 状态清单

- **DropPoint 停用态（默认）**：触发条件为 `droppoint` 开关关闭；视觉标识为无工具栏图标、托盘菜单无「新建托盘点」、无全局热键；退出条件为在开关中心打开 `droppoint`。
- **DropPoint 启用态**：触发条件为 `droppoint` 开关开启；视觉标识为「双栏视图」前方出现 `Grip` 图标、托盘菜单含「新建托盘点」、`Shift+CapsLock` 可在任意前台程序唤起托盘点；退出条件为关闭 `droppoint` 开关。
- **QuickLook 停用态（默认）**：触发条件为 `quick-look` 开关关闭；视觉标识为无工具栏图标、「更多操作」菜单隐藏「快速预览」、`Ctrl+Q` 不拦截触发；退出条件为开启 `quick-look`。
- **QuickLook 启用态**：触发条件为 `quick-look` 开关开启；视觉标识为「双栏视图」前方出现 `Eye` 图标、「更多操作」菜单恢复「快速预览」、`Ctrl+Q` 生效；退出条件为关闭 `quick-look`。

#### d) 依赖关系

- **读取**：`AppSettings.Current`（通过统一辅助方法 `IsExtensionEnabled(string id)` 查询）、`MainWindow.FocusedTab` 选中项。
- **写入**：`DropPointManager` 热键注册与托盘菜单重建、`MainWindow._quickLookWindow` 单实例状态、`ToolbarMenu` 中 `QuickLookMenuItem` 可见性、`SettingsWindow` 界面清理。

#### e) 待决问题

1. **老用户从 v1.6.0 升级后的兼容性**：旧版 `settings.json` 默认带有 `"DropPointEnabled": true` 且没有新版扩展配置字段。硬约束是默认全部关闭；如果希望老用户不丢既有配置，可以在首次升级检测到旧文件时迁移 `DropPointEnabled`，但会与「全部默认关闭」冲突。**推荐默认**：严格执行「全部默认关闭」，旧 `DropPointEnabled` 字段标记为废弃（仅在 `ExtensionData` 中容错保留不报错），升级后由用户在扩展开关中心按需勾选。

---

## 第四章：超越竞品的差异化功能

### 第 4.1 节 多模态声明式扩展注册表（Window / Popup / Custom 统一调度）

1. **竞品为何没有这个功能**：传统 Windows 文件管理器（如 Total Commander、Directory Opus，基于公开信息的推断）早期围绕菜单命令和模态对话框构建，所有附加功能要么做成重型外部插件、要么硬编码进主界面工具栏和独立设置页，缺乏按交互轻重区分承载形态的统一声明层。
2. **本产品如何实现**：在 `ExtensionsRegistry` 中将每个扩展建模为 `ExtensionFeature` 记录，声明 `Id`、`Title`、`Description`、`Icon`、`Presentation`（`Window` / `Popup` / `Custom`）、窗口尺寸策略以及生命周期回调（`OnEnabled` / `OnDisabled`）。新增一个轻量统计插件时只需注册一条 `Popup` 声明，主工具栏动态渲染、窄窗溢出、开关中心和命令面板自动生效，无需修改主窗口 XAML。
3. **交互流程**：

```text
开发者注册 ExtensionFeature（声明 Window / Popup / Custom）
    |
    v
ExtensionsRegistry 自动同步至 4 个入口：
    +-- 扩展开关中心 Popup（自动生成卡片与开关）
    +-- 主工具栏动态区（开启后自动落在「双栏视图」前方）
    +-- 窄窗溢出菜单（宽度不足时自动接管）
    +-- 命令面板 Ctrl+Shift+P（开启后自动可检索直达）
```

4. **风险与应对**：风险是后续有开发者误把包含 `SaveFileDialog` 或 `MessageBox` 的重工具声明为 `Popup`，导致 WPF `Popup` 失去焦点自动关闭或 `Topmost` 压住系统对话框。应对方案是在 `ExtensionPresentation` XML 注释和开发者交接说明中明确规则：凡涉及二级模态窗、系统文件框或宽表格的一律用 `Window`，仅纯展示/单步直出动作使用 `Popup`。

### 第 4.2 节 工具栏零裁切自适应溢出保护

1. **竞品为何没有这个功能**：不少桌面工具栏采用简单水平 `StackPanel` 堆叠按钮，当用户自定义添加过多工具图标并把窗口拖窄分屏时，右侧关键按钮直接被视口裁掉（FileTabs 此前为防止此问题不得不把双栏按钮固定到右侧 `Grid.Column="2"`）。
2. **本产品如何实现**：利用命令栏中间 `Grid.Column="1"`（`*` 弹性列）与已知的左右固定宽度，抽离出纯静态可测算法 `ExtensionToolbarLayout.ComputeVisibleCount`，在每次尺寸变化或开关切换时精确计算工具栏最多可平铺的扩展按钮数，超出部分无缝折叠进紧贴扩展区右侧的 `»` 下拉菜单。
3. **交互流程**：

```text
用户把 FileTabs 窗口拉窄至 520px 半屏对比文件
    |
    v
MainWindow.SizeChanged 触发 ExtensionToolbarLayout 重算
    |
    v
超出宽度的扩展按钮平滑转入「»」菜单，分隔线与「双栏视图」始终完整可见
    |
    v
用户拉宽窗口后，折叠的扩展图标自动恢复平铺，顺序不变
```

4. **风险与应对**：风险是高频拖动窗口边框时反复重建按钮导致界面卡顿。应对方案是**只切换已有按钮的 `Visibility` 与更新溢出菜单集合**，不要在 `SizeChanged` 中反复 `new Button()` 或重建视觉树。

### 超预期机会

1. **工具栏图标微调顺序（P2）**：在开关中心已启用的扩展条目上提供「上移 / 下移」小按钮（或右键菜单），直接调整 `AppSettings.Extensions.Order` 顺序，实时反映到「双栏视图」前方的图标排列。
2. **独立插件小窗位置与尺寸记忆（P2）**：为每个 `Window` 类扩展持久化最近一次关闭前的 `Width` / `Height`，下次打开自动恢复，兼顾大屏与小屏用户习惯。
3. **按钮点击即时反馈（P1）**：未选中文件时点击工具栏上的 `QuickLook` 或 `批量重命名`，给出 2 秒自动消失的轻气泡提示（而非无声吞掉点击），让用户明确知道按钮已响应且缺少前置条件。

---

## 第五章：数据模型

### 5.1 扩展偏好持久化结构（嵌入 `settings.json` 的 `Extensions` 节点）

```json
{
  "version": 1, // 必填；扩展配置结构版本号，当前固定为 1，用于后续字段演进迁移
  "enabled": { // 必填；各扩展 Id 到开关状态的映射，未出现的 Id 一律视为 false（默认全关）
    "folder-template": false, // 默认值: false；目录模板开关
    "batch-rename": false, // 默认值: false；批量重命名开关
    "folder-inventory": false, // 默认值: false；目录清单开关
    "folder-cleanup": false, // 默认值: false；目录清理开关
    "droppoint": false, // 默认值: false；DropPoint 拖放中转开关（取代旧版顶层 DropPointEnabled）
    "quick-look": false // 默认值: false；QuickLook 快速预览开关
  },
  "order": { // 可选；扩展 Id 到展示序号（非负整数）的映射，默认按 ExtensionsRegistry 注册顺序
    "folder-template": 0, // 默认值: 0；数值越小越靠左
    "batch-rename": 1, // 默认值: 1
    "folder-inventory": 2, // 默认值: 2
    "folder-cleanup": 3, // 默认值: 3
    "droppoint": 4, // 默认值: 4
    "quick-look": 5 // 默认值: 5
  },
  "windowSizes": { // 可选；独立小窗最近尺寸缓存，键为扩展 Id（仅 Window 模式使用）
    "folder-cleanup": { // 仅在用户主动缩放关闭后写入
      "width": 720, // 有效范围: >= MinWidth 且 <= 当前显示器工作区宽
      "height": 580 // 有效范围: >= MinHeight 且 <= 当前显示器工作区高
    }
  }
}
```

### 5.2 运行期注册元数据模型（`ExtensionFeature` 概念结构）

```json
{
  "version": 1, // 必填；扩展描述契约版本
  "id": "folder-inventory", // 必填；全局唯一短横线标识，不可随界面文案更改
  "title": "目录清单", // 必填；中文展示名称，用于开关中心、工具栏 ToolTip、命令面板与窗口标题
  "description": "导出目录内容为 CSV、Markdown 或 JSON。", // 必填；开关中心副标题，建议 <= 26 字
  "category": "文件整理", // 可选；默认值: "通用"；预留分类标签（如 文件整理 | 预览与查看 | 拖放与效率），供未来扩展管理窗分组筛选
  "icon": "Table2", // 必填；对应 LucideIconKind 枚举名
  "presentation": "Window", // 必填；有效枚举: Window | Popup | Custom
  "defaultEnabled": false, // 必填；默认值: false；6 个内置扩展全部为 false
  "isModal": false, // 可选；默认值: false；仅 Window 模式有效
  "defaultWidth": 640, // 可选；默认值: 640；Window 模式初始宽度（像素）
  "defaultHeight": 520, // 可选；默认值: 520；Window 模式初始高度（像素）
  "minWidth": 540, // 可选；默认值: 480；Window 模式最小宽度（像素）
  "minHeight": 420 // 可选；默认值: 380；Window 模式最小高度（像素）
}
```

### 5.3 核心设计决策说明

- **为什么用字典 `enabled` 而不是 6 个独立 `bool` 属性**：未来新增第 7、第 8 个扩展时无需修改 `AppSettings` 类定义与 JSON 字段清单，旧版文件缺少新键时自然回退 `false`，且能被 `System.Text.Json` 源生成器（`AppStorageJsonContext`）零反射序列化。
- **为什么保留顶层 `version` 并与 `ExtensionData` 配合**：FileTabs 已有降级容错机制（`AppSettings.ExtensionData`），加了 `version` 后可以清晰区分全新配置、旧版只有 `DropPointEnabled` 的配置与未来版本。
- **刻意排除的字段**：不在配置里存运行时句柄、当前选中路径快照或窗口打开状态（重启后不自动弹出上次未关闭的扩展小窗，避免干扰冷启动速度）。

---

## 第六章：技术架构

### 6.1 分层架构图

```text
+----------------------------------------------------------------------------------+
| 表示层（UI Layer）                                                                |
|  - MainWindow.xaml：右侧工具栏动态扩展按钮区 + 溢出菜单 + ExtensionSwitchCenterPopup|
|  - ExtensionHostWindow.xaml：通用独立插件小窗外壳（标题栏图标、自适应工作区边界）   |
|  - 4 个现有 UserControl 页面（仅依赖 IExtensionHost，零业务重写）                  |
|  - 现有专属窗口：DropPointWindow / QuickLookWindow                                |
+----------------------------------------------------------------------------------+
                                         |
                                         v
+----------------------------------------------------------------------------------+
| 调度与纯逻辑层（Orchestration & Pure Logic Layer，无 WPF 窗口依赖，可单元测试）     |
|  - ExtensionsRegistry：集中注册 6 个 ExtensionFeature 元数据与工厂                 |
|  - ExtensionManager / MainWindow 调度器：单实例窗口表、Popup 锚定、生命周期启停     |
|  - ExtensionToolbarLayout：纯函数计算可用宽度 -> 可见图标数与溢出切分              |
|  - ExtensionSettingsLogic：开关读写、默认全关回退、排序归一化                       |
+----------------------------------------------------------------------------------+
                                         |
                                         v
+----------------------------------------------------------------------------------+
| 基础设施与宿主适配层（Infrastructure & Host Layer）                                |
|  - AppStorage / AppStorageJsonContext：settings.json 原子落盘与源生成序列化         |
|  - LucideIcon：内联冻结 Geometry 矢量图标（新增 Eye / FolderTree / ReplaceAll）    |
|  - DropPointManager / GlobalHotKey / ShellViewQuery：托盘、热键与焦点窗格选中读取   |
+----------------------------------------------------------------------------------+
```

### 6.2 技术依赖表

| 库名 | 用途 | 为何优于替代方案 | 大致包体积 |
|---|---|---|---|
| .NET 10 WPF（`net10.0-windows`） | 原生窗口、`Popup`、`UserControl` 宿主与数据绑定 | 项目现有技术栈，零新增运行时依赖；WPF `Popup` 独立顶层 HWND 可直接覆盖 Win32 `ExplorerBrowser` 控件 | 已有（0 增量） |
| WPF-UI（`4.3.0`） | Fluent 风格按钮、ToggleSwitch、主题画刷与深浅色跟随 | 项目已引入，开关中心和独立小窗直接继承现有动态资源，保证视觉一致 | 已有（0 增量） |
| `System.Text.Json` 源生成器 | `AppSettings.Extensions` 持久化序列化 | 项目已采用 `AppStorageJsonContext`，无反射冷启动开销，保持既有启动速度 | 已有（0 增量） |
| `LucideIcon`（项目内联控件） | 渲染工具栏和开关中心矢量图标 | 替代 7.87 MB 第三方图标包，直接 `OnRender` 绘制冻结 `Geometry`，新增 3 个路径仅增不到 2 KB | < 2 KB 增量 |
| `WindowsAPICodePack-Shell`（`1.1.1`） | 通过 `ShellViewQuery` 读取 `FocusedTab` 选中文件路径 | 项目现有 Shell 宿主依赖，无需额外 COM 封装 | 已有（0 增量） |
| `xUnit`（`tests/FileTabs.Tests`） | 对 `ExtensionToolbarLayout` 与 `ExtensionSettingsLogic` 做脱离窗口的单测 | 沿用现有测试工程（`dotnet test`），可在 CI 与无头环境直接验证 | 已有（0 增量） |

### 6.3 最大架构风险与应对

- **最大风险：Win32 `ExplorerBrowser` 焦点与 WPF `Popup` 交互边界**。FileTabs 的核心内容区是 WinForms 托管的原生 Win32 `IExplorerBrowser` HWND。当用户点击 `ExplorerBrowser` 内部空白区时，WPF `Popup(StaysOpen="False")` 的自动收起在部分 Windows 消息路径下可能延迟或未触发，且 `Popup` 内若错误弹出模态对话框会导致置顶遮挡。
- **应对策略**：
  1. 复用项目已经验证通过的 `RecentLocationsPopup` 与 `MenuPopup` 配置方式（`Placement="Bottom"`、`AllowsTransparency="True"`、`StaysOpen="False"`），并在点击开关中心条目「打开」或主窗口 `Deactivated` 时显式设 `IsOpen = false`。
  2. 严格区分承载形态：4 个重工具一律走 `ExtensionHostWindow`，不放进 `Popup`。

### 6.4 可替换技术原则

推荐直接沿用项目现有的 WPF + WPF-UI 4.3.0 + 内联 `LucideIcon` + `System.Text.Json` 源生成器，不引入新 NuGet 包；若后续引入 MVVM 框架（如 CommunityToolkit.Mvvm），开关中心与宿主外壳的 ViewModel 层可平滑替换。**不可变的是**：扩展元数据集中在 `ExtensionsRegistry` 单一真源、工具栏宽度溢出计算与设置归一化保持无 WPF 依赖的纯静态函数以便单元测试、所有扩展上下文均取自 `FocusedTab` 且默认全部关闭。

---

## 第七章：交互细节

### 7.1 键盘快捷键

| 分类 | 操作 | 快捷键 | 备注 |
|---|---|---|---|
| 全局热键 | 唤起 DropPoint 拖放中转 | `Shift + CapsLock` | 仅在 `droppoint` 扩展开启时注册生效；关闭后立即注销 |
| 窗口快捷键 | 触发 QuickLook 快速预览 | `Ctrl + Q` | 仅在 `quick-look` 扩展开启时响应；可在设置页快捷键区重绑 |
| 窗口快捷键 | 打开命令面板直达已启用扩展 | `Ctrl + Shift + P` | 仅列出已启用扩展；输入「扩展」可直达开关中心 |
| 浮层与小窗 | 关闭当前激活的开关中心 / 预览窗 / 独立插件小窗 | `Esc` | 开关中心与 QuickLook 按 `Esc` 立即关闭；独立小窗有输入框聚焦时仅关闭弹窗本身或由标准系统键关闭 |

### 7.2 右键菜单与上下文菜单

**1. 扩展工具栏图标右键菜单（推荐默认，快捷管理）**

```text
右键点击「双栏视图」前方的任意扩展图标
+-- 打开 <扩展名称>
+-- -------------------------
+-- 关闭并从工具栏移除
+-- 打开扩展管理…
```

**2. 工具栏「更多操作」（`ToolbarMenu`）菜单联动**

```text
ToolbarMenu（节选）
+-- ...
+-- 在终端打开
+-- -------------------------
+-- 快速预览          Ctrl+Q   <-- 仅当 quick-look 扩展开启时显示
+-- 复制到另一窗格    Ctrl+Shift+C
+-- 移动到另一窗格    Ctrl+Shift+M
+-- -------------------------
+-- 命令面板          Ctrl+Shift+P
+-- 扩展管理                   <-- 可选快捷入口，与工具栏扩展按钮同源
+-- 设置
```

**3. 窄窗扩展溢出菜单（`»` 按钮点击）**

```text
OverflowExtensionsMenu
+-- (图标) 批量重命名
+-- (图标) DropPoint 拖放中转
+-- (图标) QuickLook 快速预览
+-- -------------------------
+-- 管理扩展…
```

### 7.3 空状态

- **工具栏扩展区空状态（默认全部关闭）**：不展示占位文字或灰框，完全折叠扩展区与前置分隔线，工具栏呈现干净默认态；CTA 为右侧「扩展」图标按钮（ToolTip：「扩展管理」）。
- **批量重命名独立小窗空选中状态**：当前焦点窗格未选中文件时，列表区展示「当前未选中任何文件或文件夹；请先在主窗口选择项目后点击“重新读取选中项”。」，主操作按钮禁用；CTA 为「重新读取选中项」。
- **目录模板 / 目录清单 / 目录清理在虚拟位置（「此电脑」「回收站」）打开**：顶部路径行提示「当前标签不在普通文件夹中，请切换到本地目录后刷新或选择保存路径」，禁用不可执行的扫描/导出按钮；CTA 为「浏览…」（目录模板）或「刷新当前目录」。

### 7.4 错误状态

| 触发条件 | 用户可见的提示信息 | 恢复操作 |
|---|---|---|
| 未选中文件或多选文件时点击工具栏 QuickLook 图标 | 轻提示：「请先在文件列表中选中单个文件再预览。」 | 在主窗口单击选中 1 个文件后重新点击图标或按 `Ctrl+Q` |
| 开启 DropPoint 时全局热键 `Shift+CapsLock` 被系统或其他软件占用 | 开关中心该项副文案提示：「全局快捷键已被占用，仍可通过工具栏按钮与托盘使用。」 | 关闭冲突软件或直接通过工具栏 Grip 图标 / 托盘菜单唤起 |
| 切换扩展开关时 `settings.json` 写入被权限或杀软拦截 | 开关中心顶部提示条：「配置保存失败，本次会话有效，重启后可能恢复。」 | 检查 `%AppData%\FileTabs` 目录写权限后再次切换开关 |
| 目录清理或目录清单扫描中遇到无权限子目录 / I/O 异常 | 独立小窗内状态栏显示「扫描失败：具体错误原因」，并保留已配置选项 | 点击「重新扫描」或取消勾选「包含子目录」后重试 |
| 已打开某独立小窗期间用户在开关中心关闭了该扩展 | 立即取消该小窗的后台任务并平滑关闭小窗，无报错弹窗 | 如误关，在开关中心重新拨开开关即可恢复入口 |

### 7.5 加载状态

- **开关中心弹出与开关切换**：本地内存与注册表查询，耗时要求低于 50ms，**不显示**加载动画。
- **独立插件小窗打开**：首帧立即渲染外壳与内容控件，耗时低于 100ms，**不显示**骨架屏；仅在内部触发磁盘扫描（`目录清理`、`目录清单`）或文件解码（`QuickLook`）时显示进度条/「正在读取…」。
- **磁盘扫描与预览加载指示器阈值**：操作耗时 **< 150ms** 时直接呈现结果不闪烁加载条；超过 **150ms** 后展示不确定进度条（`ProgressBar IsIndeterminate="True"`）并激活「取消扫描」按钮。

---

## 第八章：导出与输出系统

本模块核心产物分为两类：一是**扩展开关配置持久化输出**（`settings.json`），二是收编在独立小窗内的**文件型业务输出**（目录清单导出、目录模板生成、批量重命名撤销日志）。

### 8.1 支持的输出格式

| 格式 | 使用场景 | 质量 / 编码选项 | 备注 |
|---|---|---|---|
| JSON（`settings.json` 内 `Extensions` 节点） | 持久化 6 个扩展的开关状态、图标排序与窗口尺寸 | UTF-8 无 BOM，格式化缩进，原子临时文件替换写入 | 与现有 `AppStorage.SaveSettings` 共用落盘管道，不覆盖未知字段 |
| CSV（目录清单独立小窗） | 交付 Excel 核对目录结构与文件体积 | UTF-8 带 BOM（保证 Excel 双击不乱码），体积按字节 | 复用 `FolderInventoryService` |
| Markdown（目录清单独立小窗） | 粘贴进文档、Wiki 或项目说明 | UTF-8 无 BOM，体积格式化为可读单位（KB/MB/GB） | 复用 `FolderInventoryService` |
| JSON（目录清单独立小窗） | 脚本与自动化处理 | UTF-8 无 BOM，结构化数组 | 复用 `FolderInventoryService` |

### 8.2 输出文件结构

```text
%AppData%\FileTabs\
+-- settings.json                    # 含新增 Extensions 配置节点，记录开关/排序/小窗尺寸
+-- session.json                     # 原有标签会话（不受本次改造影响）
+-- folder-templates.json            # 目录模板独立小窗读写数据（原样保留）
+-- rename-history.json              # 批量重命名最近一次撤销记录（原样保留）
+-- app.log                          # 记录扩展开关变更失败、DropPoint 热键冲突与异常堆栈

<用户选定导出目录>\
+-- 清单-FileTabs-20261204-1605.csv  # 目录清单独立小窗导出产物示例
```

### 8.3 批量处理流程（配置变更与多扩展联动批处理）

```text
用户在开关中心连续切换多个扩展开关
    |
    v
按单次点击顺序同步更新内存态（不可并行，保证状态顺序确定）
    |
    +---> 分支 1（UI 线程串行）：更新工具栏按钮集合 + 重算溢出 + 同步 ToolbarMenu 可见性
    |
    +---> 分支 2（UI 线程串行）：执行生命周期钩子（DropPoint 注册/注销热键；关闭被停用的独立小窗）
    |
    +---> 分支 3（可防抖合并落盘）：写入 settings.json（原子写临时文件并覆盖，防连续拨动写冲突）
```

---

## 第九章：开发优先级

- **P0** - 没有这个，产品根本无法使用。交付标准：功能可用，不需要完美。
  - 在 `AppSettings` 与 `AppStorageJsonContext` 新增版本化 `Extensions` 配置模型，确保全新默认 6 项全关。
  - 升级 `ExtensionsRegistry`，注册全部 6 个扩展（目录模板、批量重命名、目录清单、目录清理、DropPoint、QuickLook）并声明 `Presentation` 与尺寸元数据。
  - 抽象 `IExtensionHost` 与通用 `ExtensionHostWindow`（单实例非模态外壳 + 实时打开路径/刷新回调），将 4 个现有 `UserControl` 迁入独立小窗。
  - 将 `ExtensionsWindow` 替换为锚定在 `ExtensionsButton` 下方的「扩展开关中心 Popup」，支持拨动开关即时生效与快捷打开。
  - 在主窗口 `SecondPaneButton`（双栏视图）前方实现动态扩展图标区与前置分隔线；移除旧硬编码 `DropPointButton` 及设置页重复的 DropPoint 开关。
  - 联动 DropPoint（热键 + 托盘菜单 + 关闭时销毁已有托盘点）与 QuickLook（`Ctrl+Q` + 更多操作菜单项）生命周期。
  - `BuildExtensionsContext()` 改为读取 `FocusedTab`，确保双栏视图副窗格生效。

- **P1** - 没有这个，用户第一次体验后不会回来。交付标准：功能完整，体验有连续性。
  - 实现纯逻辑 `ExtensionToolbarLayout` 窄窗口溢出计算与 `»` 溢出菜单，确保 520px 最小窗口宽度下零裁切。
  - 在 `LucideIcon.cs` 内联补入 `Eye`、`FolderTree`、`ReplaceAll` 图标，解决 `batch-rename` 与左侧重命名 `Pencil` 撞车问题。
  - 精简右侧 `ExtensionsButton` 为统一尺寸的纯图标按钮，释放工具栏宽度；命令面板（`Ctrl+Shift+P`）按已启用扩展动态过滤并增加「管理扩展」入口。
  - 为独立小窗补充「重新读取当前目录 / 选中项」动作，以及无选中项点击 QuickLook 时的轻提示。
  - 编写 `ExtensionToolbarLayout` 与 `ExtensionSettingsLogic` 单元测试并全部通过 `dotnet test`。

- **P2** - 有了这个，用户会把产品推荐给别人。交付标准：稳定且有辨识度。
  - 工具栏扩展图标右键菜单（打开 / 关闭并移除 / 打开扩展管理）及已打开小窗对应图标的高亮状态指示。
  - 在开关中心支持调整已启用扩展图标顺序（写入 `Extensions.Order` 并实时反映到工具栏）。
  - 记住每个 `Window` 类扩展上次关闭前的窗口尺寸（写入 `Extensions.WindowSizes` 并做多屏工作区边界夹取）。
  - 预留并打通 `ExtensionPresentation.Popup` 通用锚定容器（附一个开发期测试桩验证锚定与自动收起）。

- **P3** - 有了这个，一部分用户会付费或强烈倡导。交付标准：精致且有完整文档。
  - 完善开发者扩展接入文档（`docs/extensions-dev-guide.md`），写明 `Window` 与 `Popup` 选型规范和接入步骤。
  - 为每个独立小窗支持自定义快捷键绑定（接入现有 `SettingsWindow` 快捷键配置体系）。
  - 启用开关中心 Popup 底部的「浏览全部扩展…」演进入口：当内置扩展超过 10 个时打开带分类筛选、搜索与详情说明的独立扩展管理窗，并探索安全可控的「脚本命令型扩展」（JSON 清单调用本机脚本并注入当前目录/选中路径），而不直接开放高风险第三方 DLL 加载。

---

## 第十章：性能指标

| 指标名称 | 目标值 | 测量方法 | 劣化阈值 |
|---|---:|---|---:|
| 开关中心 Popup 弹出耗时 | <= 40ms | 在 `ExtensionsButton_Click` 入口至 Popup `Opened` 事件用 `Stopwatch` 计时（10 次均值） | > 100ms |
| 拨动扩展开关到工具栏图标渲染完成耗时 | <= 30ms | 从 ToggleSwitch `Checked`/`Unchecked` 触发到工具栏 `LayoutUpdated` 计时 | > 80ms |
| 独立插件小窗首帧弹出耗时 | <= 120ms | 从工具栏图标 `Click` 至 `ExtensionHostWindow.ContentRendered` 计时 | > 250ms |
| 窗口拖拽缩放重算工具栏溢出单帧耗时 | <= 2ms | 在 `SizeChanged` 处理器内用 `Stopwatch` 测量纯计算与 `Visibility` 切换耗时 | > 8ms |
| 默认全关状态冷启动增量耗时 | <= 5ms | 运行项目 `tools/measure-startup.ps1` 对比重构前后启动到首屏就绪时间 | > 20ms |
| 新增内联 Lucide 图标带来的可执行文件体积增量 | <= 4KB | 对比 `dotnet publish` 产出的 `FileTabs.exe` 字节大小 | > 20KB |
| 连续开关 50 次扩展后的托管内存增长 | <= 2MB | 反复开关 6 个扩展并触发 `GC.Collect()` 后对比 `GC.GetTotalMemory(true)` | > 10MB |

---

## 第十一章：开发者交接说明

你好，接下来由你负责在 `d:\Projects\FileTabs` 仓库落地本次改造。请务必先通读以下要点，严格守住硬约束，再开始修改代码。

### a) 实现顺序建议

1. **第一步：纯数据与纯逻辑层（解锁单测与所有上层调用）**
   - 修改 `AppStorage.cs`（含 `AppSettings` 与 `AppStorageJsonContext`），新增 `ExtensionSettings` 数据结构并写好默认全关与顺序归一化辅助方法（独立放到可测静态类 `ExtensionSettingsLogic`）。
   - 新增 `ExtensionToolbarLayout` 纯静态类，实现可用宽度到可见图标数的计算，并在 `tests/FileTabs.Tests/` 补齐单元测试，先跑通 `dotnet test`。
2. **第二步：扩展注册表与独立小窗外壳（解锁 4 个既有页面迁移）**
   - 在 `LucideIcon.cs` 补入 `Eye`、`FolderTree`、`ReplaceAll` 三个矢量路径（严格沿用现有 `GetPathData` 冻结 Geometry 方式）。
   - 升级 `ExtensionsRegistry.cs`：新增 `ExtensionPresentation`（`Window` / `Popup` / `Custom`）、尺寸与图标元数据，并注册全部 6 个扩展。
   - 新增 `IExtensionHost` 接口和 `ExtensionHostWindow.xaml(.cs)`，把 `FolderTemplatePage`、`BatchRenamePage`、`FolderInventoryPage`、`DirectoryCleanupPage` 的构造函数参数从 `ExtensionsWindow` 替换为 `IExtensionHost`，并将 `RequestedOpenPath` / `RefreshRequested` 改为实时事件回调。
3. **第三步：收编 DropPoint 与 QuickLook（消除双份真源）**
   - 让 `App.xaml.cs`、`DropPointManager.cs`、`MainWindow.xaml.cs` 统一通过 `AppSettings.Current.IsExtensionEnabled("droppoint")` 与 `IsExtensionEnabled("quick-look")` 判定开关，清理 `SettingsWindow.xaml(.cs)` 中重复的 `DropPointEnabledCheckBox`（替换为引导提示），同步控制 `ToolbarMenu` 中 `QuickLookMenuItem` 显隐与 `Ctrl+Q` 快捷键拦截。
4. **第四步：主窗口工具栏动态区与开关中心 Popup（完成端到端闭环）**
   - 在 `MainWindow.xaml` 移除旧 `DropPointButton`，在 `SecondPaneButton` 前方加入扩展图标容器、`»` 溢出按钮与条件显示的 `FileTabs.CommandSeparator`；将原 `ExtensionsWindow` 替换为锚定 `ExtensionsButton` 的 `ExtensionSwitchCenterPopup`（旧 `ExtensionsWindow.xaml(.cs)` 确认无残留引用后移除）。
   - 修改 `BuildExtensionsContext()` 改为读取 `FocusedTab`；更新 `BuildCommandPaletteItems()` 仅纳入已启用扩展并直达新调度器 `LaunchExtension`。

### b) 最可能导致返工的三个决策

1. **决策一：DropPoint 关闭时不能把常驻系统托盘图标一起删掉**
   - **安全的默认选择**：完全保留 `App.xaml.cs` 中的 `DropPoints.EnsurePersistentTray()` 逻辑；关闭 `droppoint` 开关时只注销 `Shift+CapsLock` 全局热键、关闭所有已开 `DropPointWindow`、从托盘右键菜单移除「新建托盘点」并把托盘提示文案改为「FileTabs」。
   - **何时改变方向**：如果托盘菜单点击或关闭主窗口找回流程被破坏，说明 `DropPointManager.ApplySettings()` 误触了 `RemoveTray()`，必须立即回退修复。

2. **决策二：工具栏窄窗溢出重算不要在 `SizeChanged` 里频繁重建 WPF 控件**
   - **安全的默认选择**：仅在「扩展开关变化 / 排序变化」时重建一次按钮列表，在 `SizeChanged` 时只运行 `ExtensionToolbarLayout.ComputeVisibleCount` 并切换按钮 `Visibility` 与更新溢出菜单数据源。
   - **何时改变方向**：如果在 520px 窗口宽度下发现 `SecondPaneButton` 仍被顶出右侧或出现水平裁切，说明左侧按钮固定宽估算偏小，应改为实测 `ActualWidth`（左侧 StackPanel + 右侧固定按钮）再扣减余量。

3. **决策三：4 个工具页面从模态迁移到非模态后的「目录/选中项过期」问题**
   - **安全的默认选择**：`folder-template`、`folder-inventory`、`folder-cleanup` 采用非模态单实例；`batch-rename` 优先非模态并在卡片右上角加一个「刷新选中项」按钮（重读 `FocusedTab` 选中列表）；若在测试中发现 `BatchRenamePage` 的内部初始化假设强依赖一次性构造快照，则可将 `batch-rename` 的 `IsModal` 设为 `true` 作为安全回退。
   - **何时改变方向**：如果非模态下关闭窗口前用户切换了标签页导致 `RefreshRequested` 刷错了标签，应让 `IExtensionHost` 在打开时记住来源目录路径，仅当当前焦点窗格仍在该目录时才触发刷新。

### c) 哪里要严格，哪里可以灵活

- **第一章（产品概述与约束分层）**：**约束**。6 项默认全关、图标位于「双栏视图」前方、DropPoint 与 QuickLook 收编、4 个工具走独立小窗均不可擅自更改。
- **第二章与第三章（布局、模块交互、6 个扩展映射）**：核心位置、形态分类与生命周期联动为**约束**；开关中心卡片的字号/内边距、轻提示实现方式为**建议**，你可按 FileTabs 现有 Fluent 样式微调。
- **第五章（数据模型）**：JSON 节点与 `version` 字段语义为**约束**，且必须兼容 `AppStorageJsonContext` 源生成器；C# 内部类名与字段顺序为**建议**。
- **第六章（技术架构）**：不引入额外 NuGet 依赖与保持纯逻辑可测为**约束**；窗口外壳与 Popup 容器的内部类拆分方式为**建议**。
- **第七章至第十章（交互细节、优先级、性能指标）**：P0 范围、窄窗不裁切、性能阈值与错误兜底为**约束**；P2 的拖拽调序和窗口尺寸记忆可在 P0/P1 全部验收通过后再顺手落地。

### d) 已知的未知项

1. **此处未解决：老用户升级 `settings.json` 中已有 `DropPointEnabled: true` 时的迁移偏好**。本 PRD 默认按用户明确指令「默认全部关闭」处理，不自动开启 `droppoint`；但若后续产品方希望老用户无感保留已启用的 DropPoint，需在首次加载检测到旧 `DropPointEnabled == true` 且缺少 `Extensions` 节点时做一次性迁移。实现时请在 `ExtensionSettingsLogic` 里把迁移入口单独隔成纯函数，便于一行切换策略。
2. **此处未解决：独立插件小窗是否需要出现在 Windows 任务栏（`ShowInTaskbar`）**。旧版 `ExtensionsWindow` 为 `ShowInTaskbar="False"` 且 `Owner = MainWindow`。推荐默认继续保持 `ShowInTaskbar="False"`（非模态子窗跟随主窗口，不弄乱任务栏），如果实际使用中发现用户希望用 `Alt+Tab` 单独切到「目录清理」窗口，可再评估放开。
3. **此处未解决：`Eye` / `FolderTree` / `ReplaceAll` 三个新增图标的精确 Lucide SVG Path 数据**。你需要在实现时从官方 Lucide 24×24 图标集提取准确的单路径/合并路径并确认 `LucideIcon.OnRender` 的 Y 轴翻转矩阵下方向正确（参考 `LucideIcon.cs` 现有图标的路径坐标约定）。

### e) 验收剧本

- **验收剧本 1（默认全关与持久化）**：在 Windows 环境删除或备份本地 `%AppData%\FileTabs\settings.json` 后冷启动 FileTabs，观察主窗口「双栏视图」按钮左侧应无任何扩展图标与多余分隔线；点击右上角「扩展」图标弹出开关中心，确认 6 个扩展开关全部为关闭且计数显示「已启用 0 / 6」；依次打开「目录模板」与「目录清单」，观察「双栏视图」前方立即出现对应 2 个图标及右侧分隔线；关闭并重启 FileTabs，用查看 `settings.json` 中的 `Extensions.enabled` 与主窗口实际截图验证 2 个图标原样恢复。
- **验收剧本 2（独立小窗单实例与双栏上下文）**：开启双栏视图，在右侧副窗格进入一个本地测试文件夹并选中 2 个文件；在扩展中心开启「批量重命名」与「目录清理」；分别点击工具栏上对应图标，应各自弹出独立小窗且默认目录/选中项与副窗格一致；不关闭「目录清理」窗口，切回主窗口点击另一个文件夹，再次点击工具栏「目录清理」图标应置顶激活已有窗口而不是重复开出第二个窗口；通过操作截图与窗口数量验证。
- **验收剧本 3（DropPoint 与 QuickLook 生命周期收编）**：在「扩展」开关中心关闭「DropPoint」与「QuickLook」时，验证「双栏视图」前无对应图标、`Shift+CapsLock` 与 `Ctrl+Q` 均不触发、「更多操作」菜单隐藏「快速预览」、设置页中不再存在独立的「启用拖放中转」复选框，且系统托盘图标依然常驻可右键退出；随后在开关中心打开两项，验证工具栏出现 `Grip` 与 `Eye` 图标、按下 `Shift+CapsLock` 弹出托盘点、单选图片文件点击 `Eye` 图标或按 `Ctrl+Q` 弹出 `QuickLookWindow`；再关闭「DropPoint」开关，验证屏幕上已打开的托盘点立即关闭且 `Shift+CapsLock` 失效；用日志 `app.log` 与交互录屏/截图验证。
- **验收剧本 4（520px 窄窗口零裁切）**：在开关中心开启全部 6 个扩展，将 FileTabs 主窗口宽度拖拽缩小至最小宽度 520px（同时切换开启/关闭双栏联动按钮），验证「双栏视图」、更多操作、最近访问、扩展管理 4 个右侧入口始终完整可见无任何裁切，放不下的扩展图标自动收进 `»` 溢出菜单且从溢出菜单点击仍能正常打开对应独立小窗；用 520px 宽度截图验证。
- **验收剧本 5（构建与自动化单测回归）**：在项目根目录执行 `dotnet build FileTabs.csproj` 与 `dotnet test tests/FileTabs.Tests/FileTabs.Tests.csproj`，验证零编译错误、既有全部用例及新增的 `ExtensionToolbarLayout`、`ExtensionSettingsLogic` 单元测试全部通过，输出完整终端日志作为证据。
