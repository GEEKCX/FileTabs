# FileTabs

Windows 多标签文件管理器——直接承载 **Windows 原生 Explorer 视图**，在它之上补齐标签、工作区、全盘搜索这些现代体验。文件列表、右键菜单、缩略图、预览面板全部来自系统本身，不是重新画的一套。

> A multi-tab wrapper around the real Windows Explorer shell view, with named workspaces and Everything-powered global search. Windows 10/11 x64.

## 下载

从 [Releases](https://github.com/GEEKCX/FileTabs/releases) 下载两种发布之一：

- **安装版（推荐）**：`FileTabs-x.y.z-setup.exe`，Inno Setup per-user 安装到 `%LOCALAPPDATA%\Programs\FileTabs`，无 UAC 弹窗，包含开始菜单和桌面快捷方式，卸载时自动恢复原生 Explorer 的文件夹打开方式。
- **便携版**：`FileTabs-x.y.z-win-x64.exe`，单文件、免安装、自包含 .NET 运行时，下载后直接双击运行。

## 功能

- **多标签与双栏视图**：每个标签独立保存视图状态、滚动位置和历史；支持拖拽排序、固定标签、复制标签、关闭其他 / 右侧标签，以及一键开启双栏并排浏览。双栏下可一键把选中项复制 / 移动到另一窗格（`Ctrl+Shift+C` / `Ctrl+Shift+M`）。
- **快速预览**：选中单个文件按 `Ctrl+Q`（需在扩展开关中心开启）直接预览，不用切预览窗格。本机 QuickLook 在运行时交给它处理，也可以按空格触发。
- **按文件夹记住视图**：每个文件夹单独记住详细信息 / 列表 / 图标等视图选择，下次进入自动恢复；没有记录的文件夹交给系统自己的模板。
- **会话恢复**：退出后所有标签原样还原，Ctrl+Shift+T 重开最近关闭的标签。
- **命名工作区**：把当前一组标签存成命名快照，之后一键切换。
- **Everything 深度整合**：Ctrl+F 聚焦搜索框，2 秒超时保护；结果面板可按文件类型（文档 / 图片 / 视频 / 音频 / 压缩包 / 文件夹）和范围（此电脑、当前文件夹、盘符）过滤；结果可打开所在文件夹（自动复用已打开的同路径标签）、复制完整路径，或跳回 Everything 主程序。
- **书签栏**：把文件或文件夹拖进来即可，点击直达，支持在新标签打开 / 打开所在位置 / 重命名。
- **扩展开关中心**：工具栏右上角「扩展」下拉面板按需开启内置插件，6 项默认全部关闭；开启后图标出现在「双栏视图」前方，开关状态写入 `settings.json`。工具栏放不下时折叠进 `»` 菜单。
  - **目录模板**：把重复的目录结构存成模板，支持 `{名称}`、`{序号}`、`{日期}`、`{月份}` 变量；输入多行（或逗号分隔）可批量生成多棵目录树，实时预览、已存在目录自动跳过。
  - **批量重命名**：按模板给选中项改名，支持 `{原名}`、`{原文件名}`、`{扩展名}`、`{序号}`、`{日期}`；执行前逐项预览并检测重名、非法字符和已存在目标，改名走系统文件操作，成功后可在页面内撤销上一次。
  - **目录清单**：把当前目录（可选递归、可选隐藏项）导出为 CSV、Markdown 或 JSON；扫描在后台进行，可取消。
  - **目录清理**：一次扫描列出空文件夹、最大的 N 个文件、超过指定天数未修改的文件；删除统一进回收站，删除后自动重扫。
- **快速预览（QuickLook）**：选中单个文件按 `Ctrl+Q` 预览。本机 QuickLook 在运行时优先交给它，此时在文件列表里按空格也能打开，切换选中项预览会跟随，`Esc` 或回车关闭；QuickLook 未运行或调用失败时改用内置浮层，图片按显示尺寸解码、文本按 BOM 正确解码。云端占位文件不会被误触发下载。需在扩展开关中心开启。
- **拖放中转（DropPoint）**：Shift+CapsLock 在鼠标所在屏幕唤起临时托盘点，拖入文件后从托盘点拖出到任意目标（微信、浏览器上传等），跟随深浅色主题。需在扩展开关中心开启；关闭后热键与托盘点立即停用。
- **主题**：浅色 / 深色 / 跟随系统（禁用 DWM 玻璃帧以保证原生 Shell 列表文字清晰可读）。
- **单实例**：重复启动自动聚焦已开窗口；常驻托盘便于找回主窗口与退出。

## 数据与恢复

数据默认保存在 `%APPDATA%\FileTabs`，可以在 **设置 → 数据与恢复 → 打开数据目录** 直接打开。主要文件包括 `session.json`（标签会话）、`bookmarks.json`、`workspaces.json`、`folder-templates.json`、`rename-history.json`、`settings.json` 和 `history.json`。

每次保存会把上一版保留为同名 `.bak`（例如 `session.json.bak`）。每个文件只保留一版；下一次保存会覆盖旧的 `.bak`。

- **自动恢复**：启动或读取时如果主文件缺失、损坏，会自动读取 `.bak`，把损坏的主文件另存为 `.bad`，再用备份恢复主文件。使用备份会记录到 `app.log`。
- **手动恢复**：打开 **设置 → 数据与恢复 → 恢复最近备份**，确认后 FileTabs 会自动重启并加载恢复的数据。也可以关掉 FileTabs 后，在数据目录里把 `<文件名>.bak` 复制成 `<文件名>`（例如把 `bookmarks.json.bak` 复制为 `bookmarks.json`）。
- **注意**：“恢复最近备份”会用 `.bak` 覆盖当前文件，当前内容不会另存；确认前先打开数据目录备份需要的文件。
- **崩溃记录**：UI 线程未处理异常会先同步保存当前会话，再提示“重启并恢复 / 打开数据目录 / 退出”；非 UI 线程异常写入 `crash.log`。`app.log` 和 `crash.log` 各保留一份上一版，超过 1 MB 时轮转为 `.1`。

## 快捷键

| 按键 | 功能 |
|---|---|
| `Ctrl+T` | 新标签 |
| `Ctrl+W` | 关闭当前标签 |
| `Ctrl+Shift+T` | 重开最近关闭的标签 |
| `Ctrl+Left` / `Ctrl+Right` | 切换到左侧 / 右侧标签页 |
| `Alt+Left` / `Alt+Right` | 当前标签页后退 / 前进 |
| `Ctrl+F` | 聚焦 Everything 搜索 |
| `Ctrl+L` | 编辑地址栏 |
| `Ctrl+S` | 保存当前标签组为工作区 |
| `Ctrl+O` | 打开 / 切换工作区 |
| `Ctrl+Shift+C` | 复制选中项到另一窗格（双栏） |
| `Ctrl+Shift+M` | 移动选中项到另一窗格（双栏） |
| `Ctrl+Q` | 快速预览选中项 |
| `Space` | 用本机 QuickLook 预览选中项（QuickLook 运行中） |
| `Shift+CapsLock` | 唤起拖放中转托盘点（可在设置关闭） |
| `F5` / `Ctrl+R` | 刷新 |

上表为默认值，全部可在「设置 → 快捷键」中重新绑定。设置页点击对应组合键后直接按下新按键，Esc 取消、Backspace 清除绑定；可选按键为字母 A-Z、F5 和左右方向键，需搭配 Ctrl / Alt / Shift。修改后确定即生效，无需重启。

## 定位与路线图

FileTabs 的定位是「文件领域的 Chrome」：原生 Explorer 视图之上叠加标签、工作区、命令面板、Everything 搜索与会话恢复，交互范式借鉴 Chrome，文件语义完全交给 Windows Shell。

- [产品定位、竞品对比与三期路线图](./docs/chrome-style-positioning-and-roadmap.md)
- [地址栏（面包屑 / 计数 / 响应式档位）专项研究](./docs/arke-addressbar-study.md)

## 依赖

- **Windows 10 / 11 x64**
- **[Everything](https://www.voidtools.com/)**：可选，只影响全局搜索。没装或没开时，其他功能照常可用。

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

- **quick 是默认**；加 `--bench --full` 跑全量（更多样本、更长超时，等得起的机器上更稳）。
- **为什么 `setup` 和 `measure` 分开**：造数据（在临时目录写一万个文件、建两百层目录树）是环境成本，不是被测代码的耗时；把它单独列出来，你就能一眼看出「这台机器慢在磁盘」还是「慢在操作本身」。
- **你的数字会不同**：受磁盘速度、杀毒软件、后台负载和 CPU 型号影响，列出的均值/分位数会和这台机器有出入，属正常现象。只要数量级相近、`setup` 明显大于对应操作的均值，就是健康的。

项目采用 [MIT 许可](./LICENSE)，详情见仓库内 LICENSE 文件。

## 致谢

- [Windows API Code Pack](https://github.com/aybe/Windows-API-Code-Pack-1.1) — ExplorerBrowser 封装
- [WPF-UI](https://wpfui.lepo.co/) — Fluent 设计系统控件
- [Lucide](https://lucide.dev/) — 界面矢量图标（ISC 协议，内联子集绘制）
- [voidtools](https://www.voidtools.com/) — Everything 及其 SDK
