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
    <a href="https://github.com/GEEKCX/FileTabs/releases/latest"><img alt="VirusTotal" src="https://img.shields.io/badge/VirusTotal-scan%20report-394EFF?style=flat-square" /></a>
  </p>

  <p>
    <a href="./README.md">简体中文</a> · <strong>English</strong> · <a href="https://github.com/GEEKCX/FileTabs/releases/latest">Downloads (v1.7.8)</a> · <a href="./CHANGELOG.md">Changelog</a>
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
Open the **Extensions** menu in the top-right toolbar to enable 8 built-in productivity tools, launch them, and pin the ones you use to the toolbar. Each can also get its own shortcut. They run as lightweight non-modal utility windows with zero third-party DLL loading:

- **Folder Templates**: Batch-generate directory trees using `{name}`, `{index}`, `{date}`, and `{month}` placeholders.
- **Batch Rename**: Find and replace (regex supported), prefix/suffix, or pattern-based renaming with live preview, conflict checks, and one-step undo.
- **Folder Inventory**: Export the current directory (optionally recursive) to CSV, Markdown, or JSON in the background.
- **Folder Cleanup**: Find large files, stale files, and empty folders, preview them, and select across categories. Items are rechecked before deletion and go to the Recycle Bin.
- **NekoDrop Send**: Clicking the extension launches your local [NekoDrop](https://github.com/zheznanohana/nekodrop); selected files or folders are handed over via `nekodrop.exe --send`, while with no selection it opens the NekoDrop main window directly. Transfers use AirDrop, Quick Share, Xiaomi / OPPO / Huawei Share, or LocalSend. NekoDrop must be installed separately; a download link is offered when it isn't found.
- **QuickLook (`Ctrl+Q`)**: Uses the locally running QuickLook app when available (also triggered by `Space`), and otherwise falls back to a built-in overlay for images and text files. OneDrive cloud-placeholder guards keep online-only files from being accidentally downloaded.
- **DropPoint (`Shift+CapsLock`)**: Summon a temporary drag-and-drop shelf on the active monitor to stage files across apps (browsers, chat clients, etc.).
- **Fast Transfer**: Copies large batches in parallel on SSDs and speeds up bulk moves on the same drive. Progress appears in the status bar and `Ctrl+Z` undoes the transfer. Name conflicts and other edge cases fall back to the Windows engine.

### Performance, Theme & Polish
- **Consistent dark & light themes**: Light, Dark, and System modes — process-level dark mode is initialized before shell HWNDs are created so native file lists match the window frame.
- **Built for large directories**: Hot paths query `IFolderView` directly in O(1) without materializing full `ShellObject` collections; background scans run at lowered I/O priority; hiding to the system tray trims idle caches and working set after 60 seconds; bulk deletes use an accelerated Recycle Bin fast path when eligible.
- **Verified in-app updates**: Checks GitHub Releases and validates SHA-256 checksums both after download and before launching the installer.

## Keyboard Shortcuts

Tab, address bar, and bookmark shortcuts follow Chrome; file and view shortcuts follow File Explorer.

| Shortcut | Action |
|---|---|
| `Ctrl+T` / `Ctrl+W` | New / close current tab |
| `Ctrl+Shift+T` | Reopen recently closed tab |
| `Ctrl+Tab` / `Ctrl+Shift+Tab` | Next / previous tab (also `Ctrl+PgDn` / `Ctrl+PgUp` and `Ctrl+→` / `Ctrl+←`) |
| `Ctrl+1…8` / `Ctrl+9` | Go to tab 1–8 / the last tab |
| `Ctrl+Shift+PgUp` / `Ctrl+Shift+PgDn` | Move current tab left / right |
| `Ctrl+Shift+A` | Search open tabs |
| `Ctrl+Shift+K` | Duplicate current tab |
| `Ctrl+Enter` | Open selected folders in new tabs |
| `Alt+←` / `Alt+→` / `Alt+↑` | Back / forward / up one level |
| `Alt+Home` | Go home (the default new-tab location) |
| `Ctrl+L` / `Alt+D` / `F4` | Focus unified omnibox (path / `>` command / search); `Alt+Enter` opens in a new tab |
| `Ctrl+F` / `F3` / `Ctrl+E` | Global search |
| `F6` | Cycle focus between omnibox, search, and file list |
| `Ctrl+D` / `Ctrl+Shift+D` | Bookmark current folder / all tabs |
| `Ctrl+Shift+B` / `Ctrl+Shift+O` | Toggle bookmarks bar / search bookmarks |
| `Alt+B` | Toggle bookmarks panel (or double-click empty space in the file list) |
| `Ctrl+Shift+P` | Open command palette |
| `Ctrl+S` / `Ctrl+O` | Save / switch named workspace |
| `Ctrl+H` | Toggle navigation history (`Enter` opens, `Ctrl+Enter` opens in a new tab, `Shift+Delete` removes) |
| `Ctrl+=` / `Ctrl+-` / `Ctrl+0` | Larger / smaller icons / back to Details view |
| `Ctrl+Shift+1…8` | Switch view mode (same as File Explorer) |
| `Alt+P` / `Alt+Shift+P` / `Ctrl+B` | Toggle preview pane / details pane / sidebar |
| `Ctrl+Shift+S` | Toggle dual panes |
| `Ctrl+Shift+C` / `Ctrl+Shift+M` | Copy / move selection to the other pane (dual pane) |
| `Alt+Shift+C` | Copy current path |
| `Ctrl+Q` | QuickLook preview (when enabled) |
| `Space` | Preview with the local QuickLook app (when enabled and QuickLook is running) |
| `Shift+CapsLock` | Summon DropPoint shelf (when enabled) |
| `Ctrl+R` / `F5` | Native refresh on the focused pane |
| `Alt+F` / `Ctrl+,` / `F1` | Open the More menu / Settings / shortcut list |

Window shortcuts can be rebound or removed individually under **Settings → Shortcuts** and take effect immediately.

## Download & Install

Download the latest release for Windows 10/11 x64 from [GitHub Releases (v1.7.8)](https://github.com/GEEKCX/FileTabs/releases/latest):

- **Installer (recommended):** [`FileTabs-1.7.8-setup.exe`](https://github.com/GEEKCX/FileTabs/releases/download/v1.7.8/FileTabs-1.7.8-setup.exe)
  Bilingual (English / Simplified Chinese) per-user wizard installing to `%LOCALAPPDATA%\Programs\FileTabs` with no UAC prompt. Uses a directory ReadyToRun layout for faster cold start and restores native Explorer folder associations on uninstall.
- **Portable:** [`FileTabs-1.7.8-win-x64.exe`](https://github.com/GEEKCX/FileTabs/releases/download/v1.7.8/FileTabs-1.7.8-win-x64.exe)
  Single self-contained executable with the .NET runtime bundled — no installation required.
- **Checksums:** [`FileTabs-1.7.8-checksums.sha256`](https://github.com/GEEKCX/FileTabs/releases/download/v1.7.8/FileTabs-1.7.8-checksums.sha256)

> **Optional:** Install [Everything](https://www.voidtools.com/) for instant full-disk indexing. Without it, local recursive search and all other features still work out of the box.
>
> **Windows SmartScreen notice:** FileTabs is an independent open-source project without a paid code-signing certificate yet. On first launch, Windows Defender SmartScreen may show *"Windows protected your PC"* — click **More info → Run anyway** to proceed. Every release includes `checksums.sha256` for verification, or you can build from source directly.

<details>
<summary>FAQ & Troubleshooting (antivirus false positives, third-party launchers)</summary>

#### Antivirus quarantined `FileTabs.exe`, and double-clicking folders no longer works

If **open folders/drives in FileTabs on double-click** is enabled, the per-user registry redirect points at `FileTabs.exe`. Once an antivirus quarantines that file, double-clicking a folder silently does nothing. Fix it in this order:

1. **Restore `FileTabs.exe` first**: restore it from your antivirus quarantine and add an exclusion, or rerun the installer / re-extract the portable build. When the exe exists again, let FileTabs restore the registry itself (this puts back the exact pre-install state from its backup):
   ```powershell
   & "C:\path\to\FileTabs.exe" --uninstall-redirect
   ```
2. **If `FileTabs.exe` is gone**, run the PowerShell snippet below to remove the per-user (`HKCU`) registry entries FileTabs wrote. These match the actual paths in `NativeRedirect`: the `open` / `opennewwindow` commands under `Directory` and `Drive`, the Win+E `OpenNewWindow` command, the default-verb override, and the `HKCU\Software\FileTabs\NativeRedirectBackup` backup. Parent keys are removed only when they become empty, so values left by other apps are preserved:
   ```powershell
   # 1) Remove the open commands written by FileTabs (folders, drives, Win+E)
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

   # 2) Remove the default verb override (Default) = "open" under Directory\shell and Drive\shell
   foreach ($subKey in 'Software\Classes\Directory\shell', 'Software\Classes\Drive\shell') {
       $key = [Microsoft.Win32.Registry]::CurrentUser.OpenSubKey($subKey, $true)
       if ($key) {
           $key.DeleteValue('', $false)
           $key.Dispose()
       }
   }

   # 3) Delete the registry backup saved by FileTabs
   Remove-Item -LiteralPath 'HKCU:\Software\FileTabs\NativeRedirectBackup' -Recurse -Force -ErrorAction SilentlyContinue

   # 4) Trim parent keys only if they became empty (other apps' values are kept)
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

   # 5) Notify Explorer to reload folder associations immediately
   Add-Type -Namespace FileTabs -Name Shell -MemberDefinition '[DllImport("shell32.dll")] public static extern void SHChangeNotify(uint wEventId, uint uFlags, IntPtr dwItem1, IntPtr dwItem2);'
   [FileTabs.Shell]::SHChangeNotify(0x08000000, 0x0000, [IntPtr]::Zero, [IntPtr]::Zero)
   ```
   Afterwards double-clicking folders opens them with Windows Explorer again. Reinstalling FileTabs lets you turn the redirect back on under **Settings → 系统集成**.

#### How do Listary / Quicker / ALTRun / Everything work with FileTabs?

| Invocation path | Typical source | Behavior | Settings |
|---|---|---|---|
| System default "open folder" action | Folder results opened from Listary / Everything, Quicker "Open path", ALTRun default items — anything using the shell default verb | With the registry redirect enabled, opens `--shell-open` in a new FileTabs tab (or focuses an existing tab for that folder); otherwise opens Explorer | Enable **Settings → 系统集成 → 双击文件夹 / 驱动器时用 FileTabs 打开** (recommended); no launcher change needed |
| Call `FileTabs.exe` directly with a folder path | Point the launcher program at `FileTabs.exe` with `"{query}"` / the folder path, e.g. `FileTabs.exe "D:\Projects"` | FileTabs opens a new tab itself (or forwards to the running instance); independent of folder associations | No registry redirect required — just point the launcher at `FileTabs.exe` with the folder argument; scripts / AI tools can also use `FileTabs.exe --api '{"v":1,"cmd":"open","path":"D:\\Projects"}'` |
| Explicitly call `explorer.exe` (including `/select,`) | Launcher actions hard-code `explorer.exe "..."`, or apps call `SHOpenFolderAndSelectItems` to reveal a folder | Bypasses the folder default verb and hands the request to Explorer; with window capture enabled, the new Explorer window is absorbed into FileTabs | For consistent FileTabs behavior, prefer pointing the launcher at `FileTabs.exe`; or enable **Settings → 系统集成 → 接管新打开的文件资源管理器窗口** (hold `Ctrl+Shift` when opening to bypass temporarily) |

> Only the second row works identically in every launcher; the first relies on the system "open folder" default verb, and the third relies on the "take over newly opened Explorer windows" switch.

</details>

## Read-Only Integration API

FileTabs exposes a local CLI / named pipe / `WM_COPYDATA` JSON protocol for PowerShell, AutoHotkey, or external automation tools. By design, the protocol is strictly **read-only + navigation** — no delete, move, or rename commands exist.

```powershell
# Inspect open tabs, workspaces, and dual-pane state
FileTabs.exe --api '{"v":1,"cmd":"state"}'

# Open a folder in a new tab (or focus it if already open)
FileTabs.exe --api '{"v":1,"cmd":"open","path":"D:\Projects"}'
```

See the [Integration API documentation](./docs/integration.md) (Chinese) for the full specification.

### MCP (Model Context Protocol, read-only + navigation)

FileTabs also ships an optional read-only MCP stdio server, **off by default**. Enable it under **Settings → 系统集成 (System Integration) → AI 与 MCP 集成 (AI & MCP Integration)**, then launch it from Claude Desktop, Claude Code, or another MCP client as `FileTabs.exe --mcp-stdio`. It exposes four read-only / navigation tools — `get_state`, `list_commands`, `open_path`, and `run_command` — with no file write, delete, move, or rename capability. The setting is re-read on every tool call. See the [Integration API documentation](./docs/integration.md) (Chinese) for client config examples and tool details.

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
