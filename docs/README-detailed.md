# FileTabs 详细说明

[返回 README](../README.md)

Windows 多标签文件管理器，直接承载 **Windows 原生 Explorer 视图**，在它之上补齐标签、书签、历史记录、工作区和全盘搜索。文件列表、右键菜单、缩略图和预览窗格全部来自系统本身。

> A multi-tab wrapper around the real Windows Explorer shell view, with named workspaces and Everything-powered global search. Windows 10/11 x64.

## 下载

从 [Releases](https://github.com/GEEKCX/FileTabs/releases) 下载两种发布之一：

- **安装版（推荐）**：`FileTabs-x.y.z-setup.exe`，Inno Setup per-user 安装到 `%LOCALAPPDATA%\Programs\FileTabs`，无 UAC 弹窗，包含开始菜单和桌面快捷方式，卸载时自动恢复原生 Explorer 的文件夹打开方式。
- **便携版**：`FileTabs-x.y.z-win-x64.exe`，单文件、免安装、自包含 .NET 运行时，下载后直接双击运行。

## 功能

### 浏览

- **多标签**：拖拽排序、固定、复制、中键关闭、关闭其他 / 右侧标签，`Ctrl+Shift+T` 重开最近关闭的标签，`Ctrl+Shift+A` 搜索已打开的标签。保持就绪的标签会保留滚动位置和前进后退记录；超出配额并休眠的标签切回时重新加载。把文件拖到标签上默认移动，按住 `Ctrl` 复制。
- **双栏视图**：`Ctrl+Shift+S` 开启，可联动浏览，`Ctrl+Shift+C` / `Ctrl+Shift+M` 把选中项复制 / 移动到另一窗格。退出时开着双栏，下次启动会恢复。
- **按文件夹记住视图**：每个文件夹单独记住详细信息 / 列表 / 图标等视图选择，下次进入自动恢复；没有记录的文件夹交给系统自己的模板。
- **会话恢复**：退出后所有标签原样还原。保存的位置暂时打不开时先显示「此电脑」，原路径仍保留在会话里。
- **命名工作区**：把当前一组标签存成命名快照，之后一键切换。
- **地址栏**：输入路径跳转（支持 UNC、环境变量、`shell:`），以 `>` 开头执行命令，普通关键词触发搜索。补全按访问频率把常去的文件夹排在前面。
- **Everything 深度整合**：`Ctrl+F` 聚焦搜索框，2 秒超时保护；结果面板可按文件类型（文档 / 图片 / 视频 / 音频 / 压缩包 / 程序 / 文件夹）和范围（此电脑、当前文件夹、盘符）过滤；结果可打开所在文件夹（自动复用已打开的同路径标签）、复制完整路径，或跳回 Everything 主程序。Everything 结果被截断时会注明。没有 Everything 时并行扫描本地目录，并把该根目录做成内存索引；同一文件夹里改关键词、换筛选或重复搜索时直接查索引。目录增删改名会增量更新，文件操作或刷新后重建。
- **命令面板**：`Ctrl+Shift+P` 检索窗口命令、已启用的扩展、工作区、标签、书签和最近访问。

### 书签与历史记录

- **书签栏**：把文件或文件夹拖进来即可，点击直达，中键或 `Ctrl`+单击在新标签打开，右键可打开所在位置、重命名或删除。
- **书签面板**：在文件列表空白处双击或按 `Alt+B` 打开。列出前 6 个书签（其余在「更多书签」）、4 个最近访问和常用位置，顶部星标添加或移除当前文件夹。中键、`Ctrl`+单击或 `Ctrl+Enter` 在新标签打开，`Shift+Enter` 在另一窗格打开，`1…9` 直达对应书签，右键可重命名、移除或复制路径。双击空白处的动作可在 **设置 → 标签页与浏览** 中改为返回上一级或关闭。
- **历史记录**：`Ctrl+H` 或工具栏按钮打开同一个浮层，默认选中上一个文件夹，顶部列出最近关闭的 3 个标签。记录按今天、昨天、本周、更早分组，支持空格分隔的多关键词筛选。`Enter` 在当前窗格打开（已打开则切换过去），`Ctrl+Enter`、`Ctrl`+单击或中键在新标签打开。可加书签、在另一窗格打开、复制路径，移除单条或清除最近一小时 / 今天 / 全部记录并撤销，失效的本地文件夹可一键清理。副窗格的访问也会记录，最多保留 500 条，超出时优先淘汰较早且只去过一次的记录。

### 扩展

工具栏「扩展」菜单和 **设置 → 扩展** 中开关。快速传输默认开启，其余 7 项默认关闭，开关状态写入 `settings.json`。在菜单里点一行打开，图钉单独控制是否固定到工具栏；右键图标可取消固定或停用。每个扩展都可绑定快捷键，工具栏放不下的图标收进溢出菜单。

工具类扩展使用统一的非模态窗口：顶部显示当前目标，主窗口换了目录或选中项时可一键切换；记住窗口大小和上次的选项，`Ctrl+Enter` 执行，`Esc` 关闭。

- **目录模板**：把重复的目录结构存成模板，支持 `{名称}`、`{序号}`、`{日期}`、`{月份}` 变量；输入多行（或逗号分隔）可批量生成多棵目录树，实时预览、已存在目录自动跳过。
- **批量重命名**：用查找替换（含正则）、前后缀或命名格式给选中项改名，支持 `{原名}`、`{原文件名}`、`{扩展名}`、`{序号}`、`{日期}`。改动部分高亮，检测重名、非法字符和已存在目标，可只看或一键跳过冲突项；编号顺序可按名称、修改时间或拖动调整，也能把文件拖进窗口。改名合并为一次系统文件操作，成功后可在结果页或状态栏撤销。启用后多选文件再点工具栏「重命名」即可打开。
- **目录清单**：把当前目录（可选递归、可选隐藏项）导出为 CSV、Markdown 或 JSON；扫描在后台进行，可取消。
- **目录清理**：一次扫描列出大文件、长期未修改的文件和空文件夹，门槛即时生效；空格预览，双击定位，可跨分类勾选。删除前重新核对并跳过有变化的项目，删除统一进回收站。在磁盘根目录打开时等待手动开始扫描。目录清单和目录清理也能从标签右键菜单打开。
- **快速预览（QuickLook）**：选中单个文件按 `Ctrl+Q` 预览。本机 [QuickLook](https://github.com/QL-Win/QuickLook) 在运行时优先交给它，此时在文件列表里按空格也能打开，切换选中项预览会跟随，`Esc` 或回车关闭；QuickLook 未运行或调用失败时改用内置浮层，图片按显示尺寸解码、文本按 BOM 正确解码。云端占位文件不会被误触发下载。
- **拖放中转（DropPoint）**：`Shift+CapsLock` 在鼠标所在屏幕唤起临时托盘点，拖入文件后从托盘点拖出到任意目标（微信、浏览器上传等），跟随深浅色主题。关闭扩展后热键与托盘点立即停用。
- **NekoDrop 互传**：有选中项时通过 `nekodrop.exe --send` 交给本机 [NekoDrop](https://github.com/zheznanohana/nekodrop) 发送，没有选中项时打开 NekoDrop 主界面；未安装时提供下载入口。
- **快速传输**：默认开启。接管 `Ctrl+V`、工具栏粘贴、双栏互传和拖到标签上的文件操作。一次操作达到 20 项、包含文件夹，或文件合计超过 64 MB 时，在本机固定 NTFS / ReFS 磁盘上加速复制和移动；机械硬盘降低并发并按顺序处理，跨盘移动先复制并核对再删源。超过半秒的任务在状态栏显示进度，可暂停和取消；完成后 `Ctrl+Z` 撤销（副本进回收站，移动的项目回到原处），`Ctrl+Y` 重做。快速传输从不覆盖文件：有重名、同目录粘贴、空间不足、符号链接或联接、云同步目录、加密文件、系统目录，以及 U 盘、网络位置，都整批交给系统引擎；个别被占用或无权限的文件最后交给系统重试。列表内拖放和右键菜单粘贴仍由系统处理。

### 外观与系统

- **主题**：浅色 / 深色 / 跟随系统（禁用 DWM 玻璃帧以保证原生 Shell 列表文字清晰可读）。
- **自由布局**：从地址栏、书签栏、工具栏的右键菜单，或左上角菜单、「更多操作」菜单、扩展菜单、命令面板进入。上下拖动调整三栏顺序；扩展图标可放到地址框两侧、书签栏右端或工具栏任意两个按钮之间。每次拖动后自动保存，`Esc` 退出，「恢复默认」还原。书签栏隐藏时，放在那里的图标临时回到工具栏。
- **系统集成**：可选用 FileTabs 打开文件夹、驱动器和 `Win+E`，或接管新打开的资源管理器窗口（按住 `Ctrl+Shift` 临时跳过）。
- **性能**：最近使用的最多 8 个标签保持就绪；文件夹大小并行统计；批量删除优先走快速回收站。**设置 → 性能** 提供「性能优先模式」，详见[性能设置说明](./low-end-pc-optimization.md)。
- **单实例**：重复启动自动聚焦已开窗口；常驻托盘便于找回主窗口与退出。文件操作进行中退出会先询问。

## 数据与恢复

数据默认保存在 `%APPDATA%\FileTabs`，可以在 **设置 → 关于 → 数据与更新 → 打开数据目录** 直接打开。主要文件包括 `session.json`（标签会话）、`bookmarks.json`、`workspaces.json`、`folder-templates.json`、`rename-history.json`、`settings.json` 和 `history.json`。

每次保存会把上一版保留为同名 `.bak`（例如 `session.json.bak`）。每个文件只保留一版；下一次保存会覆盖旧的 `.bak`。

- **自动恢复**：启动或读取时如果主文件缺失、损坏，会自动读取 `.bak`，把损坏的主文件另存为 `.bad`，再用备份恢复主文件。使用备份会记录到 `app.log`。
- **手动恢复**：打开 **设置 → 关于 → 数据与更新 → 恢复最近备份**，确认后 FileTabs 会自动重启并加载恢复的数据。也可以关掉 FileTabs 后，在数据目录里把 `<文件名>.bak` 复制成 `<文件名>`（例如把 `bookmarks.json.bak` 复制为 `bookmarks.json`）。
- **注意**：“恢复最近备份”会用 `.bak` 覆盖当前文件，当前内容不会另存；确认前先打开数据目录备份需要的文件。
- **崩溃记录**：UI 线程未处理异常会先同步保存当前会话，再提示“重启并恢复 / 打开数据目录 / 退出”；非 UI 线程异常写入 `crash.log`。`app.log` 和 `crash.log` 各保留一份上一版，超过 1 MB 时轮转为 `.1`。

## 快捷键

标签、地址栏、书签和缩放沿用 Chrome 的按键，上一级、视图模式和预览窗格沿用资源管理器的按键。导航、视图和书签动作作用于当前焦点窗格。

### 标签页

| 按键 | 备用按键 | 功能 |
|---|---|---|
| `Ctrl+T` | | 新建标签页 |
| `Ctrl+W` | `Ctrl+F4` | 关闭当前标签页 |
| `Ctrl+Shift+T` | | 重开最近关闭的标签页 |
| `Ctrl+Tab` | `Ctrl+PgDn`、`Ctrl+→` | 切换到右侧标签页 |
| `Ctrl+Shift+Tab` | `Ctrl+PgUp`、`Ctrl+←` | 切换到左侧标签页 |
| `Ctrl+Shift+PgUp` / `Ctrl+Shift+PgDn` | | 向左 / 向右移动当前标签页 |
| `Ctrl+Shift+A` | | 搜索已打开的标签页 |
| `Ctrl+Shift+K` | | 复制当前标签页 |
| `Ctrl+Enter` | | 在新标签页打开选中的文件夹（一次最多 20 个） |

### 导航与地址栏

| 按键 | 备用按键 | 功能 |
|---|---|---|
| `Alt+←` / `Alt+→` | | 后退 / 前进 |
| `Alt+↑` | | 返回上一级 |
| `Alt+Home` | | 回到主页（新标签页默认位置） |
| `Ctrl+R` | `F5`、`Ctrl+F5`、`Shift+F5`、`Ctrl+Shift+R` | 刷新 |
| `Ctrl+L` | `Alt+D`、`F4` | 编辑地址栏 |
| `Ctrl+F` | `F3`、`Ctrl+E`、`Ctrl+K` | 聚焦搜索框 |
| `Ctrl+H` | | 打开 / 关闭历史记录 |
| `Alt+Shift+C` | | 复制当前路径 |
| `F6` | `Shift+F6`（反向） | 在地址栏、搜索框、搜索结果和文件列表间切换焦点 |

### 书签与工作区

| 按键 | 功能 |
|---|---|
| `Ctrl+D` | 将当前文件夹加入书签 |
| `Ctrl+Shift+D` | 将所有标签页加入书签 |
| `Ctrl+Shift+B` | 显示 / 隐藏书签栏 |
| `Ctrl+Shift+O` | 搜索书签 |
| `Alt+B` | 打开 / 关闭书签面板（也可在文件列表空白处双击） |
| `Ctrl+S` | 保存当前标签组为工作区 |
| `Ctrl+O` | 打开 / 切换工作区 |

### 视图与双栏

| 按键 | 功能 |
|---|---|
| `Ctrl+=` / `Ctrl+-` | 放大 / 缩小图标（也可用小键盘） |
| `Ctrl+0` | 恢复详细信息视图 |
| `Alt+P` | 显示 / 隐藏预览窗格 |
| `Alt+Shift+P` | 显示 / 隐藏详细信息窗格 |
| `Ctrl+B` | 显示 / 隐藏侧边栏 |
| `Ctrl+Shift+S` | 开启 / 关闭双栏视图 |
| `Ctrl+Shift+C` | 复制选中项到另一窗格 |
| `Ctrl+Shift+M` | 移动选中项到另一窗格 |

### 窗口与工具

| 按键 | 功能 |
|---|---|
| `Ctrl+Shift+P` | 打开命令面板 |
| `Alt+F` / `Alt+E` | 打开「更多操作」菜单 |
| `Ctrl+,` | 打开设置 |
| `F1` | 查看快捷键 |
| `Ctrl+Shift+W` | 关闭窗口 |
| ``Ctrl+` `` | 在终端打开当前文件夹 |
| `Ctrl+Q` | 快速预览选中项 |

### 自定义

以上为默认值，可在「设置 → 快捷键」中重新绑定。固定标签页、关闭其他标签页、关闭右侧标签页、双栏联动，以及快速预览以外的扩展默认没有按键，也可以在这里绑定。

点击对应组合键后直接按下新按键，Esc 取消。悬停该行按键后点 X，或在设置按键时按 Delete / Backspace，可以单独删除这一项的快捷键；点「重置」恢复这一项的默认值，点「全部恢复默认」还原所有快捷键。可用 `Ctrl` 或 `Alt`（可加 `Shift`）搭配字母、数字、符号、方向键和翻页键，功能键可以单按。改绑或清除某个动作后，它的备用按键一并停用。修改后确定即生效，无需重启。

`Ctrl+D` 用于添加书签，删除文件请用 `Delete`。

### 固定按键

| 按键 | 功能 |
|---|---|
| `Ctrl+1…8` / `Ctrl+9` | 切换到第 1–8 个 / 最后一个标签页 |
| `Alt+Enter` | 在地址栏中用新标签页打开输入的路径；在文件列表中查看属性 |
| `Ctrl+Shift+1…8` | 切换视图模式，顺序同资源管理器 |
| `Ctrl+滚轮` | 放大 / 缩小图标 |
| `Ctrl+Shift+N` / `F2` / `Delete` | 新建文件夹 / 重命名 / 删除到回收站 |
| `Ctrl+C` / `X` / `V` / `A` / `Z` / `Y` | 复制、剪切、粘贴、全选、撤销、重做 |
| `Ctrl+Enter` | 在搜索结果中打开所在文件夹 |
| `1…9` | 在书签面板中打开对应编号的书签 |
| `Ctrl+Enter` / `Shift+Enter` | 在书签面板中用新标签页 / 在另一窗格打开 |
| `Ctrl+Enter` / `Shift+Delete` | 在历史记录中用新标签页打开 / 移除选中的记录 |
| `Ctrl+Enter` / `Esc` | 在扩展窗口中执行主操作 / 关闭窗口 |
| `Esc` | 退出地址栏编辑，或关闭搜索、历史记录 |
| `Space` | 用本机 QuickLook 预览选中项（QuickLook 运行中） |
| `Shift+CapsLock` | 唤起拖放中转托盘点（随扩展启停） |

## 定位与路线图

FileTabs 的定位是「文件领域的 Chrome」：原生 Explorer 视图之上叠加标签、工作区、命令面板、Everything 搜索与会话恢复，交互范式借鉴 Chrome，文件语义完全交给 Windows Shell。

- [产品定位、竞品对比与三期路线图](./chrome-style-positioning-and-roadmap.md)
- [地址栏（面包屑 / 计数 / 响应式档位）专项研究](./arke-addressbar-study.md)

## 依赖

- **Windows 10 / 11 x64**
- **[Everything](https://www.voidtools.com/)**：可选，只影响全局搜索。没装或没开时，其他功能照常可用。
- **[QuickLook](https://github.com/QL-Win/QuickLook)**：可选，供快速预览扩展调用。没运行时使用内置预览。
- **[NekoDrop](https://github.com/zheznanohana/nekodrop)**：可选，仅「NekoDrop 互传」扩展需要。

## 构建

需要 [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0)。

```powershell
# Debug
dotnet build FileTabs.csproj

# Release（自包含单文件，输出到 bin\Release\net10.0-windows\win-x64\publish\）
.\publish.ps1

# 测试（本机未配置 NuGet 源时，先加 --source https://api.nuget.org/v3/index.json 还原）
dotnet test tests/FileTabs.Tests/FileTabs.Tests.csproj

# Inno Setup 安装包（输出到 installer\FileTabs-x.y.z-setup.exe）
.\publish.ps1 -Target Installer
& "$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe" installer.iss
```

Everything 集成走官方 [Everything SDK](https://www.voidtools.com/forum/viewtopic.php?t=30541)（`Everything64.dll`，MIT 协议），Windows 上能正常调用 Everything 的 IPC。

## 性能基准

运行 `FileTabs.exe --bench` 做一轮 quick 模式基准，度量让界面感觉卡顿的几条文件系统路径。下面的 `setup` 是造测试数据的时间，`measure` 列（`mean`/`p50`/`p95`/`min`/`max`）才是被采样操作本身的耗时 —— 两者必须分开看：`setup` 大只说明被测磁盘造数据慢，不代表操作本身慢。本例跑在下面这台机器上。

**测试机**：13th Gen Intel Core i7-13700（16 核 24 线程）· 31.8 GB 内存 · Microsoft Windows 11 专业版 10.0.26200 版本 26200

输出（quick 模式，默认）：

```text
[1/5] dir_enum_10k ...
[1/5] dir_enum_10k ... done (setup 3883ms, measure 4ms)
[2/5] dir_enum_10k_cached ...
[2/5] dir_enum_10k_cached ... done (setup 0ms, measure 0ms)
[3/5] folder_size_200 ...
[3/5] folder_size_200 ... done (setup 374ms, measure 19ms)
[4/5] newfolder_collision_100 ...
[4/5] newfolder_collision_100 ... done (setup 54ms, measure 8ms)
[5/5] fs_meta_stat_5k ...
[5/5] fs_meta_stat_5k ... done (setup 1869ms, measure 371ms)
FileTabs benchmark  (1.3.1, win-x64, mode=quick, 2026-11-18 20:37:18)
------------------------------------------------------------------------
item                         setup     mean      p50      p95      min      max
dir_enum_10k              3883.0ms    4.2ms    4.3ms    6.1ms    3.0ms    6.1ms
dir_enum_10k_cached          0.0ms    0.0ms    0.0ms    0.2ms    0.0ms    0.2ms
                        note: 10,000 条列表命中缓存
folder_size_200            374.0ms   18.8ms   18.4ms   20.9ms   17.9ms   20.9ms
newfolder_collision_100     53.9ms    7.6ms    7.4ms    8.5ms    7.2ms    8.5ms
fs_meta_stat_5k           1868.9ms  371.2ms  378.5ms  392.6ms  344.4ms  392.6ms
```

- 现在的版本还会多跑 `copy_fast` 和 `copy_shell` 两项：用快速传输和系统引擎各复制同一批 4 KB 小文件（quick 500 个，full 2000 个）。
- 加 `--json` 输出 JSON，加 `--out <路径>` 写入文件。
- **quick 是默认**；加 `--bench --full` 跑全量（更多样本、更长超时，等得起的机器上更稳）。
- **为什么 `setup` 和 `measure` 分开**：造数据（在临时目录写一万个文件、建两百层目录树）是环境成本，不是被测代码的耗时；把它单独列出来，你就能一眼看出「这台机器慢在磁盘」还是「慢在操作本身」。
- **你的数字会不同**：受磁盘速度、杀毒软件、后台负载和 CPU 型号影响，列出的均值/分位数会和这台机器有出入，属正常现象。只要数量级相近、`setup` 明显大于对应操作的均值，就是健康的。

项目采用 [MIT 许可](../LICENSE)，详情见仓库内 LICENSE 文件。

## 致谢

- [Windows API Code Pack](https://github.com/aybe/Windows-API-Code-Pack-1.1) — ExplorerBrowser 封装
- [WPF-UI](https://wpfui.lepo.co/) — Fluent 设计系统控件
- [Lucide](https://lucide.dev/) — 界面矢量图标（ISC 协议，内联子集绘制）
- [voidtools](https://www.voidtools.com/) — Everything 及其 SDK
