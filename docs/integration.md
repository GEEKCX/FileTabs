# FileTabs 外部工具集成协议（v1）

FileTabs 提供一个面向外部工具（PowerShell、AutoHotkey、脚本、小工具）的
**只读 + 导航** 协议。它可以让外部工具查询窗口状态、打开目录、刷新视图，
但**不提供删除、移动、重命名、粘贴等任何文件系统写操作**：协议层没有这些
命令，`run` 也只接受三个白名单动作。

- 实现：`IntegrationApi.cs`（协议、解析、响应、CLI），`InstanceMessage.cs`
  （单实例管道前缀），`MainWindow.WndProcHook`（WM_COPYDATA），
  `McpStdioServer.cs`（MCP stdio 转发，见第 4 节）。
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

## 4. MCP（Model Context Protocol）集成

`FileTabs.exe --mcp-stdio` 把同一套只读 + 导航能力包装成本机 MCP stdio 服务，
供 Claude Desktop、Claude Code 等 MCP 客户端直接调用。传输为 NDJSON 的
JSON-RPC 2.0（每行一条消息，UTF-8 无 BOM），不监听任何网络端口。

### 4.1 启用

MCP 服务默认**关闭**。每次工具调用（`tools/call`）都会重新读取 `settings.json`
里的开关，切换后无需重启 MCP 客户端：

1. 打开 FileTabs **设置 → 系统集成 → AI 与 MCP 集成**；
2. 开启「允许外部 AI 应用通过 MCP 连接（只读 + 导航）」并点击「确定」；
3. 需要手动写配置时，点击同区域的「复制配置」，复制包含当前可执行文件路径
   （`Environment.ProcessPath`）的 `mcpServers` 配置片段。

未开启时，所有 `tools/call` 都会返回 `isError: true` 并提示到设置页开启。

### 4.2 客户端配置

Claude Desktop（`%APPDATA%\Claude\claude_desktop_config.json`）或 Claude Code
（项目根目录 `.mcp.json`）使用相同的 `mcpServers` 结构：

```json
{
  "mcpServers": {
    "filetabs": {
      "command": "C:\\Users\\you\\AppData\\Local\\Programs\\FileTabs\\FileTabs.exe",
      "args": ["--mcp-stdio"]
    }
  }
}
```

Claude Code 也可以用命令行注册：

```powershell
claude mcp add filetabs -- "C:\Users\you\AppData\Local\Programs\FileTabs\FileTabs.exe" --mcp-stdio
```

> 安装版默认位于 `%LOCALAPPDATA%\Programs\FileTabs\FileTabs.exe`，便携版指向你
> 存放便携 exe 的位置；设置页「复制配置」会自动填入当前进程的实际路径。

### 4.3 工具

| 工具 | 参数 | 作用 |
|---|---|---|
| `get_state` | 无 | 返回当前标签、激活项、工作区、最近访问、双栏与搜索快照。主实例运行时经单实例管道获取实时状态并标注 `running: true`；未运行时返回本地持久化快照并标注 `running: false`。只读。 |
| `list_commands` | 无 | 列出 `run_command` 可用的白名单命令（`refresh` / `new-tab` / `quick-look`）。只读。 |
| `open_path` | `path: string`（必填） | 在运行中的 FileTabs 新标签打开已存在的目录，或切换到已打开该目录的标签。目录不存在或 FileTabs 未运行时返回 `isError: true`。纯导航。 |
| `run_command` | `id: string`（必填，`refresh` / `new-tab` / `quick-look`） | 执行白名单内的只读 / 导航命令。非白名单 id（如 `delete`）或 FileTabs 未运行时返回 `isError: true`。 |

支持的标准 MCP 方法：`initialize`（回显客户端 `protocolVersion`，缺省
`2024-11-05`）、`notifications/initialized`（以及所有 `notifications/*`，静默消费
不返回响应）、`ping`、`tools/list`、`tools/call`。stdin 遇到 EOF 时进程以退出码
`0` 正常结束；stdout 只输出 JSON-RPC 响应，诊断信息写入 `app.log` 或 stderr。

### 4.4 安全边界

- **只读 + 导航**：MCP 工具不提供创建、删除、移动、重命名、粘贴等任何文件系统
  写操作，也不修改系统设置；可触发的命令仅限 `IntegrationApi.Commands` 白名单。
- **默认关闭、实时生效**：开关保存在 `settings.json` 的 `EnableMcpServer`，默认
  `false`，旧版 settings.json 缺该字段时同样按 `false` 处理；每次 `tools/call`
  都重新读取，关闭后立即拦截所有工具调用。
- **本机 stdio**：只服务启动它的父进程，不监听网络；stdout 仅输出 JSON-RPC
  （UTF-8 无 BOM），不会被日志或控制台信息污染。
- **输入校验**：`open_path` 只接受已存在的目录；`run_command` 只接受白名单 Id，
  其余一律返回错误且不转发给主实例。
