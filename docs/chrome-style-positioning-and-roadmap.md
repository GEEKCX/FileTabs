# FileTabs：Chrome 式资源管理器 — 定位与路线图

> 本文定义 FileTabs 的产品定位、与同类工具的差异、现状到 Chrome 范式的映射，以及分三期路线图。
> 基线：v1.6.1（master，HEAD `a80fe73`）。本文只描述事实与建议，不执行任何仓库操作。
> 地址栏那一行的具体改进（面包屑折叠、行内计数、响应式档位等）已有专项研究，**本文件不重复**，另见 [`docs/arke-addressbar-study.md`](./arke-addressbar-study.md)。

---

## 一、定位：FileTabs =「文件领域的 Chrome」

**核心命题**：Chrome 把 web 变成「标签 + 地址栏 omnibox + 扩展 + 配置文件 + 会话恢复 + 命令面板」；FileTabs 把同一套范式搬到 Windows 文件系统。底层依然是**原生 Windows Explorer Shell 视图**——文件列表、右键菜单、缩略图、预览面板全部来自系统，不是自绘列表。这是 FileTabs 与所有竞品的根本差异：别人在「重新实现一个文件管理器」，FileTabs 在「给真正的 Explorer 装上 Chrome 的外壳与神经中枢」。

### 是什么

- 一个 Windows 10/11 x64 上的多标签文件管理器（WPF / .NET 10，MIT）。
- 每个标签承载原生 Explorer 视图，因此系统级的右键菜单、文件关联、缩略图、预览窗格、拖放语义全部保真。
- 在原生视图之上补齐 Chrome 式的交互层：标签、命名工作区、书签栏、会话恢复、Ctrl+L 地址编辑 / Ctrl+F 全盘搜索、Ctrl+Shift+P 命令面板、默认全关的扩展开关中心、双栏与 QuickLook。
- 一个可被外部工具脚本驱动的文件浏览中枢（v1 只读 + 导航集成 API）。

### 不是什么

- **不是自绘列表的文件管理器**：不替换、不模拟 Explorer 的列表控件；能显示的列、缩略图、右键动作取决于 Shell 本身。
- **不是 Chrome 插件生态的移植**：扩展是仓内 6 个内置功能的开关中心，不是第三方 DLL/脚本插件市场，也不做沙箱。
- **不是多用户 / 账号同步工具**：配置文件维度目前是「命名工作区 + 每次会话恢复」，没有账号系统或云同步。
- **不是文件写操作自动化平台**：集成 API 明确只读 + 导航，`run` 只有三个白名单动作，没有删除/移动/重命名。
- **不是 Everything 的替代品**：Everything 可选，只影响全局搜索；未安装时其它功能照常可用。

### 给谁用

- **开发者 / 文字工作者**：十几个项目目录来回切，标签 + 工作区 + Ctrl+Shift+T 比反复开 Explorer 省时间；键盘优先，快捷键可重绑。
- **设计师 / 运营 / 资料归档者**：批量改名、目录模板、目录清单、QuickLook 预览、DropPoint 跨窗口拖文件；双栏下可对照源文件与目标目录。
- **系统管理员 / 自动化用户**：需要脚本查询当前标签状态、打开目录、刷新视图，但不允许脚本误删文件——只读 API 是安全边界。
- **共同特征**：用 Windows 原生文件操作，但受够了原生 Explorer「一次一个窗口、关掉就没了」的工作方式。

---

## 二、与 Chrome / 原生 Explorer / 同类多标签管理器对比

