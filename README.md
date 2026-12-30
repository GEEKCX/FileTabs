<div align="center">
  <picture>
    <source media="(prefers-color-scheme: dark)" srcset="./icon/FileTabs-banner-dark.svg" />
    <source media="(prefers-color-scheme: light)" srcset="./icon/FileTabs-banner-light.svg" />
    <img alt="FileTabs — Native Multi-Tab File Manager for Windows" src="./icon/FileTabs-banner-light.svg" width="520" />
  </picture>

  <p><strong>把 Chrome 的多标签工作流装进真正的 Windows 原生资源管理器</strong></p>

  <p>
    <a href="https://github.com/GEEKCX/FileTabs/releases/latest"><img alt="Release" src="https://img.shields.io/github/v/release/GEEKCX/FileTabs?style=flat-square&color=0078D4" /></a>
    <img alt="Platform" src="https://img.shields.io/badge/Windows-10%20%2F%2011%20x64-0078D4?style=flat-square" />
    <img alt="Runtime" src="https://img.shields.io/badge/.NET-10-512BD4?style=flat-square" />
    <a href="./LICENSE"><img alt="License" src="https://img.shields.io/github/license/GEEKCX/FileTabs?style=flat-square" /></a>
    <a href="https://github.com/GEEKCX/FileTabs/releases/latest"><img alt="VirusTotal" src="https://img.shields.io/badge/VirusTotal-scan%20report-394EFF?style=flat-square" /></a>
  </p>

  <p>
    <strong>简体中文</strong> · <a href="./README.en.md">English</a> · <a href="https://github.com/GEEKCX/FileTabs/releases/latest">下载安装包（v1.7.8）</a> · <a href="./CHANGELOG.md">更新日志</a>
  </p>
</div>

---

FileTabs 是面向 Windows 10/11 的原生多标签文件管理器。它不重新绘制文件列表，而是直接承载 Windows 原生的 `IExplorerBrowser` Shell 视图，再在其上补齐**多标签、书签栏、双栏、统一地址栏（Omnibox）、命名工作区、命令面板、全盘搜索与会话恢复**。

文件列表、系统与第三方右键菜单（Git / 7-Zip / 网盘等）、缩略图、预览窗格、拖放语义与 OneDrive 按需文件状态全部来自 Windows 本身——你在浏览器里习惯的标签、书签与键盘操作，现在直接作用于原生本地文件。

![FileTabs 功能演示：多标签、顶部书签栏、双栏并排与原生文件列表](./docs/screenshots/demo.gif)

*演示与截图中的目录和文件均为模拟数据，不含任何真实用户信息。*

<details>
<summary>查看高清静态截图（主界面 / 双栏并排）</summary>

#### 主界面：多标签、顶部书签栏与原生 Shell 视图
![FileTabs 主界面：多标签、书签栏与原生文件列表](./docs/screenshots/01-main.png)

#### 双栏并排浏览与扩展工具栏
![FileTabs 双栏视图：左右并排对照目录、书签栏与扩展工具栏](./docs/screenshots/02-dual-pane.png)

</details>

## 为什么选择 FileTabs

Windows 11 资源管理器虽然已自带基础标签页，但依然缺少**常驻书签栏、会话恢复、双栏并排、命名工作区、命令面板和高速检索**；而多数第三方文件管理器为了补齐这些功能重写了文件列表，代价往往是右键菜单变慢、Shell 扩展缺失或缩略图不一致。FileTabs 选择兼得两者的路线——底层 100% 保留原生 Explorer 视图，外层补齐浏览器级的完整效率工作流：

