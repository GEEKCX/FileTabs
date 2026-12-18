<div align="center">
  <picture>
    <source media="(prefers-color-scheme: dark)" srcset="./icon/FileTabs-banner-dark.svg" />
    <source media="(prefers-color-scheme: light)" srcset="./icon/FileTabs-banner-light.svg" />
    <img alt="FileTabs — Native Multi-Tab File Manager for Windows" src="./icon/FileTabs-banner-light.svg" width="520" />
  </picture>

  <p><strong>Chrome-style multi-tab workflow layered directly on top of the real Windows Explorer</strong></p>

  <p>
    <a href="https://github.com/GEEKCX/FileTabs/releases/latest"><img alt="Release" src="https://img.shields.io/github/v/release/GEEKCX/FileTabs?style=flat-square&color=0078D4" /></a>
    <img alt="Platform" src="https://img.shields.io/badge/Windows-10%20%2F%2011%20x64-0078D4?style=flat-square" />
    <img alt="Runtime" src="https://img.shields.io/badge/.NET-10-512BD4?style=flat-square" />
    <a href="./LICENSE"><img alt="License" src="https://img.shields.io/github/license/GEEKCX/FileTabs?style=flat-square" /></a>
  </p>

  <p>
    <a href="./README.md">简体中文</a> · <strong>English</strong> · <a href="https://github.com/GEEKCX/FileTabs/releases/latest">Downloads (v1.6.9)</a> · <a href="./CHANGELOG.md">Changelog</a>
  </p>
</div>

---

FileTabs is a native multi-tab file manager for Windows 10/11. Instead of re-implementing a custom file list from scratch, it hosts the real Windows `IExplorerBrowser` shell view and adds **tabs, a bookmarks bar, dual panes, a unified omnibox, named workspaces, a command palette, fast search, and crash-safe session restore** on top.

File lists, system and third-party context menus (Git, 7-Zip, cloud drives, etc.), thumbnails, preview panes, drag-and-drop semantics, and OneDrive placeholder states all come directly from Windows itself — bringing browser-grade tab, bookmark, and keyboard ergonomics to native local files.

![FileTabs preview: tabs, top bookmarks bar, dual panes, and native Explorer view](./docs/screenshots/demo.gif)

*All files and folders shown in the preview and screenshots are simulated mock data.*

<details>
<summary>View full-resolution screenshots (Main window / Dual panes)</summary>

#### Main Window: Tabs, Bookmarks Bar & Native Shell View
![FileTabs main window: tabs, bookmarks bar, and native file list](./docs/screenshots/01-main.png)

#### Dual Panes & Extensions Toolbar
![FileTabs dual-pane view with bookmarks bar and enabled extensions](./docs/screenshots/02-dual-pane.png)

</details>

## Why FileTabs

Windows 11 Explorer now includes basic tabs, yet still lacks **a browser-style bookmarks bar, session restore, dual panes, named workspaces, a command palette, and fast search**. Meanwhile, most third-party managers redraw the file list from scratch, trading away shell extensions, context-menu speed, or thumbnail fidelity. FileTabs combines the best of both — keeping the real Windows Explorer view intact while adding the workflow Win11 tabs still miss:

| Area | Windows Explorer | Custom-drawn managers | FileTabs |
|---|---|---|---|
| **File list & shell extensions** | 100% native | Re-implemented; often slower or incomplete | **Real `IExplorerBrowser` view, zero fidelity loss** |
| **Bookmarks bar & dual panes** | Sidebar Quick Access only; no dual panes | Mostly sidebar favorites | **Browser-style top bookmarks bar (files & folders) + synced dual panes** |
| **Tabs & session restore** | Basic Win11 tabs; lost on close, no pin/reopen | Varies | **Pin, drag-reorder, `Ctrl+Shift+T` reopen & crash-safe session restore** |
| **Workspaces & keyboard flow** | None | Varies | **Named workspaces + unified omnibox + `Ctrl+Shift+P` palette + rebindable shortcuts** |
| **Search & filtering** | Slow system search | Varies | **Everything instant index + local fallback search** |
| **Install & privileges** | Built-in | Some require UAC | **Per-user no-UAC installer or portable single-file EXE** |

## Key Features