| 维度 | Chrome（浏览器） | 原生 Explorer | 同类多标签管理器（通称） | FileTabs 的差异化 |
|---|---|---|---|---|
| 标签范式 | 标签是一等公民：拖拽、固定、休眠、重开关闭标签 | 传统上窗口级，Win11 有标签但跨窗口管理较弱 | 多数支持标签 + 双栏，但与 Shell 集成深浅不一 | Chrome 式标签条 + 固定/拖拽/复制/关闭其他；每标签独立视图、滚动位置与历史；Ctrl+Shift+T 复现 |
| 地址栏与搜索 | omnibox 把 URL/搜索/建议合一 | 地址栏 + 独立搜索框，本地搜索范围有限 | 常见内建搜索，部分走 Everything | Ctrl+L 编辑地址 + 面包屑 + Ctrl+F Everything 全盘搜索与类型/范围过滤；**地址栏行的细化见 `arke-addressbar-study.md`** |
| 扩展模型 | 大规模第三方扩展市场 | 不支持 | 少数有插件体系，能力参差 | 6 个内置扩展默认全关、按需开启、单实例非模态宿主；保障工具栏洁净，但**不是第三方生态**（限制） |
| 会话恢复 | 崩溃/重启后恢复标签 | 依赖系统或第三方 | 部分支持 | session.json + `.bak` 自动恢复 + 崩溃恢复对话框 + Ctrl+Shift+T，恢复是硬承诺 |
| 工作区 / 配置文件 | 多配置文件隔离账号/扩展/书签 | 无对等概念 | 少数有「工作区」，多仅存路径组 | 命名工作区快照（Ctrl+S/Ctrl+O，workspaces.json）对应配置文件雏形；**尚未做到书签/扩展按工作区隔离** |
| 原生视图保真 | 不适用（渲染 web） | 原生 Shell 视图，100% 保真 | 多为自绘列表，原生右键/缩略图/预览常打折 | **直接承载 ExplorerBrowser Shell 视图**，原生语义零损失——这是最根本的护城河 |
| 命令面板 | Ctrl+Shift+P / 命令菜单 | 无 | 少见 | Ctrl+Shift+P 命令面板（`CommandPaletteLogic.cs`），已注册扩展动作，仍可扩展工作区/书签动作 |
| 集成 API | 扩展 API 面向网页，非本地文件 | 无对等 | 少见且常带写风险 | v1 命名管道协议：**只读 + 导航**，`run` 白名单仅 refresh/new-tab/quick-look；脚本可控但不越权 |
| 附加效率工具 | 由扩展提供 | 无 | 各异 | QuickLook（Ctrl+Q 图片/文本浮层预览）、DropPoint（Shift+CapsLock 跨窗口拖放中转）内置且受开关控制 |

> 说明：Chrome 的世界是 web 页面与 URL，FileTabs 的世界是本地路径与 Shell 项；「像 Chrome」指交互范式与管理模型，不是把浏览器能力硬套到文件系统。

---

## 三、现状盘点：Chrome 范式 → FileTabs 映射

