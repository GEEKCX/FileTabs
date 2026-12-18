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
  </p>

  <p>
    <strong>简体中文</strong> · <a href="./README.en.md">English</a> · <a href="https://github.com/GEEKCX/FileTabs/releases/latest">下载安装包（v1.6.9）</a> · <a href="./CHANGELOG.md">更新日志</a>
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
工具栏右上角「扩展」面板收录 7 个内置效率工具，默认全部关闭以保持界面克制；开启后工具类扩展以非模态单实例小窗运行，不加载任何第三方 DLL：

- **目录模板**：使用 `{名称}` / `{序号}` / `{日期}` / `{月份}` 变量批量生成标准化目录树。
- **批量重命名**：模板化改名，执行前逐项预览并拦截重名、非法字符与冲突，支持撤销。
- **目录清单**：后台扫描当前目录并导出为 CSV、Markdown 或 JSON。
- **目录清理**：一键找出空文件夹、体积最大的 N 个文件与长期未修改文件，删除统一进回收站。
- **NekoDrop 互传**：点击即启动本机 [NekoDrop](https://github.com/zheznanohana/nekodrop)；当前有选中的文件或文件夹时通过 `nekodrop.exe --send` 交给它发送，没有选中项时直接打开 NekoDrop 主界面，传输通过 AirDrop、Quick Share、小米 / OPPO / 华为互传或 LocalSend 完成；需先安装 NekoDrop，未安装时提供下载页入口。
- **QuickLook（`Ctrl+Q`）**：浮层预览图片与文本，自动识别 OneDrive 云端占位文件，不会误触发按需下载。
- **DropPoint（`Shift+CapsLock`）**：在光标所在屏幕唤起临时拖放中转点，方便跨窗口拖拽到微信、浏览器上传框等目标。

### 性能、视觉与系统细节
- **原生深浅色主题**：支持浅色 / 深色 / 跟随系统，进程级深色模式在 Shell 句柄创建前生效，文件列表与外壳配色保持统一。
- **大目录与低开销优化**：热路径直接通过 `IFolderView` O(1) 查询，避免大目录全选卡顿；后台扫描自动降 IO 优先级，隐藏到托盘 60 秒后自动释放闲置缓存与工作集；批量删除优先走快速回收站路径。
- **自动更新与校验**：应用内检查 GitHub Releases 更新，下载与启动前双重校验 SHA-256 哈希。

## 常用快捷键

| 快捷键 | 功能 |
|---|---|
| `Ctrl+T` / `Ctrl+W` | 新建 / 关闭当前标签 |
| `Ctrl+Shift+T` | 重开最近关闭的标签 |
| `Ctrl+Left` / `Ctrl+Right` | 切换到左侧 / 右侧标签 |
| `Alt+Left` / `Alt+Right` | 当前标签后退 / 前进 |
| `Ctrl+L` | 聚焦统一地址栏（路径 / `>` 命令 / 搜索） |
| `Ctrl+F` | 全局搜索 |
| `Ctrl+Shift+P` | 打开命令面板 |
| `Ctrl+S` / `Ctrl+O` | 保存 / 切换命名工作区 |
| `Ctrl+H` | 浏览历史 |
| `Ctrl+Shift+C` / `Ctrl+Shift+M` | 复制 / 移动选中项到另一窗格（双栏） |
| `Ctrl+Q` | QuickLook 快速预览（开启扩展后） |
| `Shift+CapsLock` | 唤起 DropPoint 拖放中转（开启扩展后） |
| `Ctrl+R` / `F5` | 原生刷新当前焦点窗格 |

全部窗口级快捷键均可在 **设置 → 快捷键** 中重新绑定并即时生效。

## 安装与下载

从 [GitHub Releases（最新 v1.6.9）](https://github.com/GEEKCX/FileTabs/releases/latest) 获取最新版本（支持 Windows 10 / 11 x64）：

- **安装版（推荐）**：[`FileTabs-1.6.9-setup.exe`](https://github.com/GEEKCX/FileTabs/releases/download/v1.6.9/FileTabs-1.6.9-setup.exe)
  中英双语向导，用户级安装到 `%LOCALAPPDATA%\Programs\FileTabs`（无 UAC 弹窗），目录式 ReadyToRun 发布冷启动更快，卸载时自动恢复原生 Explorer 的文件夹打开关联。
- **便携版**：[`FileTabs-1.6.9-win-x64.exe`](https://github.com/GEEKCX/FileTabs/releases/download/v1.6.9/FileTabs-1.6.9-win-x64.exe)
  单文件免安装、自带 .NET 运行时，下载即用。
- **校验文件**：[`FileTabs-1.6.9-checksums.sha256`](https://github.com/GEEKCX/FileTabs/releases/download/v1.6.9/FileTabs-1.6.9-checksums.sha256)

> **可选依赖**：如需毫秒级全盘检索，建议同时运行 [Everything](https://www.voidtools.com/)；不安装也能使用本地目录搜索及全部其余功能。
>
> **关于 Windows SmartScreen 提示**：本项目为个人开源软件，暂未购买商业代码签名证书。首次运行安装包或便携版时，Windows Defender SmartScreen 可能弹出「Windows 已保护你的电脑」提示——点击**「更多信息」→「仍要运行」**即可继续。每个 Release 均附带 `checksums.sha256` 校验文件，也欢迎直接拉取源码自行编译。

## 外部集成 API（只读 + 导航）

FileTabs 提供基于 CLI / 命名管道 / `WM_COPYDATA` 的集成接口，便于 PowerShell、AutoHotkey 或个人工作流脚本查询当前标签与工作区，或跳转到指定目录。协议刻意限定为**只读 + 导航**，不提供删除、移动、重命名等写操作。

```powershell
# 查询当前窗口标签、工作区与双栏状态
FileTabs.exe --api '{"v":1,"cmd":"state"}'

# 在新标签打开目录（已打开同路径则直接切换）
FileTabs.exe --api '{"v":1,"cmd":"open","path":"D:\Projects"}'
```

完整协议与字段说明见 [集成 API 文档](./docs/integration.md)。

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
