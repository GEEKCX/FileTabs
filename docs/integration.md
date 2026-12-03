# FileTabs 外部工具集成协议（v1）

FileTabs 提供一个面向外部工具（PowerShell、AutoHotkey、脚本、小工具）的
**只读 + 导航** 协议。它可以让外部工具查询窗口状态、打开目录、刷新视图，
但**不提供删除、移动、重命名、粘贴等任何文件系统写操作**：协议层没有这些
命令，`run` 也只接受三个白名单动作。

- 实现：`IntegrationApi.cs`（协议、解析、响应、CLI），`InstanceMessage.cs`
  （单实例管道前缀），`MainWindow.WndProcHook`（WM_COPYDATA）。
- 版本：`v` 必须为 `1`，其他值直接返回 `unsupported protocol version`。

## 1. 请求与响应

请求是一个 JSON 对象：

```json
{"v":1,"cmd":"state"}
```

| 字段 | 必填 | 说明 |
|---|---|---|
| `v` | 是 | 协议版本，当前只接受 `1` |
| `cmd` | 是 | `state` / `open` / `commands` / `run` |
| `path` | `open` | 要打开的目录（必须已存在） |
| `id` | `run` | 要执行的白名单命令 Id |
| `reply` | 否 | 响应写进这个文件；CLI 与 WM_COPYDATA 用它在调用方拿回结果 |

响应也是一行 JSON：

```json
{"v":1,"ok":true,"cmd":"state","state":{"activeIndex":0,"tabs":[{"path":"C:\\Windows","title":"Windows","active":true}],"workspaces":["工作区 A"],"recent":["C:\\Windows"],"secondPane":false}}
{"v":1,"ok":true,"cmd":"commands","commands":[{"id":"refresh","title":"刷新当前文件夹","description":"重新枚举焦点窗格的文件列表（只读）"}]}
{"v":1,"ok":true,"cmd":"open"}
{"v":1,"ok":false,"cmd":"run","error":"unknown or unsafe command delete"}
```

### 命令表

| `cmd` | 作用 | 文件系统 |
|---|---|---|
| `state` | 返回已开标签（路径、标题、激活项）、工作区名、最近访问、双栏状态 | 只读 |
| `commands` | 返回 `run` 可用的命令列表 | 只读 |
| `open` | 在新标签打开 `path`（已开同一目录时切到那个标签） | 只导航 |
| `run` | 执行 `id`：`refresh` / `new-tab` / `quick-look` | 只读 / 导航 |

退出码（`--api` CLI）：`0` = 有正常响应，`1` = 请求有效但没有可执行的
目标（没有运行中的实例），`2` = 请求无效。

## 2. 三种传输方式

三条通道共用同一份 JSON，任选其一：

1. **CLI**（最简单）：`FileTabs.exe --api '<json>'`，响应打印到 stdout。
   有运行中的实例时会经单实例管道转发，拿到的是**实时**窗口状态；没有实例
   时 `state` / `commands` 读取数据目录里的持久化快照，`open` / `run` 返回
   `no running instance`。
2. **单实例管道**：写入一行 `api|<json>`。响应由请求里的 `reply` 文件带回。
3. **WM_COPYDATA**：`dwData = 0x46544150`（ASCII `FTAP`），`lpData` 为
   UTF-16 的 JSON 请求（`cbData` 为字节数）；响应同样写 `reply` 文件。

### 2.1 PowerShell（CLI，推荐）

```powershell
$exe = 'D:\Programs\FileTabs\FileTabs.exe'

# 状态：标签、工作区、最近访问
& $exe --api '{"v":1,"cmd":"state"}' | ConvertFrom-Json | Select-Object -ExpandProperty state
# 打开一个目录（新标签，已打开则切换过去）
& $exe --api '{"v":1,"cmd":"open","path":"D:\Projects"}'
# 刷新焦点窗格
& $exe --api '{"v":1,"cmd":"run","id":"refresh"}'
```

需要在一台机器上用独立配置与独立实例做脚本测试时，给进程设两个环境变量：

```powershell
$env:FILETABS_DATA_DIR   = "$env:TEMP\filetabs-sandbox"
$env:FILETABS_INSTANCE_KEY = "sandbox-1"
& $exe --api '{"v":1,"cmd":"state"}' | ConvertFrom-Json
```

