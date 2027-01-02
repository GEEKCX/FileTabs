<div align="center">
  <picture>
    <source media="(prefers-color-scheme: dark)" srcset="./icon/FileTabs-banner-dark.svg" />
    <source media="(prefers-color-scheme: light)" srcset="./icon/FileTabs-banner-light.svg" />
    <img alt="FileTabs — Native Multi-Tab File Manager for Windows" src="./icon/FileTabs-banner-light.svg" width="520" />
  </picture>

  <p><strong>Browse your files like a web browser, with the real Windows Explorer inside</strong></p>

  <p>
    <a href="https://github.com/GEEKCX/FileTabs/releases/latest"><img alt="Release" src="https://img.shields.io/github/v/release/GEEKCX/FileTabs?style=flat-square&color=0078D4" /></a>
    <img alt="Platform" src="https://img.shields.io/badge/Windows-10%20%2F%2011%20x64-0078D4?style=flat-square" />
    <img alt="Runtime" src="https://img.shields.io/badge/.NET-10-512BD4?style=flat-square" />
    <a href="./LICENSE"><img alt="License" src="https://img.shields.io/github/license/GEEKCX/FileTabs?style=flat-square" /></a>
    <a href="https://github.com/GEEKCX/FileTabs/releases/latest"><img alt="VirusTotal" src="https://img.shields.io/badge/VirusTotal-scan%20report-394EFF?style=flat-square" /></a>
  </p>

  <p>
    <a href="./README.md">简体中文</a> · <strong>English</strong> · <a href="https://github.com/GEEKCX/FileTabs/releases/latest">Download (v1.8.1)</a> · <a href="#getting-started">Getting started</a> · <a href="#faq">FAQ</a> · <a href="./CHANGELOG.md">Changelog</a>
  </p>
</div>

FileTabs is a multi-tab file manager for Windows 10/11. The file list is the built-in Windows Explorer view (`IExplorerBrowser`), so context menus, thumbnails, the preview pane, drag and drop, and OneDrive status all behave exactly as they do in Windows. Around it, FileTabs adds browser-style tabs, bookmarks, history, and shortcuts, plus dual panes, workspaces, a command palette, and a set of optional tools.

> The app interface is currently in Simplified Chinese. Menu and setting names below include the original label so you can find them.

![FileTabs demo: tabs, batch rename, bookmarks panel, history, dual panes, and free layout](./docs/screenshots/demo.gif)

*All files shown in the demo and screenshots are sample data.*

<details>
<summary>View screenshots</summary>

![FileTabs main window with tabs, bookmarks bar, and the native file list](./docs/screenshots/01-main.png)

![FileTabs dual-pane view in the dark theme, showing two folders side by side](./docs/screenshots/02-dual-pane.png)

</details>

## Why FileTabs

- **The genuine file list.** Context menu entries from Git, 7-Zip, cloud drives, and other apps keep working, and file operations behave the way you expect.
- **Works like Chrome.** `Ctrl+T` opens a tab, `Ctrl+Shift+T` brings one back, `Ctrl+D` adds a bookmark, `Ctrl+H` shows history, and `Ctrl+1…9` jumps to a tab.
- **Fewer clicks to get anywhere.** A bookmarks bar, a bookmarks panel on double-click, searchable history, and a command palette cut down on digging through folders.
- **Picks up where you left off.** Tabs come back after you quit or after a crash. Save a set of tabs as a workspace and switch to it any time.
- **Simple until you need more.** Fast Transfer is on by default. The other extensions, including batch rename and folder cleanup, stay off until you turn them on.
- **Free, open source, no admin rights.** No account, data stays on your PC, and uninstalling restores the default way Windows opens folders.

<details>
<summary>Comparison with File Explorer and custom-drawn file managers</summary>

| | File Explorer | Custom-drawn managers | FileTabs |
|---|---|---|---|
| File list and context menus | Native | Reimplemented, compatibility varies | Native |
| Tabs | Basic tabs on Windows 11 | Most have them | Pin, reopen, search, session restore |
| Bookmarks bar | No | Rare | Files and folders |
| Dual panes | No | Some | Yes, with optional synced browsing |
| Workspaces and command palette | No | Some | Yes |
| Search | Windows index | Varies | Everything, or local search without it |
| Install rights | Built in | Some need admin | Per-user install or portable |

</details>

## Download and install

