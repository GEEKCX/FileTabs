# FileTabs

**The Chrome of file management** — the real Windows Explorer shell view, with tabs, workspaces, a command palette, and full-disk search layered on top.
Windows 10/11 x64 · [简体中文](./README.md)

> File lists, context menus, thumbnails, and preview panes all come from Windows itself. Nothing is redrawn from scratch.
> Everything you like about Chrome's workflow works here — the only difference is that the objects are local files.

## Screenshot

![FileTabs main window: tabs, bookmarks bar, and native file list](./docs/screenshots/01-main.png)

*All files and folders in the screenshot are simulated. No real user data is shown.*

## Highlights

- **Native shell view** — no custom-drawn file list. System context menus, file associations, thumbnails, drag-and-drop semantics, and preview panes are preserved 100%. This is the fundamental difference from tools that reimplement a file manager from scratch.
- **Chrome-style workflow** — pin, drag-reorder, and close-other/right tabs; `Ctrl+Shift+T` restores an accidentally closed tab; named workspaces switch whole tab sets in one keystroke; `Ctrl+Shift+P` opens the command palette.
- **Everything-powered search** — `Ctrl+F` focuses search with a 2-second timeout guard; filter by file type (documents / images / video / audio / archives / folders) and scope (This PC / current folder / drive); results can open their containing folder or copy the full path. Other features work fine without Everything installed.

## Features

**Browsing & navigation**
- Multiple tabs plus dual panes; each tab keeps its own view state, scroll position, and history
- Breadcrumb navigation + `Ctrl+L` address editing; per-folder view memory restores details/list/icon layouts
- Bookmarks bar: drag in any file or folder, click to open, with open-in-new-tab and rename actions
- Session restore: tabs come back exactly as you left them; crashes save the session synchronously with a recovery prompt

**Productivity tools** (6 built-in extensions, all off by default — enable only what you need)
- Folder templates: batch-generate directory trees with `{name}` / `{index}` / `{date}` variables
- Batch rename: template-based renaming with a preview that checks duplicates, illegal characters, and target conflicts
- Folder inventory: export the current directory to CSV, Markdown, or JSON
- Folder cleanup: scan for empty folders, the largest N files, and long-untouched files; deletions go to the Recycle Bin
- QuickLook: `Ctrl+Q` overlay preview for images and text; cloud placeholder files are never accidentally downloaded
- DropPoint: `Shift+CapsLock` summons a temporary tray point for cross-window drag-and-drop (e.g. into WeChat or a browser upload)

**And more**
- Command palette, fast recycle bin, synchronized dual panes, read-only integration API, light/dark/system themes, single-instance behavior with a system-tray icon

## Keyboard shortcuts

| Key | Action |
|---|---|
| `Ctrl+T` / `Ctrl+W` | New / close tab |
| `Ctrl+Shift+T` | Reopen recently closed tab |
| `Ctrl+Left` / `Ctrl+Right` | Previous / next tab |
| `Alt+Left` / `Alt+Right` | Back / forward in current tab |
| `Ctrl+F` / `Ctrl+L` | Global search / edit address bar |
| `Ctrl+S` / `Ctrl+O` | Save / switch workspace |
| `Ctrl+Shift+P` | Command palette |
| `Ctrl+Shift+C` / `Ctrl+Shift+M` | Copy / move selection to the other pane (dual pane) |
| `Ctrl+Q` | Quick Look preview |

Every shortcut is rebindable under **Settings → Shortcuts**. See the [detailed doc](./docs/README-detailed.md#快捷键) for the full table (Chinese).

## Download

Grab a build from [Releases](https://github.com/GEEKCX/FileTabs/releases):

- **Installer (recommended):** `FileTabs-x.y.z-setup.exe` — per-user install, no UAC prompt, and uninstall restores the native Explorer folder-open association.
- **Portable:** `FileTabs-x.y.z-win-x64.exe` — a single self-contained executable with the .NET runtime included; no install needed.

## Data & safety

App data lives in `%APPDATA%\FileTabs` (open it from **Settings → Data & Recovery → Open data directory**). Every save keeps a `.bak` of the previous version; if the main file is corrupted, FileTabs falls back to the backup and preserves the bad file as `.bad`. The integration API is **read-only + navigation** — no delete, move, or rename commands. See the [detailed doc](./docs/README-detailed.md#数据与恢复) (Chinese).

## Documentation

- [Positioning and roadmap](./docs/chrome-style-positioning-and-roadmap.md)
- [Address bar study](./docs/arke-addressbar-study.md)
- [Extensions switch center PRD](./docs/extensions-switch-center-prd.md)
- [Integration API protocol](./docs/integration.md)
- [Full features, build, benchmarks, credits](./docs/README-detailed.md) (Chinese)

## Tech stack

C# / .NET 10 · WPF + WinForms (hosts `ExplorerBrowser`) · Windows API Code Pack · WPF-UI · Everything SDK · MIT license

Build instructions and benchmarks are in the [detailed doc](./docs/README-detailed.md#构建) (Chinese).