### Browser-Style Tabs & Dual Panes
- **Full tab workflow**: Pin, drag-reorder, duplicate, close others / to the right, and reopen closed tabs with `Ctrl+Shift+T`. Each tab remembers its own view state, scroll position, and navigation history.
- **Dual panes & sync**: Toggle side-by-side browsing in one click, enable optional synchronized navigation, and copy or move selections across panes with `Ctrl+Shift+C` / `Ctrl+Shift+M`.
- **Per-folder view memory**: Automatically remembers Details / List / Icon choices per directory while leaving unvisited folders to Windows defaults.
- **Bookmarks bar & session restore**: Drag any file or folder onto the bookmarks bar for one-click access. Tabs restore cleanly on relaunch, and crashes flush the session synchronously with a recovery dialog.

### Unified Omnibox & Dual-Engine Search
- **One bar, three intents (`Ctrl+L`)**: Type a path (drive paths, UNC, environment variables, or `shell:` namespaces) to navigate; prefix with `>` to filter and run commands; type plain keywords to search immediately.
- **Everything integration + offline fallback (`Ctrl+F`)**: Uses [Everything](https://www.voidtools.com/) for millisecond full-disk search with a 2-second timeout guard and file-type/scope filters. **When Everything isn't installed, FileTabs automatically falls back to asynchronous local directory search** — no external dependency required.

### Extensions Switch Center (All Off by Default)
Open the **Extensions** menu in the top-right toolbar to toggle 7 built-in productivity tools. They run as lightweight non-modal utility windows with zero third-party DLL loading:

- **Folder Templates**: Batch-generate directory trees using `{name}`, `{index}`, `{date}`, and `{month}` placeholders.
- **Batch Rename**: Template-based renaming with live preview, conflict/illegal-character checks, and one-step undo.
- **Folder Inventory**: Export the current directory (optionally recursive) to CSV, Markdown, or JSON in the background.
- **Folder Cleanup**: Scan for empty folders, the largest N files, and stale files; all deletions go safely to the Recycle Bin.
- **NekoDrop Send**: Clicking the extension launches your local [NekoDrop](https://github.com/zheznanohana/nekodrop); selected files or folders are handed over via `nekodrop.exe --send`, while with no selection it opens the NekoDrop main window directly. Transfers use AirDrop, Quick Share, Xiaomi / OPPO / Huawei Share, or LocalSend. NekoDrop must be installed separately; a download link is offered when it isn't found.
- **QuickLook (`Ctrl+Q`)**: Instant overlay preview for images and text files, with OneDrive cloud-placeholder guards so online-only files are never accidentally downloaded.
- **DropPoint (`Shift+CapsLock`)**: Summon a temporary drag-and-drop shelf on the active monitor to stage files across apps (browsers, chat clients, etc.).

### Performance, Theme & Polish
- **Consistent dark & light themes**: Light, Dark, and System modes — process-level dark mode is initialized before shell HWNDs are created so native file lists match the window frame.
- **Built for large directories**: Hot paths query `IFolderView` directly in O(1) without materializing full `ShellObject` collections; background scans run at lowered I/O priority; hiding to the system tray trims idle caches and working set after 60 seconds; bulk deletes use an accelerated Recycle Bin fast path when eligible.
- **Verified in-app updates**: Checks GitHub Releases and validates SHA-256 checksums both after download and before launching the installer.

## Keyboard Shortcuts

| Shortcut | Action |
|---|---|
| `Ctrl+T` / `Ctrl+W` | New / close current tab |
| `Ctrl+Shift+T` | Reopen recently closed tab |
| `Ctrl+Left` / `Ctrl+Right` | Switch to previous / next tab |
| `Alt+Left` / `Alt+Right` | Back / forward in current tab |
| `Ctrl+L` | Focus unified omnibox (path / `>` command / search) |
| `Ctrl+F` | Global search |
| `Ctrl+Shift+P` | Open command palette |
| `Ctrl+S` / `Ctrl+O` | Save / switch named workspace |
| `Ctrl+H` | Navigation history |
| `Ctrl+Shift+C` / `Ctrl+Shift+M` | Copy / move selection to the other pane (dual pane) |
| `Ctrl+Q` | QuickLook preview (when enabled) |
| `Shift+CapsLock` | Summon DropPoint shelf (when enabled) |
| `Ctrl+R` / `F5` | Native refresh on the focused pane |

Every window shortcut can be rebound under **Settings → Shortcuts** and takes effect immediately.

## Download & Install

Download the latest release for Windows 10/11 x64 from [GitHub Releases (v1.6.9)](https://github.com/GEEKCX/FileTabs/releases/latest):

- **Installer (recommended):** [`FileTabs-1.6.9-setup.exe`](https://github.com/GEEKCX/FileTabs/releases/download/v1.6.9/FileTabs-1.6.9-setup.exe)
  Bilingual (English / Simplified Chinese) per-user wizard installing to `%LOCALAPPDATA%\Programs\FileTabs` with no UAC prompt. Uses a directory ReadyToRun layout for faster cold start and restores native Explorer folder associations on uninstall.
- **Portable:** [`FileTabs-1.6.9-win-x64.exe`](https://github.com/GEEKCX/FileTabs/releases/download/v1.6.9/FileTabs-1.6.9-win-x64.exe)
  Single self-contained executable with the .NET runtime bundled — no installation required.
- **Checksums:** [`FileTabs-1.6.9-checksums.sha256`](https://github.com/GEEKCX/FileTabs/releases/download/v1.6.9/FileTabs-1.6.9-checksums.sha256)

> **Optional:** Install [Everything](https://www.voidtools.com/) for instant full-disk indexing. Without it, local recursive search and all other features still work out of the box.
>
> **Windows SmartScreen notice:** FileTabs is an independent open-source project without a paid code-signing certificate yet. On first launch, Windows Defender SmartScreen may show *"Windows protected your PC"* — click **More info → Run anyway** to proceed. Every release includes `checksums.sha256` for verification, or you can build from source directly.

## Read-Only Integration API

FileTabs exposes a local CLI / named pipe / `WM_COPYDATA` JSON protocol for PowerShell, AutoHotkey, or external automation tools. By design, the protocol is strictly **read-only + navigation** — no delete, move, or rename commands exist.

```powershell
# Inspect open tabs, workspaces, and dual-pane state
FileTabs.exe --api '{"v":1,"cmd":"state"}'

# Open a folder in a new tab (or focus it if already open)
FileTabs.exe --api '{"v":1,"cmd":"open","path":"D:\Projects"}'
```

See the [Integration API documentation](./docs/integration.md) (Chinese) for the full specification.

## Data & Safety

All local state is stored under `%APPDATA%\FileTabs` (accessible via **Settings → Data & Recovery**) with no accounts or cloud telemetry:

- **Atomic writes & `.bak` fallback**: Every save preserves the previous file as `.bak`. If a file is missing or corrupted on load, FileTabs automatically restores `.bak` and archives the damaged file as `.bad`.
- **Crash recovery**: Unhandled UI exceptions flush the current tab session before offering a one-click restart-and-recover dialog.

See [Data & Recovery details](./docs/README-detailed.md#数据与恢复) (Chinese).

## Build from Source

Requires Windows 10/11 x64 and the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0).

```powershell
# Build Debug
dotnet build FileTabs.csproj

# Run unit tests
dotnet test tests/FileTabs.Tests/FileTabs.Tests.csproj

# Publish Release (Portable / Installer)
.\publish.ps1
```

For full build instructions, Inno Setup packaging, and built-in benchmarks (`FileTabs.exe --bench`), see the [detailed documentation](./docs/README-detailed.md#构建) (Chinese).

## Documentation

- [Detailed features, build & benchmarks](./docs/README-detailed.md) (Chinese)
- [Product positioning & roadmap](./docs/chrome-style-positioning-and-roadmap.md) (Chinese)
- [Integration API protocol](./docs/integration.md) (Chinese)
- [Address bar study](./docs/arke-addressbar-study.md) (Chinese)
- [Extensions switch center PRD](./docs/extensions-switch-center-prd.md) (Chinese)
- [Changelog](./CHANGELOG.md)

## Tech Stack & License

- **Stack:** C# / .NET 10 · WPF + WinForms (`IExplorerBrowser` host) · Windows API Code Pack · [WPF-UI](https://wpfui.lepo.co/) · [Lucide](https://lucide.dev/) · [Everything SDK](https://www.voidtools.com/)
- **License:** [MIT License](./LICENSE)
