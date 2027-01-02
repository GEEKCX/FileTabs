<div align="center">
  <picture>
    <source media="(prefers-color-scheme: dark)" srcset="./icon/FileTabs-banner-dark.svg" />
    <source media="(prefers-color-scheme: light)" srcset="./icon/FileTabs-banner-light.svg" />
    <img alt="FileTabs — Native Multi-Tab File Manager for Windows" src="./icon/FileTabs-banner-light.svg" width="520" />
  </picture>

  <p><strong>像用浏览器一样管理文件，用的还是 Windows 原生资源管理器</strong></p>

  <p>
    <a href="https://github.com/GEEKCX/FileTabs/releases/latest"><img alt="Release" src="https://img.shields.io/github/v/release/GEEKCX/FileTabs?style=flat-square&color=0078D4" /></a>
    <img alt="Platform" src="https://img.shields.io/badge/Windows-10%20%2F%2011%20x64-0078D4?style=flat-square" />
    <img alt="Runtime" src="https://img.shields.io/badge/.NET-10-512BD4?style=flat-square" />
    <a href="./LICENSE"><img alt="License" src="https://img.shields.io/github/license/GEEKCX/FileTabs?style=flat-square" /></a>
    <a href="https://github.com/GEEKCX/FileTabs/releases/latest"><img alt="VirusTotal" src="https://img.shields.io/badge/VirusTotal-scan%20report-394EFF?style=flat-square" /></a>
  </p>

  <p>
    <strong>简体中文</strong> · <a href="./README.en.md">English</a> · <a href="https://github.com/GEEKCX/FileTabs/releases/latest">下载（v1.8.1）</a> · <a href="#快速上手">快速上手</a> · <a href="#常见问题">常见问题</a> · <a href="./CHANGELOG.md">更新日志</a>
  </p>
</div>

FileTabs 是一款 Windows 10/11 多标签文件管理器。文件列表直接使用 Windows 自带的资源管理器视图（`IExplorerBrowser`），右键菜单、缩略图、预览窗格、拖放和 OneDrive 状态都和系统里一样。在它外面，FileTabs 加上了浏览器式的标签、书签、历史记录和快捷键，以及双栏、工作区、命令面板和一组可选的效率工具。

![FileTabs 功能演示：多标签、批量重命名、书签面板、历史记录、双栏和自由布局](./docs/screenshots/demo.gif)

*演示和截图中的文件均为示例数据。*

<details>
<summary>查看静态截图</summary>

![FileTabs 主界面：标签、书签栏和原生文件列表](./docs/screenshots/01-main.png)

![FileTabs 深色主题下的双栏视图：左右并排浏览两个文件夹](./docs/screenshots/02-dual-pane.png)

</details>

## 为什么用 FileTabs

- **文件列表原汁原味。** Git、7-Zip、网盘等软件加进右键菜单的功能照常可用，文件操作的习惯也不用改。
- **操作方式和 Chrome 一致。** `Ctrl+T` 新建标签，`Ctrl+Shift+T` 找回关掉的标签，`Ctrl+D` 加书签，`Ctrl+H` 看历史，`Ctrl+1…9` 直达标签。
- **常用的地方一步就到。** 书签栏、双击空白处弹出的书签面板、可搜索的历史记录和命令面板，都能少点几层目录。
- **关掉再开，一切还在。** 退出或意外崩溃后，标签会自动恢复。一组常用标签还能存成工作区，随时切换。
- **默认简洁，需要再加。** 快速传输默认开启；批量重命名、目录清理等其余扩展默认关闭，开启后才会出现。
- **免费开源，免管理员权限。** 不需要账号，数据只存在本机，卸载时自动还原系统的文件夹打开方式。

<details>
<summary>和资源管理器、自绘文件管理器的对比</summary>

