# Changelog

All notable changes to this project are documented here.

The format is based on [Keep a Changelog](https://keepachangelog.com/en/1.1.0/),
and this project adheres to
[Semantic Versioning](https://semver.org/spec/v2.0.0.html). The project is
[MIT licensed](./LICENSE).

## [1.4.3] - 2026-11-29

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