| Chrome 范式 | FileTabs 对应物 | 状态 | 证据 / 入口 |
|---|---|---|---|
| 标签页 | Chrome 式标签条：固定、拖拽排序、复制、关闭其他/右侧；每标签独立视图与历史 | **已有** | `BrowserTab.cs`；Ctrl+T/W、Ctrl+Left/Right |
| omnibox（地址 + 搜索 + 建议） | Ctrl+L 编辑地址 + 面包屑导航；Ctrl+F Everything 全盘搜索，类型/范围过滤，2 秒超时保护 | **部分** | `MainWindow.xaml.cs`（地址区、`BuildBreadcrumbs`）；地址栏行细化另见 `docs/arke-addressbar-study.md`。搜索与地址未合并为单一输入框 |
| 扩展 | 6 个内置扩展默认全关的开关中心：目录模板、批量重命名、目录清单、目录清理、DropPoint、QuickLook | **部分** | `ExtensionsRegistry.cs`、`ExtensionSettingsLogic.cs`、`ExtensionHostWindow.xaml(.cs)`；无第三方 DLL 生态 |
| 配置文件 | 命名工作区快照（保存/切换一组标签）+ 会话恢复承载状态 | **部分** | `Ctrl+S`/`Ctrl+O`，`workspaces.json`，`AppStorage.cs`；无多配置文件隔离与账号 |
| 会话恢复 | 退出原样还原标签；崩溃同步保存会话；`.bak` 自动恢复；Ctrl+Shift+T | **已有** | `session.json`、`AppStorage.cs`、`CrashRecoveryWindow`、快捷键表 |
| 命令面板 | Ctrl+Shift+P 命令面板，扩展注册后同步出现 | **已有** | `CommandPaletteLogic.cs`、`CommandPaletteWindow.xaml(.cs)` |
| 书签栏 | 拖入文件/文件夹即可，点击直达，支持新标签打开/打开所在位置/重命名 | **已有** | `bookmarks.json`；README「书签栏」 |
| 双栏浏览 | 并排浏览 + Ctrl+Shift+C/M 复制/移动选中项到另一窗格 + 可开关的跟随导航 | **已有（Chrome 无对等）** | `DualPaneSyncLogic.cs`、`PaneTransferLogic.cs`；Chrome 不管理本地文件 |
| 快速预览（QuickLook） | 选中图片/文本按 Ctrl+Q 浮层预览；云端占位防护 | **已有（扩展）** | `QuickLookLoader.cs`、`QuickLookWindow.xaml(.cs)`、`CloudFileGuard.cs` |
| 拖放中转（DropPoint） | Shift+CapsLock 唤起临时托盘点，跨窗口拖入/拖出 | **已有（扩展）** | `DropPointManager.cs`、`DropPointWindow.cs`；`docs/droppoint-prd.md` |
| 集成 API | v1 命名管道：state / commands / open / run（refresh、new-tab、quick-look），只读+导航 | **已有（Chrome 无对等）** | `IntegrationApi.cs`、`InstanceMessage.cs`、`docs/integration.md` |
| 键盘快捷键体系 | 全部可在设置中重绑（Ctrl/Alt/Shift + A-Z、F5、方向键） | **已有** | `ShortcutBindings.cs`，设置 → 快捷键 |
| 下载管理 | 无下载概念 | **缺失 / 不适用** | 浏览器语义，本地文件系统无对应流程 |
| 账号同步 / 表单自动填充 | 无账号系统、无云同步、无表单 | **缺失** | 当前为单机中文产品；如要做同步需另立议题 |

**结论**：Chrome 范式的「骨架」（标签、会话、命令面板、扩展开关、工作区）已到位；差距集中在「 omnibox 统一入口（地址与搜索尚未合一）」「配置文件的隔离深度」「扩展生态边界」三处，以及浏览器专有能力（下载/账号）本就不适用。

---

## 四、路线图

> 每个功能点包含「目标 / 为什么像 Chrome / 验收口径」。实现方向均基于现有 WPF/.NET 架构；标「愿景」者为需评估的方向，不是承诺。

### 近期（0–3 月）：把已有能力连成 Chrome 式闭环

**1. omnibox 统一入口：地址编辑 + 全盘搜索 + 建议**
- **目标**：在 `MainWindow.xaml.cs` 的地址区把 Ctrl+L 编辑态与 Ctrl+F Everything 搜索串成一条逻辑入口：输入路径走导航，输入非路径词走搜索；建议列表复用现有 `AddressSuggestPopup` 与 Everything 结果过滤。
- **为什么像 Chrome**：Chrome 的 omnibox 一个框同时承担 URL、搜索词和建议；用户不必判断「这是地址还是搜索」。
- **验收口径**：按 Ctrl+L 输入 `D:\Projects` 回车进入该目录并复用已开同路径标签；输入无路径分隔符的词回车触发 Everything 搜索并显示过滤结果；未安装 Everything 时地址导航照常工作。**地址栏行的布局/面包屑/计数改进不在此项范围，另见 `arke-addressbar-study.md`。**

**2. 工作区升级为配置文件雏形**
- **目标**：在 `AppStorage.cs` 的 workspaces.json 里为工作区增加「关联书签子集 + 扩展启用集」字段（向后兼容旧文件）；`Ctrl+S`/`Ctrl+O` 保存切换时一并恢复；扩展开关状态仍以 settings.json 为全局默认。
- **为什么像 Chrome**：Chrome 配置文件隔离书签与扩展；FileTabs 先用工作区做到「开发/设计两套环境一键切换」。
- **验收口径**：工作区 A 启用 QuickLook、工作区 B 不启用；切换到 B 后工具栏 QuickLook 图标与 Ctrl+Q 立即失效，切回 A 恢复；旧版 workspaces.json 能无损加载并自动补默认值；`.bak` 恢复路径仍有效。