### 2.2 PowerShell（单实例管道）

```powershell
$reply = Join-Path $env:TEMP 'filetabs-state.json'
$json  = '{"v":1,"cmd":"state","reply":"' + ($reply -replace '\\','\\') + '"}'

$pipe = [System.IO.Pipes.NamedPipeClientStream]::new(
    '.', 'FileTabs.SingleInstance.Pipe', [System.IO.Pipes.PipeDirection]::Out)
$pipe.Connect(500)
$writer = [System.IO.StreamWriter]::new($pipe)
$writer.WriteLine('api|' + $json)
$writer.Flush()
$pipe.Dispose()

Start-Sleep -Milliseconds 200
Get-Content -LiteralPath $reply -Raw | ConvertFrom-Json
```

### 2.3 PowerShell（WM_COPYDATA）

适合不能拉起新进程的场景。先找到已运行实例的主窗口句柄：

```powershell
Add-Type -Namespace FileTabs -Name Api -MemberDefinition @'
[DllImport("user32.dll")]
public static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, ref COPYDATASTRUCT lParam);
[StructLayout(LayoutKind.Sequential)]
public struct COPYDATASTRUCT { public IntPtr dwData; public int cbData; public IntPtr lpData; }
'@

$hwnd = (Get-Process FileTabs -ErrorAction Stop | Select-Object -First 1).MainWindowHandle
if ($hwnd -eq [IntPtr]::Zero) { throw 'FileTabs 没有可见主窗口' }

$reply = Join-Path $env:TEMP 'filetabs-state.json'
$json  = '{"v":1,"cmd":"state","reply":"' + ($reply -replace '\\','\\') + '"}'
$bytes = [Text.Encoding]::Unicode.GetBytes($json)
$data  = [Runtime.InteropServices.Marshal]::AllocHGlobal($bytes.Length)
[Runtime.InteropServices.Marshal]::Copy($bytes, 0, $data, $bytes.Length)

$header = New-Object FileTabs.Api+COPYDATASTRUCT
$header.dwData = [IntPtr]0x46544150
$header.cbData = $bytes.Length
$header.lpData = $data

[void][FileTabs.Api]::SendMessage($hwnd, 0x004A, [IntPtr]::Zero, [ref]$header)
[Runtime.InteropServices.Marshal]::FreeHGlobal($data)

Start-Sleep -Milliseconds 200
Get-Content -LiteralPath $reply -Raw | ConvertFrom-Json
```

### 2.4 AutoHotkey v2

AHK 里最省事的是调用 CLI 并把 stdout 重定向到临时文件：

```ahk
#Requires AutoHotkey v2.0

state := FileTabsState()
msgbox JSON.stringify(state)

FileTabsState() {
    exe := "D:\Programs\FileTabs\FileTabs.exe"
    out := A_Temp "\filetabs-state.json"
    req := "{""v"":1,""cmd"":""state""}"
    ; cmd /c 里把双引号转义成 ''，输出重定向到临时文件
    RunWait A_ComSpec ' /c ""' exe '" --api "' StrReplace(req, '"', '""') '"" > "' out '""', , "Hide"
    text := FileRead(out)
    try FileDelete out
    return text
}
```

只打开目录、不发命令面板动作：

```ahk
FileTabsOpen(path) {
    exe := "D:\Programs\FileTabs\FileTabs.exe"
    req := "{""v"":1,""cmd"":""open"",""path"":""" StrReplace(path, "\", "\\") """}"
    RunWait A_ComSpec ' /c ""' exe '" --api "' StrReplace(req, '"', '""') '""', , "Hide"
}
```

## 3. 边界与安全

- **只读 + 导航**：协议没有删除 / 移动 / 重命名 / 粘贴命令；`run` 只接受
  `refresh`、`new-tab`、`quick-look`，它们都不写文件系统。
- **不物化文件列表**：`state` 只读标签与最近访问，不枚举
  `ExplorerBrowser.Items` / `SelectedItems`。
- **本机、同用户**：三种传输都只在本机可用（管道为 Local 命名对象），没有
  网络监听，也没有提权接口。
- **回复文件由调用方指定**：`reply` 路径由请求方给出、由 FileTabs 写入；
  只应指向自己的临时目录。`reply` 写失败只记录到 `app.log`，不影响窗口。