| 维度 | 原生 Explorer | 自绘文件管理器 | FileTabs |
|---|---|---|---|
| **文件列表与右键菜单** | 100% 原生 | 自绘模拟，扩展常打折或延迟 | **直接承载原生 Shell 视图，零损失** |
| **顶部书签栏与双栏** | 无顶部书签栏（仅侧栏快速访问）、无双栏 | 侧栏收藏为主，少见浏览器式书签栏 | **拖入即用的顶部书签栏（支持文件与文件夹）+ 双栏并排联动** |
| **标签增强与会话恢复** | Win11 自带基础标签，但关窗即失、无固定与重开 | 多数支持 | **标签固定 / 拖拽排序 / `Ctrl+Shift+T` 重开 / 退出与崩溃自动恢复** |
| **工作区与键盘流** | 无 | 视产品而定 | **命名工作区 + 统一地址栏 + `Ctrl+Shift+P` 命令面板 + 全快捷键可重绑** |
| **搜索与过滤** | 索引慢、语法弱 | 各异 | **Everything 毫秒检索 + 无 Everything 本地回退** |
| **安装与权限** | 系统自带 | 部分需管理员权限 | **免 UAC 用户级安装 / 单文件便携版，卸载自动还原系统关联** |

## 核心功能

### 浏览器式多标签与双栏
- **完整标签体验**：支持固定标签、拖拽排序、复制标签、关闭其他 / 右侧标签，以及 `Ctrl+Shift+T` 重开误关标签；每个标签独立保存视图模式、滚动位置与访问历史。
- **双栏并排与联动**：一键开启双栏视图，支持可选的同步导航，按 `Ctrl+Shift+C` / `Ctrl+Shift+M` 直接将选中项复制或移动到另一窗格。
- **按文件夹记忆视图**：每个目录独立记住详细信息、列表、图标等视图设置，未记录目录交回系统默认模板。
- **书签栏与会话恢复**：直接拖入文件或文件夹即可收藏；退出时原样保留所有标签，异常崩溃前同步落盘并提供恢复入口。

