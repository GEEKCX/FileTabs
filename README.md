# FileTabs

**文件领域的 Chrome** —— 在 Windows 原生 Explorer 视图之上，叠加标签、工作区、命令面板与全盘搜索。
Windows 10/11 x64 · [English](./README.en.md)

> 文件列表、右键菜单、缩略图、预览窗格全部来自 Windows 本身，不是重新画的一套界面。
> 你在 Chrome 里习惯的操作方式，这里都能用——只是对象是本地文件。

## 截图

![FileTabs 主界面：多标签、书签栏与原生文件列表](./docs/screenshots/01-main.png)

*截图中的文件与文件夹均为模拟数据，不含任何真实用户信息。*

## 核心亮点

- **原生 Shell 视图**：不做自绘列表。系统右键菜单、文件关联、缩略图、拖放语义、预览窗格 100% 保真——这是它和所有"重新实现一个文件管理器"的工具最根本的区别。
- **Chrome 式工作流**：标签页可固定、拖拽排序、关闭其他 / 右侧；`Ctrl+Shift+T` 重开误关标签；命名工作区一键切换整组标签；`Ctrl+Shift+P` 命令面板键盘直达。
- **Everything 全盘搜索**：`Ctrl+F` 聚焦搜索，2 秒超时保护；按文件类型（文档 / 图片 / 视频 / 音频 / 压缩包 / 文件夹）和范围（此电脑 / 当前文件夹 / 盘符）过滤；结果可打开所在文件夹、复制完整路径。没装 Everything 时其余功能照常可用。

## 功能一览

**浏览与导航**
- 多标签 + 双栏并排浏览，每标签独立保存视图状态、滚动位置与历史
- 面包屑导航 + `Ctrl+L` 地址栏编辑；按文件夹记住详细信息和列表等视图选择
- 书签栏：拖入文件 / 文件夹即可，点击直达、支持新标签打开与重命名
- 会话恢复：退出后标签原样还原，崩溃时同步保存会话并提供恢复入口

**效率工具**（6 个内置扩展，默认全部关闭，按需开启）
- 目录模板：用 `{名称}` / `{序号}` / `{日期}` 变量批量生成目录树
- 批量重命名：模板化改名，执行前逐项预览重名、非法字符与目标冲突
- 目录清单：把当前目录导出为 CSV / Markdown / JSON
- 目录清理：扫描空文件夹、最大的 N 个文件、长期未修改文件，删除统一进回收站
- QuickLook：`Ctrl+Q` 浮层预览图片 / 文本，云端占位文件不会被误触发下载
- DropPoint：`Shift+CapsLock` 唤起临时托盘点，跨窗口拖文件到微信 / 浏览器上传等目标

**其他**
- 命令面板、快速回收站、双栏同步浏览、只读集成 API、浅色 / 深色 / 跟随系统主题、单实例 + 常驻托盘

## 常用快捷键

| 按键 | 功能 |
|---|---|
| `Ctrl+T` / `Ctrl+W` | 新建 / 关闭标签 |
| `Ctrl+Shift+T` | 重开最近关闭的标签 |
| `Ctrl+Left` / `Ctrl+Right` | 切换左右标签 |
| `Alt+Left` / `Alt+Right` | 当前标签后退 / 前进 |
| `Ctrl+F` / `Ctrl+L` | 全盘搜索 / 编辑地址栏 |
| `Ctrl+S` / `Ctrl+O` | 保存 / 切换工作区 |
| `Ctrl+Shift+P` | 命令面板 |
| `Ctrl+Shift+C` / `Ctrl+Shift+M` | 复制 / 移动选中项到另一窗格（双栏） |
| `Ctrl+Q` | 快速预览 |

全部可在「设置 → 快捷键」中重新绑定。完整表格见[详细文档](./docs/README-detailed.md#快捷键)。

## 下载

从 [Releases](https://github.com/GEEKCX/FileTabs/releases) 下载：

- **安装版（推荐）**：`FileTabs-x.y.z-setup.exe`，per-user 安装、无 UAC 弹窗，卸载时自动恢复原生 Explorer 的文件夹打开方式。
- **便携版**：`FileTabs-x.y.z-win-x64.exe`，单文件免安装、自带 .NET 运行时。

## 数据与安全

数据保存在 `%APPDATA%\FileTabs`（设置 → 数据与恢复 → 打开数据目录可直接打开）。每次保存保留上一版 `.bak`，主文件损坏时自动回退并把坏文件另存为 `.bad`。集成 API 为**只读 + 导航**，不提供删除 / 移动 / 重命名等写操作。详见[详细文档](./docs/README-detailed.md#数据与恢复)。

## 文档

- [产品定位与三期路线图](./docs/chrome-style-positioning-and-roadmap.md)
- [地址栏研究](./docs/arke-addressbar-study.md)
- [扩展开关中心 PRD](./docs/extensions-switch-center-prd.md)
- [集成 API 协议](./docs/integration.md)
- [完整功能 / 构建 / 性能基准 / 致谢](./docs/README-detailed.md)

## 技术栈

C# / .NET 10 · WPF + WinForms（承载 `ExplorerBrowser`）· Windows API Code Pack · WPF-UI · Everything SDK · MIT 许可

构建与性能基准见[详细文档](./docs/README-detailed.md#构建)。