**3. 命令面板补齐工作区/书签/扩展动作**
- **目标**：扩展 `CommandPaletteLogic.cs` 的动作源，注册「切换到工作区 X」「打开书签 Y」「启用/禁用扩展 Z」；保持 Ctrl+Shift+P 入口与现有扩展注册机制一致。
- **为什么像 Chrome**：Chrome 命令菜单让任何功能都可键盘直达；命令面板是 FileTabs 的「键盘版开始菜单」。
- **验收口径**：Ctrl+Shift+P 输入 `工作区` 能看到已命名工作区并执行切换；关闭扩展后其命令同步从面板消失；自动化用例覆盖动作注册与检索。

### 中期（3–6 月）：从「能恢复」到「可编排」

**4. 集成 API v2：命名管道只读+导航扩展**
- **目标**：在 `IntegrationApi.cs` + `docs/integration.md` 增加 v2：`state` 返回焦点窗格与每标签工作区归属、`commands` 暴露工作区切换与书签打开（白名单导航动作），保持 v1 全部行为；严禁写入类命令。
- **为什么像 Chrome**：Chrome 的扩展 API 允许外部程序与浏览器协作；FileTabs 让脚本成为「文件工作流扩展」，但守住只读边界。
- **验收口径**：`FileTabs.exe --api '{"v":2,"cmd":"state"}'` 返回焦点窗格路径；`run` 传入 `delete` 等非白名单 id 返回 `unknown or unsafe command`；v1 客户端不回归；三种传输（CLI/管道/WM_COPYDATA）均通过。

**5. 双栏与扩展的焦点一致性**
- **目标**：Audit 并统一 QuickLook、批量重命名、目录清单、目录清理、DropPoint 在双栏模式下取 `FocusedTab`（`DualPaneLogic.ResolveFocusedTab`）而非 `_active`；补回归测试。
- **为什么像 Chrome**：Chrome 的多窗口/分屏语义里，「当前活动区域」必须明确；FileTabs 的双栏是原生视图寄生在 WPF 里，焦点错位会直接作用错文件。
- **验收口径**：双栏各打开不同目录，焦点在右栏时 Ctrl+Q 只预览右栏选中项、批量重命名只列右栏文件；测试覆盖 F5/R 刷新作用于焦点窗格（已有基础）。

**6. 会话恢复与数据健康的持续加固**
- **目标**：基于 `AppStorage.cs` 的 `.bak`/`.bad` 机制补充工作区/扩展状态的恢复用例；明确「恢复最近备份」对新增字段的兼容策略，避免新版本写坏旧文件。
- **为什么像 Chrome**：Chrome 把「会话不丢」当作默认承诺；工作区一旦承载配置文件语义，恢复失败代价从「丢标签」升到「丢环境」。
- **验收口径**：注入损坏的 workspaces.json 后启动自动用 `.bak` 恢复并在 app.log 记录；新旧版本混写后字段不丢失；`dotnet test tests/FileTabs.Tests` 全绿。

### 远期（6–12 月，愿景 / 需评估）

**7. 扩展声明式元数据与精选清单（愿景）**
- **目标**：在 `ExtensionsRegistry.cs` 的 `ExtensionFeature` 上增加版本、权限声明、来源标记；评估一份离线维护的「精选扩展清单」，仍不加载第三方 DLL。
- **为什么像 Chrome**：Chrome 用清单 + 权限提示建立信任；FileTabs 可在保持内置安全的前提下获得可扩展感。
- **验收口径**：先出设计文档与安全评估；任何清单只声明能力、不执行外部代码；默认全关策略不变。

**8. 跨设备配置文件同步（愿景 / 需评估）**
- **目标**：调研把工作区配置（路径、书签、扩展开关）导出为可移植文件，通过用户自管的云盘同步。
- **为什么像 Chrome**：Chrome 登录即同步配置文件；FileTabs 可做「无账号的可移植配置文件」。
- **验收口径**：仅做可行性评估与原型设计；不引入账号体系；不写任何真实云端；明确 Windows 路径差异带来的限制。

