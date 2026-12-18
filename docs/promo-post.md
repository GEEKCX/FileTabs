# FileTabs 推广帖（v1.6.4 · 精简实战版）

## 标题（二选一）

- **V2EX / 知乎**：`Clover 原生平替 FileTabs：不重画文件列表，给 Win11 补上顶部书签栏、双栏和会话恢复（开源）`
- **小红书 / 即刻**：`Clover 停更找不到平替，非程序员自己搓了个带书签栏的 Win11 资源管理器`

---

## V2EX 首发版（可直接复制发帖，已含图片直链）

市面上大部分第三方文件管理器（包括 Files App），装完最难受的一点是**自己重画了文件列表**——右键里的 7-Zip、Git、网盘菜单变慢甚至消失，缩略图和 OneDrive 状态也经常错乱。

但原生这边也不好用：Clover 多年停更闪退，360 文件夹太重，Win11 自带的标签页又**没有顶部书签栏、关窗标签直接清空、也没有双栏**。

我不是程序员，只是带书签栏的资源管理器用了很多年戒不掉，干脆自己手搓了一个开源版本 **FileTabs**（v1.6.4，Windows 10/11 x64）。

**核心做法反过来：文件列表一行不重画，直接嵌 Windows 原生 Explorer 视图。** 右键菜单、缩略图、拖放和云盘状态 100% 走系统原生，外面只补最刚需的四件事：

1. **顶部书签栏**：文件和文件夹都能直接拖上去，点一下直达。
2. **不丢标签**：固定标签、`Ctrl+Shift+T` 重开、退出和崩溃自动恢复，支持命名工作区一键切换整组目录。
3. **双栏对照**：一键分屏，`Ctrl+Shift+C / M` 直接把选中项复制或移动到另一栏。
4. **双引擎搜索**：装了 Everything 就走全盘秒搜（按文档 / 图片 / 视频 / 音频 / 压缩包 / 程序 / 文件夹筛选）；没装 Everything 自动切回本地目录搜索，`Ctrl+Shift+F` 实时过滤当前目录。

![FileTabs 界面演示](https://raw.githubusercontent.com/GEEKCX/FileTabs/master/docs/screenshots/demo.gif)

![FileTabs 主界面](https://raw.githubusercontent.com/GEEKCX/FileTabs/master/docs/screenshots/01-main.png)

![FileTabs 双栏视图](https://raw.githubusercontent.com/GEEKCX/FileTabs/master/docs/screenshots/02-dual-pane.png)

**下载与源码（开源免费，无广告无联网，配置全在本地）：**
- GitHub：https://github.com/GEEKCX/FileTabs
- v1.6.4 下载：https://github.com/GEEKCX/FileTabs/releases/tag/v1.6.4（提供免 UAC 安装版 + 单文件便携版，卸载自动还原原生 Explorer 关联）

个人项目没买代码签名，首次打开若弹出 SmartScreen 点「更多信息 → 仍要运行」即可，Release 附带 SHA-256 校验，源码可直接自编。用着有 Bug 直接回帖或提 Issue。

---

## 小红书大字报版

Win11 虽然自带了标签页，但还是没有 Chrome 那种**顶部书签栏**，关窗标签也没了。
试了一圈第三方文件管理器，基本都是自绘列表，右键菜单卡、网盘图标乱。

Clover 停更、360 文件夹不顺手，干脆自己手搓了一个开源免费工具 **FileTabs（v1.6.4）**：
- 直接套 Windows 原生文件列表，右键菜单和缩略图完全不变
- 顶部常驻书签栏，常用文件夹和单个文件直接拖上去
- 退出自动恢复标签 + 双栏并排 + Everything 分类秒搜（没装 Everything 也能本地搜）
- 免管理员安装 / 单文件便携版，无广告不联网，卸载自动还原系统设置

GitHub 搜 `GEEKCX/FileTabs` 直接下，Clover 老用户可以试试看。

![FileTabs 界面演示](https://raw.githubusercontent.com/GEEKCX/FileTabs/master/docs/screenshots/demo.gif)

![FileTabs 双栏视图](https://raw.githubusercontent.com/GEEKCX/FileTabs/master/docs/screenshots/02-dual-pane.png)