Get the latest release (v1.8.1) for Windows 10/11 x64 from [GitHub Releases](https://github.com/GEEKCX/FileTabs/releases/latest).

| Package | Download | Notes |
|---|---|---|
| **Installer (recommended)** | [`FileTabs-1.8.1-setup.exe`](https://github.com/GEEKCX/FileTabs/releases/download/v1.8.1/FileTabs-1.8.1-setup.exe) | Per-user install with no UAC prompt and faster startup. Uninstalling restores folder associations |
| Portable | [`FileTabs-1.8.1-win-x64.exe`](https://github.com/GEEKCX/FileTabs/releases/download/v1.8.1/FileTabs-1.8.1-win-x64.exe) | A single self-contained exe. Download and run |
| Checksums | [`FileTabs-1.8.1-checksums.sha256`](https://github.com/GEEKCX/FileTabs/releases/download/v1.8.1/FileTabs-1.8.1-checksums.sha256) | SHA-256 hashes for verifying downloads |

If Windows shows *"Windows protected your PC"* on first launch, click **More info → Run anyway**. The project doesn't have a paid code-signing certificate yet. Later updates are available under **Settings → About (关于)** and are checked against their SHA-256 hash before installing.

## Getting started

1. **Open a few tabs.** Select a folder and press `Ctrl+Enter`, or press `Ctrl+T` for a new tab.
2. **Bookmark the folders you use.** Press `Ctrl+D` or drag a folder onto the bookmarks bar. Double-click empty space in the file list to jump there from the bookmarks panel.
3. **Search when you can't find something.** `Ctrl+Shift+P` opens the command palette and `F1` lists every shortcut.
4. **Make it your everyday file manager.** Turn on opening folders and drives in FileTabs (**双击文件夹 / 驱动器时用 FileTabs 打开**) under **Settings → System integration (系统集成)**.
5. **Add extensions as needed.** Click the Extensions (扩展) button on the right side of the toolbar.

These companion apps are optional:

| App | What it adds | Without it |
|---|---|---|
| [Everything](https://www.voidtools.com/) | Instant search across all drives | Search within local folders |
| [QuickLook](https://github.com/QL-Win/QuickLook) | `Space` previews many more formats | Built-in preview for images and text |
| [NekoDrop](https://github.com/zheznanohana/nekodrop) | Send files to phones and other devices | The NekoDrop extension offers a download link |

## Features

### Tabs and workspaces

- Drag to reorder, pin, and duplicate tabs. Middle-click closes a tab and `Ctrl+Shift+T` reopens it. `Ctrl+Shift+A` searches open tabs.
- Drop files on a tab to move them into that folder, or hold `Ctrl` to copy.
- Each folder remembers its own view mode.
- Tabs are restored on the next launch. Locations that are temporarily unavailable are kept and retried next time.
- `Ctrl+S` saves the current tabs as a workspace and `Ctrl+O` switches between workspaces.

### Bookmarks

- **Bookmarks bar.** Drag in a file or folder. Middle-click or `Ctrl`+click opens it in a new tab, and right-click renames or removes it. `Ctrl+Shift+D` bookmarks every open tab.
- **Bookmarks panel.** Double-click empty space in the file list or press `Alt+B`. It shows bookmarks, recent folders, and common places. Click the star to bookmark the current folder, or press `1…9` to open a bookmark directly.
- Double-clicking empty space can instead go up one level or do nothing. Change it under **Settings → Tabs & browsing (标签页与浏览)**.

### History

Press `Ctrl+H` and then `Enter` to return to the previous folder.

- Entries are grouped into today, yesterday, this week, and earlier, with recently closed tabs on top.
- Type to filter. Separate multiple keywords with spaces.
- `Enter` opens in the current pane, or switches to the tab that already has that folder. `Ctrl+Enter` or middle-click opens a new tab.
- Bookmark an entry, open it in the other pane, or copy its path.
- Remove single entries or clear the last hour, today, or everything, with undo. Missing local folders are marked and can be cleared in one click.

### Address bar, search, and command palette

- **Address bar** (`Ctrl+L`). Type a path to go there, including UNC paths, environment variables, and `shell:` locations. `Alt+Enter` opens it in a new tab. Start with `>` to run a command, or type plain keywords to search. Suggestions put frequently visited folders first.
- **Search** (`Ctrl+F`). Searches every drive when Everything is running, otherwise searches local folders in the background. Filter results by file type and scope.
- **Command palette** (`Ctrl+Shift+P`). Find commands, extensions, workspaces, tabs, bookmarks, and recent folders in one box.

### Dual panes

`Ctrl+Shift+S` shows two folders side by side. `Ctrl+Shift+C` and `Ctrl+Shift+M` copy or move the selection to the other pane. Turn on sync to navigate both panes together.

### Appearance and custom layout

- Light, dark, and follow-system themes. The file list follows along.
- Right-click the address bar, bookmarks bar, or toolbar and choose **Custom layout (自由布局)**. Drag those three bars up or down, and drag extension icons beside the address box, to the right end of the bookmarks bar, or anywhere on the toolbar. Click **Done (完成)** or press `Esc` to finish, or **Reset (恢复默认)** to start over.

### Working with Windows

These options live under **Settings → System integration (系统集成)** and **Settings → Startup (启动)** and are off by default:

- Open folders and drives in FileTabs on double-click or `Win+E`.
- Pull File Explorer windows opened by other apps into FileTabs. Hold `Ctrl+Shift` to skip this once.
- Start with Windows and keep running in the system tray when the window is closed.

## Extensions

Fast Transfer is on by default. The other seven built-in extensions are off. Turn them on or off from the Extensions menu on the toolbar or under **Settings → Extensions (扩展)**.

- Click a row in the Extensions menu to open it. The pin decides whether it appears on the toolbar.
- Every extension can have its own shortcut and is available from the command palette.
- Tool windows stay open alongside the main window and can switch to its current folder or selection in one click. `Ctrl+Enter` runs the action and `Esc` closes the window.

| Extension | What it does |
|---|---|
| **Batch Rename (批量重命名)** | Find and replace with regex, add a prefix or suffix, or rename by pattern. Changes preview live, conflicts can be skipped, and the result can be undone. Also opens when you select several files and click Rename on the toolbar |
| **Fast Transfer (快速传输)** | On by default. Speeds up larger copy and move batches on internal fixed disks, including hard drives and moves across drives. Progress shows in the status bar, with pause, cancel, and undo |
| **QuickLook (QuickLook 快速预览)** | `Ctrl+Q` previews the selected file. Uses the QuickLook app when it's running, which also enables `Space`, and otherwise the built-in preview. Never triggers downloads of cloud-only files |
| **Folder Cleanup (目录清理)** | Finds large files, stale files, and empty folders. Preview, locate, and select across categories. Items are rechecked and sent to the Recycle Bin |
| **Folder Templates (目录模板)** | Save folder structures as templates and generate them in bulk with the `{名称}` (name), `{序号}` (number), `{日期}` (date), and `{月份}` (month) placeholders |
| **Folder Inventory (目录清单)** | Export folder contents to CSV, Markdown, or JSON |
| **DropPoint (DropPoint 拖放中转)** | Press `Shift+CapsLock` in any app to open a temporary shelf. Park files there, then drag them into a chat or an upload box |
| **NekoDrop (NekoDrop 互传)** | Hands the selection to NekoDrop for sending over AirDrop, Quick Share, phone sharing, or LocalSend |

<details>
<summary>When Fast Transfer kicks in</summary>

Fast Transfer only takes over operations it can complete safely. Everything else goes to Windows as a whole batch, and existing files are never overwritten.

- **Covered actions:** `Ctrl+V`, the toolbar Paste button, copying or moving between panes, and dropping files on a tab. Dragging inside the file list and pasting from the context menu still use Windows.
- **Conditions:** internal fixed NTFS or ReFS disks. Fast Transfer takes over when a batch has at least 20 items, includes a folder, or totals more than 64 MB. When moving, a folder counts as one item. Hard drives use fewer threads and copy in order.
- **Handed to Windows:** name conflicts, pasting into the same folder, low disk space, links, cloud-synced or encrypted files, system folders, USB drives, and network locations. A move across drives copies and verifies first, then deletes the source files.
- **Undo:** `Ctrl+Z` undoes and `Ctrl+Y` redoes. Undoing a copy sends the copies to the Recycle Bin, and undoing a move puts files back.

</details>

## Performance

- Recently used tabs stay ready so switching back is instant. Tabs left idle for a while release their resources.
- Local search and folder size calculation run in parallel. Without Everything, later searches in the same folder reuse an in-memory index.
- Bulk deletes take a faster path to the Recycle Bin when possible.
- Idle memory is released 60 seconds after hiding to the tray.
- On slower PCs, turn on performance mode (性能优先模式) under **Settings → Performance (性能)**.

## Keyboard shortcuts

Tab, address bar, and bookmark shortcuts follow Chrome. File and view shortcuts follow File Explorer.

| Shortcut | Action |
|---|---|
| `Ctrl+T` / `Ctrl+W` | New / close tab |
| `Ctrl+Shift+T` | Reopen closed tab |
| `Ctrl+Tab` / `Ctrl+1…9` | Next tab / go to a specific tab |
| `Ctrl+Enter` | Open selected folders in new tabs |
| `Ctrl+L` | Edit the address bar |
| `Ctrl+F` | Search |
| `Ctrl+D` | Bookmark the current folder |
| `Alt+B` | Open the bookmarks panel |
| `Ctrl+H` | Open history |
| `Ctrl+Shift+P` | Open the command palette |
| `Ctrl+Shift+S` | Toggle dual panes |
| `Ctrl+S` / `Ctrl+O` | Save / switch workspace |
| `Ctrl+,` / `F1` | Open Settings / show shortcuts |

<details>
<summary>More shortcuts</summary>

| Shortcut | Action |
|---|---|
| `Ctrl+Shift+Tab` | Previous tab |
| `Ctrl+PgUp` / `Ctrl+PgDn` | Previous / next tab (also `Ctrl+←` / `Ctrl+→`) |
| `Ctrl+Shift+PgUp` / `Ctrl+Shift+PgDn` | Move tab left / right |
| `Ctrl+Shift+A` | Search open tabs |
| `Ctrl+Shift+K` | Duplicate tab |
| `Alt+←` / `Alt+→` / `Alt+↑` | Back / forward / up one level |
| `Alt+Home` | Go home (the default new-tab location) |
| `Alt+D` / `F4` | Edit the address bar |
| `F3` / `Ctrl+E` / `Ctrl+K` | Search |
| `Ctrl+R` / `F5` | Refresh |
| `F6` | Cycle focus between address bar, search, and file list |
| `Ctrl+Shift+D` | Bookmark all tabs |
| `Ctrl+Shift+B` / `Ctrl+Shift+O` | Toggle bookmarks bar / search bookmarks |
| `Ctrl+=` / `Ctrl+-` / `Ctrl+0` | Larger / smaller icons / back to Details view |
| `Ctrl+Shift+1…8` | Switch view mode |
| `Alt+P` / `Alt+Shift+P` / `Ctrl+B` | Toggle preview pane / details pane / sidebar |
| `Ctrl+Shift+C` / `Ctrl+Shift+M` | Copy / move to the other pane |
| `Alt+Shift+C` | Copy current path |
| `` Ctrl+` `` | Open the current folder in a terminal |
| `Alt+F` | Open the More menu |
| `Ctrl+Shift+W` | Close window |
| `Ctrl+Q` / `Space` | Quick preview (extension required; `Space` also needs QuickLook running) |
| `Shift+CapsLock` | Open DropPoint (extension required) |

</details>

Under **Settings → Shortcuts (快捷键)** you can change or remove individual shortcuts and assign keys to pinning tabs, pane sync, and each extension. `Ctrl+D` adds a bookmark, so use `Delete` to delete files. See the [full shortcut list](./docs/README-detailed.md#快捷键) (Chinese).

## FAQ

<details>
<summary>Fast Transfer is on, so why do I still see the Windows copy dialog?</summary>

Usually the batch has fewer than 20 items, no folder, and less than 64 MB in total, there is a name conflict, or you used drag and drop inside the file list or Paste from the context menu. Windows handles those cases. See "When Fast Transfer kicks in" above.

</details>

<details>
<summary>Why doesn't Space preview files?</summary>

Turn on the QuickLook extension and make sure the [QuickLook](https://github.com/QL-Win/QuickLook) app is running. Without it, press `Ctrl+Q` for the built-in preview.

</details>

<details>
<summary>How do I reset the layout?</summary>

Right-click empty space on the toolbar, choose **Custom layout (自由布局)**, then click **Reset (恢复默认)**.

</details>

<details>
<summary>Antivirus quarantined `FileTabs.exe`, and double-clicking folders no longer works</summary>

If **open folders/drives in FileTabs on double-click** is enabled, the per-user registry redirect points at `FileTabs.exe`. Once an antivirus quarantines that file, double-clicking a folder silently does nothing. Fix it in this order:

1. **Restore `FileTabs.exe` first**: restore it from your antivirus quarantine and add an exclusion, or rerun the installer / download the portable build again. When the exe exists again, let FileTabs restore the registry itself (this puts back the exact pre-install state from its backup):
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

</details>

<details>
<summary>How do Listary / Quicker / ALTRun / Everything work with FileTabs?</summary>

| Invocation path | Typical source | Behavior | Settings |
|---|---|---|---|
| System default "open folder" action | Folder results opened from Listary / Everything, Quicker "Open path", ALTRun default items — anything using the shell default verb | With the registry redirect enabled, opens `--shell-open` in a new FileTabs tab (or focuses an existing tab for that folder); otherwise opens Explorer | Enable **Settings → 系统集成 → 双击文件夹 / 驱动器时用 FileTabs 打开** (recommended); no launcher change needed |
| Call `FileTabs.exe` directly with a folder path | Point the launcher program at `FileTabs.exe` with `"{query}"` / the folder path, e.g. `FileTabs.exe "D:\Projects"` | FileTabs opens a new tab itself (or forwards to the running instance); independent of folder associations | No registry redirect required — just point the launcher at `FileTabs.exe` with the folder argument; scripts / AI tools can also use `FileTabs.exe --api '{"v":1,"cmd":"open","path":"D:\\Projects"}'` |
| Explicitly call `explorer.exe` (including `/select,`) | Launcher actions hard-code `explorer.exe "..."`, or apps call `SHOpenFolderAndSelectItems` to reveal a folder | Bypasses the folder default verb and hands the request to Explorer; with window capture enabled, the new Explorer window is absorbed into FileTabs | For consistent FileTabs behavior, prefer pointing the launcher at `FileTabs.exe`; or enable **Settings → 系统集成 → 接管新打开的文件资源管理器窗口** (hold `Ctrl+Shift` when opening to bypass temporarily) |

> Only the second row works identically in every launcher; the first relies on the system "open folder" default verb, and the third relies on the "take over newly opened Explorer windows" switch.

</details>

## Scripting and AI integration

PowerShell, AutoHotkey, and other tools can query FileTabs or open folders through the command line, a named pipe, or `WM_COPYDATA`. The API is limited to **queries and navigation** and cannot delete, move, or rename files.

```powershell
# Query open tabs, workspaces, and dual-pane state
FileTabs.exe --api '{"v":1,"cmd":"state"}'

# Open a folder in a new tab, or switch to it if already open
FileTabs.exe --api '{"v":1,"cmd":"open","path":"D:\\Projects"}'
```

FileTabs also includes an MCP server, off by default. Enable it and copy the config under **Settings → System integration (系统集成) → AI 与 MCP 集成**. Claude Desktop, Claude Code, and other clients then launch `FileTabs.exe --mcp-stdio` and get four tools, `get_state`, `list_commands`, `open_path`, and `run_command`, with the same limits.

See the [integration API docs](./docs/integration.md) (Chinese).

## Data and recovery

Settings, tabs, bookmarks, and history are stored in `%APPDATA%\FileTabs` and never uploaded. Open that folder from **Settings → About (关于) → 数据与更新**.

- Every save keeps the previous version as `.bak`. A damaged file is restored from that backup automatically and kept as `.bad`.
- After an unexpected error, FileTabs saves your tabs first and then offers to restart and recover.
- Quitting during a file operation asks whether to wait for it to finish.

See [data and recovery](./docs/README-detailed.md#数据与恢复) (Chinese).

## Build from source

Requires Windows 10/11 x64 and the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0).

```powershell
# Build
dotnet build FileTabs.csproj

# Run tests
dotnet test tests/FileTabs.Tests/FileTabs.Tests.csproj

# Publish the portable build; add -Target Installer for the installer layout
.\publish.ps1
```

Installer packaging and the built-in benchmark (`FileTabs.exe --bench`) are covered in the [build notes](./docs/README-detailed.md#构建) (Chinese).

## More documentation

The documents below are in Chinese.

- [Detailed features, shortcuts, and build notes](./docs/README-detailed.md)
- [Integration API and MCP](./docs/integration.md)
- [Product positioning and roadmap](./docs/chrome-style-positioning-and-roadmap.md)
- [Performance settings](./docs/low-end-pc-optimization.md)
- [Address bar design study](./docs/arke-addressbar-study.md)
- [Changelog](./CHANGELOG.md)

Found a bug or have an idea? [Open an issue](https://github.com/GEEKCX/FileTabs/issues/new).

## Tech stack and license

C# / .NET 10 · WPF + WinForms (hosting `IExplorerBrowser`) · [Windows API Code Pack](https://github.com/aybe/Windows-API-Code-Pack-1.1) · [WPF-UI](https://wpfui.lepo.co/) · [Lucide](https://lucide.dev/) · [Everything SDK](https://www.voidtools.com/)

Released under the [MIT License](./LICENSE).