### 统一地址栏（Omnibox）与双引擎搜索
- **一个输入框三种意图（`Ctrl+L`）**：输入路径（支持盘符、UNC、环境变量与 `shell:` 命名空间）直接跳转；输入 `>` 开头直接筛选并执行命令；输入普通关键词直接触发搜索。
- **Everything 深度集成 + 离线回退（`Ctrl+F`）**：安装了 [Everything](https://www.voidtools.com/) 时走毫秒级全盘索引（带 2 秒超时保护，支持按文档 / 图片 / 视频 / 音频 / 压缩包 / 程序 / 文件夹与范围筛选）；**未安装 Everything 时自动回退至异步本地目录搜索**，零外部依赖即可正常使用。

### 扩展开关中心（默认全关，按需开启）
工具栏右上角「扩展」面板收录 8 个内置效率工具，默认全部关闭以保持界面克制；开启后可从菜单、工具栏或自定义快捷键打开，图钉单独控制是否固定到工具栏。工具类扩展以非模态单实例窗口运行，不加载任何第三方 DLL：

- **目录模板**：使用 `{名称}` / `{序号}` / `{日期}` / `{月份}` 变量批量生成标准化目录树。
- **批量重命名**：查找替换（含正则）、前后缀或按格式改名，逐项预览并拦截冲突，支持撤销；多选后点工具栏「重命名」即可打开。
- **目录清单**：后台扫描当前目录并导出为 CSV、Markdown 或 JSON。
- **目录清理**：找出大文件、长期未修改文件与空文件夹，可预览、定位并跨分类勾选；删除前重新核对，统一进回收站。
- **NekoDrop 互传**：点击即启动本机 [NekoDrop](https://github.com/zheznanohana/nekodrop)；当前有选中的文件或文件夹时通过 `nekodrop.exe --send` 交给它发送，没有选中项时直接打开 NekoDrop 主界面，传输通过 AirDrop、Quick Share、小米 / OPPO / 华为互传或 LocalSend 完成；需先安装 NekoDrop，未安装时提供下载页入口。
- **QuickLook（`Ctrl+Q`）**：优先调用本机运行中的 QuickLook（也可用空格触发），未运行时用内置浮层预览图片与文本；自动识别 OneDrive 云端占位文件，不会误触发按需下载。
- **DropPoint（`Shift+CapsLock`）**：在光标所在屏幕唤起临时拖放中转点，方便跨窗口拖拽到微信、浏览器上传框等目标。
- **快速传输**：在固态硬盘上并行复制大量文件、加快同盘批量移动，状态栏显示进度，支持 `Ctrl+Z` 撤销；遇到重名等情况自动交回系统处理。

### 性能、视觉与系统细节
- **原生深浅色主题**：支持浅色 / 深色 / 跟随系统，进程级深色模式在 Shell 句柄创建前生效，文件列表与外壳配色保持统一。
- **大目录与低开销优化**：热路径直接通过 `IFolderView` O(1) 查询，避免大目录全选卡顿；后台扫描自动降 IO 优先级，隐藏到托盘 60 秒后自动释放闲置缓存与工作集；批量删除优先走快速回收站路径。
- **自动更新与校验**：应用内检查 GitHub Releases 更新，下载与启动前双重校验 SHA-256 哈希。

## 常用快捷键

标签、地址栏和书签沿用 Chrome 的按键，文件与视图操作沿用资源管理器的按键。

| 快捷键 | 功能 |
|---|---|
| `Ctrl+T` / `Ctrl+W` | 新建 / 关闭当前标签 |
| `Ctrl+Shift+T` | 重开最近关闭的标签 |
| `Ctrl+Tab` / `Ctrl+Shift+Tab` | 切换到右侧 / 左侧标签（也可用 `Ctrl+PgDn` / `Ctrl+PgUp`、`Ctrl+→` / `Ctrl+←`） |
| `Ctrl+1…8` / `Ctrl+9` | 切换到第 1–8 个 / 最后一个标签 |
| `Ctrl+Shift+PgUp` / `Ctrl+Shift+PgDn` | 向左 / 向右移动当前标签 |
| `Ctrl+Shift+A` | 搜索已打开的标签 |
| `Ctrl+Shift+K` | 复制当前标签 |
| `Ctrl+Enter` | 在新标签打开选中的文件夹 |
| `Alt+←` / `Alt+→` / `Alt+↑` | 后退 / 前进 / 上一级 |
| `Alt+Home` | 回到主页（新标签默认位置） |
| `Ctrl+L` / `Alt+D` / `F4` | 聚焦统一地址栏（路径 / `>` 命令 / 搜索），`Alt+Enter` 在新标签打开 |
| `Ctrl+F` / `F3` / `Ctrl+E` | 全局搜索 |
| `F6` | 在地址栏、搜索框和文件列表间切换焦点 |
| `Ctrl+D` / `Ctrl+Shift+D` | 将当前文件夹 / 所有标签加入书签 |
| `Ctrl+Shift+B` / `Ctrl+Shift+O` | 显示或隐藏书签栏 / 搜索书签 |
| `Alt+B` | 打开 / 关闭书签面板（也可在文件列表空白处双击） |
| `Ctrl+Shift+P` | 打开命令面板 |
| `Ctrl+S` / `Ctrl+O` | 保存 / 切换命名工作区 |
| `Ctrl+H` | 打开 / 关闭浏览历史（`Enter` 打开，`Ctrl+Enter` 新标签，`Shift+Delete` 移除） |
| `Ctrl+=` / `Ctrl+-` / `Ctrl+0` | 放大 / 缩小图标 / 恢复详细信息视图 |
| `Ctrl+Shift+1…8` | 切换视图模式（同资源管理器） |
| `Alt+P` / `Alt+Shift+P` / `Ctrl+B` | 显示或隐藏预览窗格 / 详细信息窗格 / 侧边栏 |
| `Ctrl+Shift+S` | 开启 / 关闭双栏视图 |
| `Ctrl+Shift+C` / `Ctrl+Shift+M` | 复制 / 移动选中项到另一窗格（双栏） |
| `Alt+Shift+C` | 复制当前路径 |
| `Ctrl+Q` | QuickLook 快速预览（开启扩展后） |
| `Space` | 用本机 QuickLook 预览（开启扩展且 QuickLook 运行中） |
| `Shift+CapsLock` | 唤起 DropPoint 拖放中转（开启扩展后） |
| `Ctrl+R` / `F5` | 原生刷新当前焦点窗格 |
| `Alt+F` / `Ctrl+,` / `F1` | 打开更多操作菜单 / 设置 / 快捷键列表 |

窗口级快捷键可在 **设置 → 快捷键** 中重新绑定或单独删除，确认后即时生效，完整列表见[详细说明](docs/README-detailed.md#快捷键)。

## 安装与下载

从 [GitHub Releases（最新 v1.7.8）](https://github.com/GEEKCX/FileTabs/releases/latest) 获取最新版本（支持 Windows 10 / 11 x64）：

- **安装版（推荐）**：[`FileTabs-1.7.8-setup.exe`](https://github.com/GEEKCX/FileTabs/releases/download/v1.7.8/FileTabs-1.7.8-setup.exe)
  中英双语向导，用户级安装到 `%LOCALAPPDATA%\Programs\FileTabs`（无 UAC 弹窗），目录式 ReadyToRun 发布冷启动更快，卸载时自动恢复原生 Explorer 的文件夹打开关联。
- **便携版**：[`FileTabs-1.7.8-win-x64.exe`](https://github.com/GEEKCX/FileTabs/releases/download/v1.7.8/FileTabs-1.7.8-win-x64.exe)
  单文件免安装、自带 .NET 运行时，下载即用。
- **校验文件**：[`FileTabs-1.7.8-checksums.sha256`](https://github.com/GEEKCX/FileTabs/releases/download/v1.7.8/FileTabs-1.7.8-checksums.sha256)

> **可选依赖**：如需毫秒级全盘检索，建议同时运行 [Everything](https://www.voidtools.com/)；不安装也能使用本地目录搜索及全部其余功能。
>
> **关于 Windows SmartScreen 提示**：本项目为个人开源软件，暂未购买商业代码签名证书。首次运行安装包或便携版时，Windows Defender SmartScreen 可能弹出「Windows 已保护你的电脑」提示——点击**「更多信息」→「仍要运行」**即可继续。每个 Release 均附带 `checksums.sha256` 校验文件，也欢迎直接拉取源码自行编译。

<details>
<summary>常见问题与排障（杀软误删、第三方启动器）</summary>

#### 杀毒软件误删 `FileTabs.exe`，双击文件夹打不开怎么办？

如果开启了「双击文件夹 / 驱动器时用 FileTabs 打开」，当前用户的注册表重定向会指向 `FileTabs.exe`。一旦杀毒软件把 `FileTabs.exe` 隔离导致文件不存在，双击文件夹就会没有反应。按下面顺序处理：

1. **先恢复 `FileTabs.exe`**：从杀毒软件隔离区还原文件并加入信任，或重新运行安装包 / 重新解压便携版。文件还在时，直接运行下面的命令由 FileTabs 自己还原注册表（会按安装前的备份精确恢复，包括原有值）：
   ```powershell
   & "C:\你的路径\FileTabs.exe" --uninstall-redirect
   ```
2. **如果 `FileTabs.exe` 已不存在**，运行下面的 PowerShell 清理 FileTabs 写入当前用户（`HKCU`）的注册表项。它对应 `NativeRedirect` 实际写入的位置：`Directory` / `Drive` 的 `open` 与 `opennewwindow` 命令、Win+E 的 `OpenNewWindow` 命令、默认动词覆盖，以及 `HKCU\Software\FileTabs\NativeRedirectBackup` 备份；只删除变空的父键，不会动其他软件留下的值：
   ```powershell
   # 1) 删除 FileTabs 写入的打开命令（文件夹、驱动器与 Win+E）
   $commands = @(
       'HKCU:\Software\Classes\Directory\shell\open\command',
       'HKCU:\Software\Classes\Directory\shell\opennewwindow\command',
       'HKCU:\Software\Classes\Drive\shell\open\command',
       'HKCU:\Software\Classes\Drive\shell\opennewwindow\command',
       'HKCU:\Software\Classes\CLSID\{52205fd8-5dfb-447d-801a-d0b52f2e83e1}\shell\OpenNewWindow\command'
   )
   foreach ($key in $commands) {
       Remove-Item -LiteralPath $key -Recurse -Force -ErrorAction SilentlyContinue
   }

   # 2) 删除 Directory\shell 与 Drive\shell 的默认动词覆盖 (Default) = "open"
   foreach ($subKey in 'Software\Classes\Directory\shell', 'Software\Classes\Drive\shell') {
       $key = [Microsoft.Win32.Registry]::CurrentUser.OpenSubKey($subKey, $true)
       if ($key) {
           $key.DeleteValue('', $false)
           $key.Dispose()
       }
   }

   # 3) 删除 FileTabs 保存的注册表备份
   Remove-Item -LiteralPath 'HKCU:\Software\FileTabs\NativeRedirectBackup' -Recurse -Force -ErrorAction SilentlyContinue

   # 4) 只清理因为上面删除而变空的父键（不影响其他软件的值）
   $parents = @(
       'HKCU:\Software\Classes\Directory\shell\opennewwindow',
       'HKCU:\Software\Classes\Directory\shell\open',
       'HKCU:\Software\Classes\Drive\shell\opennewwindow',
       'HKCU:\Software\Classes\Drive\shell\open',
       'HKCU:\Software\Classes\CLSID\{52205fd8-5dfb-447d-801a-d0b52f2e83e1}\shell\OpenNewWindow',
       'HKCU:\Software\Classes\CLSID\{52205fd8-5dfb-447d-801a-d0b52f2e83e1}\shell',
       'HKCU:\Software\Classes\CLSID\{52205fd8-5dfb-447d-801a-d0b52f2e83e1}',
       'HKCU:\Software\Classes\Directory\shell',
       'HKCU:\Software\Classes\Drive\shell'
   )
   foreach ($key in $parents) {
       if (Test-Path -LiteralPath $key) {
           $item = Get-Item -LiteralPath $key
           if ($item.SubKeyCount -eq 0 -and $item.ValueCount -eq 0) {
               Remove-Item -LiteralPath $key -Force
           }
       }
   }

   # 5) 广播关联变更，让资源管理器立刻重新读取文件夹打开方式
   Add-Type -Namespace FileTabs -Name Shell -MemberDefinition '[DllImport("shell32.dll")] public static extern void SHChangeNotify(uint wEventId, uint uFlags, IntPtr dwItem1, IntPtr dwItem2);'
   [FileTabs.Shell]::SHChangeNotify(0x08000000, 0x0000, [IntPtr]::Zero, [IntPtr]::Zero)
   ```
   执行后双击文件夹会恢复由系统默认程序（资源管理器）打开。重新安装 FileTabs 后，可在 **设置 → 系统集成** 里再次开启重定向。

#### Listary / Quicker / ALTRun / Everything 等第三方启动器怎么配合？

| 调用路径 | 典型来源 | 行为 | 对应设置 |
|---|---|---|---|
| 走系统默认「打开文件夹」动作 | Listary / Everything 打开文件夹结果、Quicker「打开路径」、ALTRun 默认项等调用 Shell 默认动词 | 已开启注册表重定向时，以 `--shell-open` 进入 FileTabs 新标签（已打开同一目录则切换）；未开启时打开资源管理器 | 开启 FileTabs **设置 → 系统集成 → 双击文件夹 / 驱动器时用 FileTabs 打开**（推荐），无需改启动器配置 |
| 直接调用 `FileTabs.exe` 并传入文件夹路径 | 启动器里把程序改为 `FileTabs.exe`，参数填 `"{query}"` 或目录路径；如 `FileTabs.exe "D:\Projects"` | FileTabs 自己打开新标签（已有实例时直接转交），不依赖系统文件夹关联 | 不需要开启注册表重定向，只要启动器动作指向 `FileTabs.exe` 并传目录参数；脚本 / AI 工具也可用 `FileTabs.exe --api '{"v":1,"cmd":"open","path":"D:\\Projects"}'` |
| 显式调用 `explorer.exe`（含 `/select,`） | 启动器动作写死 `explorer.exe "..."`，或软件通过 `SHOpenFolderAndSelectItems` 等接口请求「在文件夹中显示」 | 绕过文件夹默认动词直接交给资源管理器；开启接管后，新打开的资源管理器窗口会被收进 FileTabs | 想统一进 FileTabs：优先把启动器动作改成直接调用 `FileTabs.exe`；或开启 FileTabs **设置 → 系统集成 → 接管新打开的文件资源管理器窗口**（按住 `Ctrl+Shift` 打开可临时绕过） |

> 三种路径中，只有第二行能稳定地在任何启动器里直达 FileTabs；第一行依赖系统的「打开文件夹」默认动词，第三行则依赖「接管新打开的文件资源管理器窗口」开关。

</details>

## 外部集成 API（只读 + 导航）

FileTabs 提供基于 CLI / 命名管道 / `WM_COPYDATA` 的集成接口，便于 PowerShell、AutoHotkey 或个人工作流脚本查询当前标签与工作区，或跳转到指定目录。协议刻意限定为**只读 + 导航**，不提供删除、移动、重命名等写操作。

```powershell
# 查询当前窗口标签、工作区与双栏状态
FileTabs.exe --api '{"v":1,"cmd":"state"}'

# 在新标签打开目录（已打开同路径则直接切换）
FileTabs.exe --api '{"v":1,"cmd":"open","path":"D:\Projects"}'
```

完整协议与字段说明见 [集成 API 文档](./docs/integration.md)。

### MCP（Model Context Protocol，只读 + 导航）

FileTabs 同时内置可选的只读 MCP stdio 服务，**默认关闭**。在 **设置 → 系统集成 → AI 与 MCP 集成** 中开启后，让 Claude Desktop、Claude Code 等 MCP 客户端以 `FileTabs.exe --mcp-stdio` 启动即可。服务提供 `get_state`、`list_commands`、`open_path`、`run_command` 四个只读 / 导航工具，不包含任何文件写入、删除、移动、重命名能力；每次工具调用都会重新读取开关。客户端配置示例与工具说明见 [集成 API 文档的 MCP 章节](./docs/integration.md)。

## 数据安全与恢复

所有配置与会话数据均保存在本机 `%APPDATA%\FileTabs`（可在 **设置 → 数据与恢复** 中一键打开），不上传云端、无需账号：

- **原子写与 `.bak` 备份**：每次保存自动保留上一版 `.bak`；读取时若主文件缺失或损坏，自动回退 `.bak` 并将坏文件另存为 `.bad`。
- **崩溃兜底**：UI 线程异常会先同步保存当前会话，再弹出恢复对话框，支持一键重启恢复。

详见 [数据与恢复说明](./docs/README-detailed.md#数据与恢复)。

## 从源码构建

环境要求：Windows 10/11 x64、[.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0)。

```powershell
# 编译 Debug
dotnet build FileTabs.csproj

# 运行单元测试
dotnet test tests/FileTabs.Tests/FileTabs.Tests.csproj

# 发布 Release（Portable / Installer）
.\publish.ps1
```

更多构建选项、Inno Setup 打包与内置性能基准（`FileTabs.exe --bench`）说明，请查阅 [详细文档](./docs/README-detailed.md#构建)。

## 文档索引

- [详细功能、构建与性能基准](./docs/README-detailed.md)
- [产品定位、竞品对比与路线图](./docs/chrome-style-positioning-and-roadmap.md)
- [外部工具集成 API 协议](./docs/integration.md)
- [地址栏专项研究](./docs/arke-addressbar-study.md)
- [扩展开关中心 PRD](./docs/extensions-switch-center-prd.md)
- [更新日志（CHANGELOG）](./CHANGELOG.md)

## 技术栈与许可

- **技术栈**：C# / .NET 10 · WPF + WinForms（宿主 `IExplorerBrowser`）· Windows API Code Pack · [WPF-UI](https://wpfui.lepo.co/) · [Lucide](https://lucide.dev/) · [Everything SDK](https://www.voidtools.com/)
- **开源许可**：[MIT License](./LICENSE)