| | Windows 资源管理器 | 自绘文件管理器 | FileTabs |
|---|---|---|---|
| 文件列表与右键菜单 | 原生 | 自行实现，兼容程度不一 | 原生 |
| 标签 | Windows 11 提供基础标签 | 多数支持 | 固定、重开、搜索、会话恢复 |
| 书签栏 | 无 | 少见 | 支持文件和文件夹 |
| 双栏 | 无 | 部分支持 | 支持，可联动浏览 |
| 工作区与命令面板 | 无 | 部分支持 | 支持 |
| 搜索 | 系统索引 | 各不相同 | Everything，未安装时本地搜索 |
| 安装权限 | 系统自带 | 部分需要管理员权限 | 用户级安装或免安装 |

</details>

## 下载与安装

从 [GitHub Releases](https://github.com/GEEKCX/FileTabs/releases/latest) 下载最新版本（v1.8.1），支持 Windows 10 / 11 x64。

| 版本 | 下载 | 说明 |
|---|---|---|
| **安装版（推荐）** | [`FileTabs-1.8.1-setup.exe`](https://github.com/GEEKCX/FileTabs/releases/download/v1.8.1/FileTabs-1.8.1-setup.exe) | 安装到当前用户目录，不弹 UAC，启动更快。卸载时自动还原文件夹打开方式 |
| 便携版 | [`FileTabs-1.8.1-win-x64.exe`](https://github.com/GEEKCX/FileTabs/releases/download/v1.8.1/FileTabs-1.8.1-win-x64.exe) | 单个 exe，自带运行时，下载后直接运行 |
| 校验文件 | [`FileTabs-1.8.1-checksums.sha256`](https://github.com/GEEKCX/FileTabs/releases/download/v1.8.1/FileTabs-1.8.1-checksums.sha256) | 用于核对下载文件的 SHA-256 |

首次运行时如果出现「Windows 已保护你的电脑」，点**「更多信息」→「仍要运行」**。这是因为项目暂未购买代码签名证书。之后可以在 **设置 → 关于** 里检查更新，更新包会先校验 SHA-256 再安装。

## 快速上手

1. **打开几个标签。** 选中文件夹按 `Ctrl+Enter`，或按 `Ctrl+T` 新建。
2. **收藏常用文件夹。** 按 `Ctrl+D`，或者把文件夹拖到书签栏。之后在文件列表空白处双击，就能从书签面板跳过去。
3. **找不到功能就搜。** 按 `Ctrl+Shift+P` 打开命令面板，按 `F1` 查看全部快捷键。
4. **让它接管日常打开文件夹。** 在 **设置 → 系统集成** 中开启「双击文件夹 / 驱动器时用 FileTabs 打开」。
5. **按需开启扩展。** 点工具栏右侧的「扩展」按钮。

下面这些软件都是可选的：

| 软件 | 带来的能力 | 没有安装时 |
|---|---|---|
| [Everything](https://www.voidtools.com/) | 毫秒级全盘搜索 | 在本地文件夹内搜索 |
| [QuickLook](https://github.com/QL-Win/QuickLook) | 按空格预览更多格式的文件 | 用内置预览查看图片和文本 |
| [NekoDrop](https://github.com/zheznanohana/nekodrop) | 把文件发送到手机等设备 | 「NekoDrop 互传」扩展会给出下载入口 |

## 功能

### 标签与工作区

- 拖动排序、固定、复制标签，中键关闭，`Ctrl+Shift+T` 重新打开。标签多了可以按 `Ctrl+Shift+A` 搜索。
- 把文件拖到标签上，会移动到那个文件夹；按住 `Ctrl` 则是复制。
- 每个文件夹会记住自己的视图方式。
- 退出后重新打开，标签原样恢复。暂时打不开的位置也会保留，下次启动再试。
- `Ctrl+S` 把当前这组标签存为工作区，`Ctrl+O` 切换工作区。

### 书签

- **书签栏**：拖入文件或文件夹即可添加。中键或 `Ctrl`+单击在新标签打开，右键可以重命名或删除。`Ctrl+Shift+D` 一次收藏所有标签。
- **书签面板**：在文件列表空白处双击，或按 `Alt+B`。面板里有书签、最近访问和常用位置，点星标就能收藏当前文件夹，按 `1…9` 直接打开对应书签。
- 双击空白处的动作可以在 **设置 → 标签页与浏览** 中改为返回上一级，或者关闭。

### 历史记录

`Ctrl+H` 打开历史记录，再按 `Enter` 就回到上一个文件夹。

- 记录按今天、昨天、本周、更早分组，顶部列出最近关闭的标签。
- 输入关键词筛选，多个关键词用空格隔开。
- `Enter` 在当前窗格打开，已打开的文件夹会切到对应标签；`Ctrl+Enter` 或中键在新标签打开。
- 可以直接加书签、在另一窗格打开或复制路径。
- 可以删除单条，或清除最近一小时、今天、全部记录，删错了能撤销。已经不存在的本地文件夹会被标出，可一键清理。

### 地址栏、搜索与命令面板

- **地址栏**（`Ctrl+L`）：输入路径跳转，支持 UNC 路径、环境变量和 `shell:` 位置，`Alt+Enter` 在新标签打开；以 `>` 开头执行命令；输入普通关键词直接搜索。补全列表会把常去的文件夹排在前面。
- **搜索**（`Ctrl+F`）：Everything 运行时搜索全盘，否则在后台搜索本地文件夹。结果可以按文件类型和范围筛选。
- **命令面板**（`Ctrl+Shift+P`）：在一个框里查找命令、扩展、工作区、标签、书签和最近访问。

### 双栏

`Ctrl+Shift+S` 打开双栏，左右对照两个文件夹。`Ctrl+Shift+C` / `Ctrl+Shift+M` 把选中项复制或移动到另一侧，也可以开启联动，让两侧同步切换文件夹。

### 外观与自由布局

- 支持浅色、深色和跟随系统，文件列表会一起切换。
- 右键点击地址栏、书签栏或工具栏，选择**自由布局**，就能上下拖动调整这三栏的顺序，也能把扩展图标拖到地址栏两侧、书签栏右端或工具栏的任意位置。点「完成」或按 `Esc` 退出，「恢复默认」可以还原。

### 与系统配合

以下选项在 **设置 → 系统集成** 和 **设置 → 启动** 中，默认关闭：

- 双击文件夹、驱动器或按 `Win+E` 时用 FileTabs 打开。
- 把其他程序打开的资源管理器窗口收进 FileTabs，按住 `Ctrl+Shift` 可临时跳过。
- 登录 Windows 时自动启动，关闭窗口时留在系统托盘。

## 扩展

快速传输默认开启，其余 7 个内置扩展默认关闭。在工具栏的「扩展」菜单或 **设置 → 扩展** 中开关。

- 在扩展菜单里点一行即可打开，点图钉决定是否固定到工具栏。
- 每个扩展都能绑定快捷键，也能从命令面板打开。
- 工具窗口可以和主窗口同时使用。主窗口换了文件夹或选中项后，可以一键切换过去。`Ctrl+Enter` 执行，`Esc` 关闭。

| 扩展 | 用途 |
|---|---|
| **批量重命名** | 查找替换（支持正则）、加前后缀或按格式命名。改动实时预览，冲突项可以跳过，执行后可以撤销。多选文件后点工具栏的「重命名」也能打开 |
| **快速传输** | 默认开启。在本机固定磁盘上加速较大批量的复制和移动，包括机械硬盘和跨盘移动。进度显示在状态栏，可以暂停、取消和撤销 |
| **QuickLook 快速预览** | `Ctrl+Q` 预览选中的文件。本机 QuickLook 运行时交给它处理，也可以按空格；否则使用内置预览。不会触发云端文件下载 |
| **目录清理** | 找出大文件、长期未修改的文件和空文件夹。可以预览、定位和跨分类勾选，删除前再次核对，统一移入回收站 |
| **目录模板** | 把常用的目录结构存成模板，用 `{名称}`、`{序号}`、`{日期}`、`{月份}` 批量生成 |
| **目录清单** | 把文件夹内容导出为 CSV、Markdown 或 JSON |
| **DropPoint 拖放中转** | 在任何程序里按 `Shift+CapsLock` 唤出临时中转点，先把文件放进去，再拖到聊天窗口或网页上传框 |
| **NekoDrop 互传** | 把选中的文件交给本机 NekoDrop，通过 AirDrop、Quick Share、手机互传或 LocalSend 发送 |

<details>
<summary>快速传输什么时候生效</summary>

快速传输只接手能安全完成的操作，其余情况整批交给 Windows 处理，并且从不覆盖已有文件。

- **生效的操作**：`Ctrl+V`、工具栏粘贴、双栏之间复制或移动、把文件拖到标签上。文件列表内的拖放和右键菜单里的粘贴仍由系统处理。
- **生效的条件**：本机固定 NTFS 或 ReFS 磁盘。一次操作达到 20 项、包含文件夹，或文件合计超过 64 MB 时接手。移动时一个文件夹只算 1 项。机械硬盘会降低并发并按顺序处理。
- **交给系统的情况**：有重名、在原文件夹粘贴、空间不足，包含链接、云同步文件、加密文件或系统目录，以及涉及 U 盘、网络位置。跨盘移动会先复制并核对，全部成功后再删除源文件。
- **撤销**：完成后按 `Ctrl+Z` 撤销，`Ctrl+Y` 重做。撤销复制会把副本移入回收站，撤销移动会把文件放回原处。

</details>

## 性能

- 最近使用的标签保持就绪，切回时不用重新加载；闲置较久的标签会释放占用的资源。
- 本地搜索和文件夹大小统计并行进行。没有 Everything 时，同一文件夹的后续搜索会复用内存索引。
- 批量删除在条件允许时走更快的回收站通道。
- 隐藏到托盘 60 秒后释放闲置内存。
- 配置较低的电脑可以在 **设置 → 性能** 中开启「性能优先模式」。

## 常用快捷键

标签、地址栏和书签沿用 Chrome 的按键，文件和视图操作沿用资源管理器的按键。

| 快捷键 | 功能 |
|---|---|
| `Ctrl+T` / `Ctrl+W` | 新建 / 关闭标签 |
| `Ctrl+Shift+T` | 重新打开关闭的标签 |
| `Ctrl+Tab` / `Ctrl+1…9` | 切换标签 / 跳到指定标签 |
| `Ctrl+Enter` | 在新标签打开选中的文件夹 |
| `Ctrl+L` | 编辑地址栏 |
| `Ctrl+F` | 搜索 |
| `Ctrl+D` | 把当前文件夹加入书签 |
| `Alt+B` | 打开书签面板 |
| `Ctrl+H` | 打开历史记录 |
| `Ctrl+Shift+P` | 打开命令面板 |
| `Ctrl+Shift+S` | 开关双栏 |
| `Ctrl+S` / `Ctrl+O` | 保存 / 切换工作区 |
| `Ctrl+,` / `F1` | 打开设置 / 查看快捷键 |

<details>
<summary>更多快捷键</summary>

| 快捷键 | 功能 |
|---|---|
| `Ctrl+Shift+Tab` | 切换到左侧标签 |
| `Ctrl+PgUp` / `Ctrl+PgDn` | 切换到左侧 / 右侧标签（也可用 `Ctrl+←` / `Ctrl+→`） |
| `Ctrl+Shift+PgUp` / `Ctrl+Shift+PgDn` | 向左 / 向右移动标签 |
| `Ctrl+Shift+A` | 搜索已打开的标签 |
| `Ctrl+Shift+K` | 复制当前标签 |
| `Alt+←` / `Alt+→` / `Alt+↑` | 后退 / 前进 / 上一级 |
| `Alt+Home` | 回到主页（新标签的默认位置） |
| `Alt+D` / `F4` | 编辑地址栏 |
| `F3` / `Ctrl+E` / `Ctrl+K` | 搜索 |
| `Ctrl+R` / `F5` | 刷新 |
| `F6` | 在地址栏、搜索框和文件列表间切换焦点 |
| `Ctrl+Shift+D` | 把所有标签加入书签 |
| `Ctrl+Shift+B` / `Ctrl+Shift+O` | 显示或隐藏书签栏 / 搜索书签 |
| `Ctrl+=` / `Ctrl+-` / `Ctrl+0` | 放大 / 缩小图标 / 恢复详细信息视图 |
| `Ctrl+Shift+1…8` | 切换视图方式 |
| `Alt+P` / `Alt+Shift+P` / `Ctrl+B` | 显示或隐藏预览窗格 / 详细信息窗格 / 侧边栏 |
| `Ctrl+Shift+C` / `Ctrl+Shift+M` | 复制 / 移动到另一窗格 |
| `Alt+Shift+C` | 复制当前路径 |
| `` Ctrl+` `` | 在终端打开当前文件夹 |
| `Alt+F` | 打开「更多操作」菜单 |
| `Ctrl+Shift+W` | 关闭窗口 |
| `Ctrl+Q` / `Space` | 快速预览（需开启扩展，`Space` 还需 QuickLook 正在运行） |
| `Shift+CapsLock` | 唤出拖放中转（需开启扩展） |

</details>

在 **设置 → 快捷键** 中可以修改或单独删除某个快捷键，也能给固定标签、双栏联动和各个扩展指定按键。`Ctrl+D` 用于添加书签，删除文件请按 `Delete`。完整列表见[快捷键说明](./docs/README-detailed.md#快捷键)。

## 常见问题

<details>
<summary>为什么开启快速传输后，还是弹出系统的复制窗口？</summary>

通常是这次操作不到 20 项、不含文件夹且合计不到 64 MB，目标位置有重名，或者用的是文件列表内拖放和右键菜单粘贴。这些情况会交给 Windows 处理，详见上面的「快速传输什么时候生效」。

</details>

<details>
<summary>按空格为什么没有预览？</summary>

先开启「QuickLook 快速预览」扩展，并确认本机 [QuickLook](https://github.com/QL-Win/QuickLook) 正在运行。没有 QuickLook 时，按 `Ctrl+Q` 使用内置预览。

</details>

<details>
<summary>界面布局调乱了怎么恢复？</summary>

右键点击工具栏空白处，选择「自由布局」，再点「恢复默认」。

</details>

<details>
<summary>杀毒软件误删 `FileTabs.exe`，双击文件夹打不开怎么办？</summary>

如果开启了「双击文件夹 / 驱动器时用 FileTabs 打开」，当前用户的注册表重定向会指向 `FileTabs.exe`。一旦杀毒软件把 `FileTabs.exe` 隔离导致文件不存在，双击文件夹就会没有反应。按下面顺序处理：

1. **先恢复 `FileTabs.exe`**：从杀毒软件隔离区还原文件并加入信任，或重新运行安装包 / 重新下载便携版。文件还在时，直接运行下面的命令由 FileTabs 自己还原注册表（会按安装前的备份精确恢复，包括原有值）：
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

</details>

<details>
<summary>Listary / Quicker / ALTRun / Everything 等第三方启动器怎么配合？</summary>

| 调用路径 | 典型来源 | 行为 | 对应设置 |
|---|---|---|---|
| 走系统默认「打开文件夹」动作 | Listary / Everything 打开文件夹结果、Quicker「打开路径」、ALTRun 默认项等调用 Shell 默认动词 | 已开启注册表重定向时，以 `--shell-open` 进入 FileTabs 新标签（已打开同一目录则切换）；未开启时打开资源管理器 | 开启 FileTabs **设置 → 系统集成 → 双击文件夹 / 驱动器时用 FileTabs 打开**（推荐），无需改启动器配置 |
| 直接调用 `FileTabs.exe` 并传入文件夹路径 | 启动器里把程序改为 `FileTabs.exe`，参数填 `"{query}"` 或目录路径；如 `FileTabs.exe "D:\Projects"` | FileTabs 自己打开新标签（已有实例时直接转交），不依赖系统文件夹关联 | 不需要开启注册表重定向，只要启动器动作指向 `FileTabs.exe` 并传目录参数；脚本 / AI 工具也可用 `FileTabs.exe --api '{"v":1,"cmd":"open","path":"D:\\Projects"}'` |
| 显式调用 `explorer.exe`（含 `/select,`） | 启动器动作写死 `explorer.exe "..."`，或软件通过 `SHOpenFolderAndSelectItems` 等接口请求「在文件夹中显示」 | 绕过文件夹默认动词直接交给资源管理器；开启接管后，新打开的资源管理器窗口会被收进 FileTabs | 想统一进 FileTabs：优先把启动器动作改成直接调用 `FileTabs.exe`；或开启 FileTabs **设置 → 系统集成 → 接管新打开的文件资源管理器窗口**（按住 `Ctrl+Shift` 打开可临时绕过） |

> 三种路径中，只有第二行能稳定地在任何启动器里直达 FileTabs；第一行依赖系统的「打开文件夹」默认动词，第三行则依赖「接管新打开的文件资源管理器窗口」开关。

</details>

## 脚本与 AI 集成

PowerShell、AutoHotkey 等工具可以通过命令行、命名管道或 `WM_COPYDATA` 查询 FileTabs 的状态或打开文件夹。接口只支持**查询和导航**，不能删除、移动或重命名文件。

```powershell
# 查询当前标签、工作区和双栏状态
FileTabs.exe --api '{"v":1,"cmd":"state"}'

# 在新标签打开文件夹（已打开则切换过去）
FileTabs.exe --api '{"v":1,"cmd":"open","path":"D:\\Projects"}'
```

FileTabs 还内置了 MCP 服务，默认关闭。在 **设置 → 系统集成 → AI 与 MCP 集成** 中开启并复制配置，Claude Desktop、Claude Code 等客户端就能通过 `FileTabs.exe --mcp-stdio` 使用 `get_state`、`list_commands`、`open_path`、`run_command` 四个工具，权限范围与上面相同。

详见[集成 API 文档](./docs/integration.md)。

## 数据与恢复

设置、标签、书签和历史记录都保存在 `%APPDATA%\FileTabs`，不会上传。在 **设置 → 关于 → 数据与更新** 中可以打开这个目录。

- 每次保存都会保留上一版 `.bak`。文件损坏时自动用备份恢复，损坏的文件另存为 `.bad`。
- 发生意外错误时，会先保存当前标签，再提供重启恢复。
- 文件操作进行中退出，会先询问是否等它完成。

详见[数据与恢复说明](./docs/README-detailed.md#数据与恢复)。

## 从源码构建

需要 Windows 10/11 x64 和 [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0)。

```powershell
# 编译
dotnet build FileTabs.csproj

# 运行测试
dotnet test tests/FileTabs.Tests/FileTabs.Tests.csproj

# 发布便携版；加 -Target Installer 生成安装包所需的文件
.\publish.ps1
```

安装包制作和内置性能测试（`FileTabs.exe --bench`）见[构建说明](./docs/README-detailed.md#构建)。

## 更多文档

- [详细功能、快捷键与构建说明](./docs/README-detailed.md)
- [集成 API 与 MCP](./docs/integration.md)
- [产品定位与路线图](./docs/chrome-style-positioning-and-roadmap.md)
- [性能设置说明](./docs/low-end-pc-optimization.md)
- [地址栏设计研究](./docs/arke-addressbar-study.md)
- [更新日志](./CHANGELOG.md)

遇到问题或有建议，欢迎[提交 Issue](https://github.com/GEEKCX/FileTabs/issues/new)。

## 技术栈与许可

C# / .NET 10 · WPF + WinForms（承载 `IExplorerBrowser`）· [Windows API Code Pack](https://github.com/aybe/Windows-API-Code-Pack-1.1) · [WPF-UI](https://wpfui.lepo.co/) · [Lucide](https://lucide.dev/) · [Everything SDK](https://www.voidtools.com/)

本项目采用 [MIT 许可](./LICENSE)。