**9. 原生 Shell 视图的可访问性与主题一致性（持续）**
- **目标**：延续性能与可访问性审计（`docs/2026-11-29-performance-a11y-audit.md`），在新增功能时保持 UIA 名称、深浅主题与低延迟。
- **为什么像 Chrome**：成熟浏览器把可访问性做成基线；原生 Shell 的 HwndHost airspace 使这一点在 FileTabs 更脆弱。
- **验收口径**：新增按钮均有 AutomationProperties.Name；现有 UI Automation 用例不回归；`FileTabs.exe --bench` quick 模式关键路径数量级不变。

---

## 五、GitHub 仓库优化建议（只写建议，本轮不执行）

> 以下均为建议，**本轮没有修改 description / topics / README / Release，也没有 push**；由主人验收后决定是否执行。

### description 候选（当前：`Windows 多标签文件管理器：直接承载原生 Explorer 视图，提供标签页、命名工作区、书签栏、会话恢复与 Everything 全盘搜索。`）

1. `Windows 文件领域的 Chrome：原生 Explorer 视图 + 标签 / 工作区 / 命令面板 / Everything 搜索 / 会话恢复。`
2. `给原生 Windows Explorer 装上 Chrome 式标签、omnibox、扩展开关与会话恢复。WPF / .NET 10，MIT。`
3. `多标签文件管理器，直接承载原生 Shell 视图（非自绘列表）：工作区、书签、Everything 搜索、命令面板与只读集成 API。`

### topics 增补 / 删减（在现有 10 个基础上）

- **建议增补**：`windows-11`、`shell-integration`、`keyboard-shortcuts`、`file-browser`、`windows-tools`。
- **可考虑删减**：`desktop-application`（过于宽泛，与 `windows` + `wpf` 重叠）；`everything-search` 若未来搜索后端可扩展则改为更通用的 `file-search`，短期保留亦可。
- **理由**：让 topics 聚焦「原生 Shell 承载 + Chrome 式交互 + Windows 效率工具」三个检索意图，而不是泛化标签。

### README 结构建议

- 现有结构已覆盖：下载、功能、数据与恢复、快捷键、依赖、构建、性能基准、致谢。保持不动正文事实。
- 建议新增「定位与路线图」小节，链接到本文（`docs/chrome-style-positioning-and-roadmap.md`）与 `docs/arke-addressbar-study.md`。
- 建议加一页「FAQ：原生 Shell 视图 vs 自绘列表」，把根本差异前置到新用户第一屏。
- 建议在「功能」后增加截图区（标签条、工作区切换、双栏、QuickLook），降低纯文字理解成本。
- 建议把「集成 API」从功能列表里单列一小节并链接 `docs/integration.md`，强调只读安全边界。
- 可选：加 GitHub 徽章（license / release / platform），与当前 0 star 的冷启动现状相符即可，不要堆砌。

### Release 命名规范

- 现状：tag `v1.6.1`，release 名 `FileTabs 1.6.1`，资产 `FileTabs-x.y.z-setup.exe` / `FileTabs-x.y.z-win-x64.exe`。
- 建议：继续严格 SemVer tag（`vMAJOR.MINOR.PATCH`）；release 标题统一为 `FileTabs x.y.z — <一句话主题>`，例如 `FileTabs 1.6.1 — 扩展开关中心与独立插件窗口`。
- 每个 Release 正文固定三段：亮点（2–4 条）、修复、升级/兼容提示；与 `CHANGELOG.md` 对应版本条目互相链接。
- 资产命名保持现有约定并在模板中固化，避免大小写或分隔符漂移；发布时校验 setup 版与便携版版本一致。

---

**文档状态**：本文为定位与路线图草案，待主人验收。所有「已有」能力均可在本仓库源码或 README 中找到依据；"缺失/部分/愿景"均已如实标注，未新增不存在的功能。
