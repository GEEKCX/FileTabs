using System.IO;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace FileTabs;

/// <summary>
/// MCP（Model Context Protocol）stdio 服务：<c>FileTabs.exe --mcp-stdio</c>。
/// 传输是 NDJSON 的 JSON-RPC 2.0，stdout 只允许出现协议响应（UTF-8 无 BOM），
/// 诊断信息只写 app.log / stderr。工具严格限定为只读 + 导航：查询状态、
/// 列出白名单命令、打开目录、执行白名单命令；不暴露任何文件系统写操作或
/// 系统设置修改。
/// </summary>
public static class McpStdioServer
{
    public const string DefaultProtocolVersion = "2024-11-05";

    private const string DisabledMessage =
        "MCP 服务未启用。请在 FileTabs 的「设置 → 系统集成」中开启" +
        "「允许外部 AI 应用通过 MCP 连接（只读 + 导航）」，保存后立即生效。";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = false,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private static readonly JsonSerializerOptions ConfigJsonOptions = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    /// <summary>
    /// 进程入口：从 stdin 逐行读取 JSON-RPC，把响应逐行写到 stdout。
    /// stdout 的编码必须是 UTF-8 无 BOM，否则 MCP 客户端的 JSON 解析会失败；
    /// 同时这条路径绝不能调用 EnsureConsole 或打印任何非 JSON-RPC 内容。
    /// 读到 EOF（ReadLine 返回 null）时返回 0。
    /// </summary>
    public static int Run()
    {
        try
        {
            var utf8 = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
            using var input = new StreamReader(
                Console.OpenStandardInput(), utf8, detectEncodingFromByteOrderMarks: true);
            using var output = new StreamWriter(Console.OpenStandardOutput(), utf8)
            {
                AutoFlush = true,
                NewLine = "\n",
            };

            var runtime = new McpRuntime();
            string? line;
            while ((line = input.ReadLine()) is not null)
            {
                var response = ProcessLine(line, runtime);
                if (response is not null) output.WriteLine(response);
            }
            return 0;
        }
        catch (Exception ex)
        {
            AppStorage.Log($"MCP stdio server failed: {ex}");
            try
            {
                Console.Error.WriteLine($"filetabs mcp: {ex.Message}");
            }
            catch (IOException)
            {
                // stderr 也不可用时忽略，退出码已经能表明失败。
            }
            return 1;
        }
    }

    /// <summary>处理一行输入，返回要写回 stdout 的一行 JSON；通知类消息返回 null。</summary>
    public static string? ProcessLine(string line) => ProcessLine(line, new McpRuntime());

    /// <summary>
    /// 可单元测试的处理入口：运行期依赖（实时开关、管道转发、本地快照）都可注入。
    /// </summary>
    internal static string? ProcessLine(string line, McpRuntime runtime)
    {
        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(line);
        }
        catch (JsonException)
        {
            return ErrorResponse("null", -32700, "Parse error");
        }

        using (document)
        {
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return ErrorResponse("null", -32600, "Invalid Request");
            }

            var method = root.TryGetProperty("method", out var methodElement)
                && methodElement.ValueKind == JsonValueKind.String
                ? methodElement.GetString()
                : null;

            // notifications/* 与所有没有 id 的 JSON-RPC 通知都静默消费。
            if (method is not null && method.StartsWith("notifications/", StringComparison.Ordinal))
            {
                return null;
            }
            if (!root.TryGetProperty("id", out var idElement))
            {
                return null;
            }
            var idRaw = idElement.GetRawText();

            if (method is null)
            {
                return ErrorResponse(idRaw, -32600, "Invalid Request: missing method");
            }

            var parameters = root.TryGetProperty("params", out var paramsElement)
                ? paramsElement
                : default;

            try
            {
                return method switch
                {
                    "initialize" => ResultResponse(idRaw, BuildInitializeResult(parameters)),
                    "ping" => ResultResponse(idRaw, "{}"),
                    "tools/list" => ResultResponse(idRaw, BuildToolsListResult()),
                    "tools/call" => HandleToolsCall(idRaw, parameters, runtime),
                    _ => ErrorResponse(idRaw, -32601, $"Method not found: {method}"),
                };
            }
            catch (Exception ex)
            {
                AppStorage.Log($"MCP request '{method}' failed: {ex}");
                return ErrorResponse(idRaw, -32603, "Internal error");
            }
        }
    }

    /// <summary>
    /// 生成可粘贴进 MCP 客户端配置文件的 JSON 片段（只剩这一步不依赖运行期状态）。
    /// 路径由 System.Text.Json 转义，Windows 反斜杠不会破坏 JSON。
    /// </summary>
    public static string BuildClientConfigJson(string exePath)
    {
        var config = new
        {
            mcpServers = new
            {
                filetabs = new
                {
                    command = exePath,
                    args = new[] { "--mcp-stdio" },
                },
            },
        };
        return JsonSerializer.Serialize(config, ConfigJsonOptions);
    }

    private static string BuildInitializeResult(JsonElement parameters)
    {
        // 兼容优先：回显客户端请求的协议版本，客户端未指定时用 2024-11-05。
        var protocolVersion = DefaultProtocolVersion;
        if (parameters.ValueKind == JsonValueKind.Object
            && parameters.TryGetProperty("protocolVersion", out var versionElement)
            && versionElement.ValueKind == JsonValueKind.String
            && versionElement.GetString() is { Length: > 0 } requested
            && !string.IsNullOrWhiteSpace(requested))
        {
            protocolVersion = requested;
        }

        var result = new
        {
            protocolVersion,
            capabilities = new { tools = new { } },
            serverInfo = new { name = "filetabs", version = ServerVersion() },
        };
        return JsonSerializer.Serialize(result, JsonOptions);
    }

    private static string ServerVersion()
        => typeof(McpStdioServer).Assembly.GetName().Version is { } version
            ? version.ToString(3)
            : "0.0.0";

    private static string BuildToolsListResult()
    {
        var tools = new object[]
        {
            new
            {
                name = "get_state",
                description =
                    "获取 FileTabs 当前状态快照：标签、激活项、工作区、最近访问、双栏与搜索。" +
                    "主实例运行时返回实时状态（running=true）；未运行时返回本地快照（running=false）。只读。",
                inputSchema = new
                {
                    type = "object",
                    properties = new { },
                    additionalProperties = false,
                },
            },
            new
            {
                name = "list_commands",
                description = "列出可通过 run_command 执行的只读 / 导航白名单命令。",
                inputSchema = new
                {
                    type = "object",
                    properties = new { },
                    additionalProperties = false,
                },
            },
            new
            {
                name = "open_path",
                description =
                    "在运行中的 FileTabs 新标签打开目录，或切换到已打开该目录的标签。" +
                    "纯导航，不写文件系统；目录不存在或 FileTabs 未运行时返回错误。",
                inputSchema = new
                {
                    type = "object",
                    properties = new Dictionary<string, object>
                    {
                        ["path"] = new
                        {
                            type = "string",
                            description = "要打开的已存在目录的绝对路径",
                        },
                    },
                    required = new[] { "path" },
                    additionalProperties = false,
                },
            },
            new
            {
                name = "run_command",
                description =
                    "执行白名单内的只读 / 导航命令：refresh（刷新当前焦点窗格）、" +
                    "new-tab（新建标签页）、quick-look（快速预览选中项）。",
                inputSchema = new
                {
                    type = "object",
                    properties = new Dictionary<string, object>
                    {
                        ["id"] = new
                        {
                            type = "string",
                            @enum = IntegrationApi.Commands
                                .Select(command => command.Id)
                                .ToArray(),
                            description = "白名单命令 Id",
                        },
                    },
                    required = new[] { "id" },
                    additionalProperties = false,
                },
            },
        };
        return JsonSerializer.Serialize(new { tools }, JsonOptions);
    }

    private static string HandleToolsCall(string idRaw, JsonElement parameters, McpRuntime runtime)
    {
        if (parameters.ValueKind != JsonValueKind.Object
            || !parameters.TryGetProperty("name", out var nameElement)
            || nameElement.ValueKind != JsonValueKind.String
            || string.IsNullOrWhiteSpace(nameElement.GetString()))
        {
            return ErrorResponse(idRaw, -32602, "Invalid params: missing tool name");
        }

        var name = nameElement.GetString()!;
        var arguments = parameters.TryGetProperty("arguments", out var argumentsElement)
            && argumentsElement.ValueKind == JsonValueKind.Object
            ? argumentsElement
            : default;

        // 每次 tools/call 都重新读取设置：用户在设置页切换开关后无需重启 MCP 客户端。
        if (!runtime.IsEnabled())
        {
            return ToolResult(idRaw, isError: true, DisabledMessage);
        }

        var (isError, text) = name switch
        {
            "get_state" => (false, GetState(runtime)),
            "list_commands" => (false, ListCommands()),
            "open_path" => OpenPath(arguments, runtime),
            "run_command" => RunCommand(arguments, runtime),
            _ => (true, $"未知工具：{name}。可用工具：get_state、list_commands、open_path、run_command。"),
        };
        return ToolResult(idRaw, isError, text);
    }

    private static string GetState(McpRuntime runtime)
    {
        // 主实例运行时经单实例管道拿实时状态；未运行或响应异常时退回本地快照。
        var (forwarded, response) = runtime.Forward(
            new ApiRequest(IntegrationApi.ProtocolVersion, "state", null, null, null));
        if (forwarded && response.Length > 0)
        {
            try
            {
                using var document = JsonDocument.Parse(response);
                var root = document.RootElement;
                if (root.ValueKind == JsonValueKind.Object
                    && root.TryGetProperty("ok", out var ok)
                    && ok.ValueKind == JsonValueKind.True
                    && root.TryGetProperty("state", out var state))
                {
                    return "{\"running\":true,\"state\":" + state.GetRawText() + "}";
                }
            }
            catch (JsonException)
            {
                // 回复内容异常时按未运行处理，返回本地快照。
            }
        }

        var localResponse = IntegrationApi.BuildStateResponse(runtime.LoadLocalState());
        using var local = JsonDocument.Parse(localResponse);
        var stateRaw = local.RootElement.GetProperty("state").GetRawText();
        return "{\"running\":false,\"state\":" + stateRaw + "}";
    }

    private static string ListCommands()
    {
        using var document = JsonDocument.Parse(IntegrationApi.BuildCommandsResponse());
        var commandsRaw = document.RootElement.GetProperty("commands").GetRawText();
        return "{\"commands\":" + commandsRaw + "}";
    }

    private static (bool IsError, string Text) OpenPath(JsonElement arguments, McpRuntime runtime)
    {
        if (arguments.ValueKind != JsonValueKind.Object
            || !arguments.TryGetProperty("path", out var pathElement)
            || pathElement.ValueKind != JsonValueKind.String
            || string.IsNullOrWhiteSpace(pathElement.GetString()))
        {
            return (true, "缺少必填参数 path（要打开的已存在目录路径）。");
        }

        var path = pathElement.GetString()!;
        if (!Directory.Exists(path))
        {
            return (true, $"目录不存在或无法访问：{path}");
        }

        // 与 --api open 相同：把前台权限转交给运行中的实例，窗口才能真正激活。
        runtime.AllowForeground();
        var (forwarded, response) = runtime.Forward(
            new ApiRequest(IntegrationApi.ProtocolVersion, "open", path, null, null));
        if (!forwarded || response.Length == 0)
        {
            return (true, "FileTabs 未运行，无法打开目录。请先启动 FileTabs 主窗口。");
        }
        if (TryReadForwardError(response, out var error))
        {
            return (true, $"打开目录失败：{error}");
        }
        return (false, response);
    }

    private static (bool IsError, string Text) RunCommand(JsonElement arguments, McpRuntime runtime)
    {
        if (arguments.ValueKind != JsonValueKind.Object
            || !arguments.TryGetProperty("id", out var idElement)
            || idElement.ValueKind != JsonValueKind.String
            || string.IsNullOrWhiteSpace(idElement.GetString()))
        {
            return (true, "缺少必填参数 id（可用命令：refresh、new-tab、quick-look）。");
        }

        var commandId = idElement.GetString()!;
        if (!IntegrationApi.IsRunnableCommand(commandId))
        {
            return (true, $"不支持的命令：{commandId}。仅允许只读 / 导航命令：refresh、new-tab、quick-look。");
        }

        var (forwarded, response) = runtime.Forward(
            new ApiRequest(IntegrationApi.ProtocolVersion, "run", null, commandId, null));
        if (!forwarded || response.Length == 0)
        {
            return (true, "FileTabs 未运行，无法执行命令。请先启动 FileTabs 主窗口。");
        }
        if (TryReadForwardError(response, out var error))
        {
            return (true, $"执行命令失败：{error}");
        }
        return (false, response);
    }

    /// <summary>解析主实例返回的 v1 响应：ok=true 才算成功，否则取出 error 文案。</summary>
    private static bool TryReadForwardError(string response, out string error)
    {
        error = string.Empty;
        try
        {
            using var document = JsonDocument.Parse(response);
            var root = document.RootElement;
            if (root.ValueKind == JsonValueKind.Object
                && root.TryGetProperty("ok", out var ok)
                && ok.ValueKind == JsonValueKind.True)
            {
                return false;
            }
            if (root.ValueKind == JsonValueKind.Object
                && root.TryGetProperty("error", out var errorElement)
                && errorElement.ValueKind == JsonValueKind.String)
            {
                error = errorElement.GetString() ?? string.Empty;
            }
        }
        catch (JsonException)
        {
            error = response;
        }
        if (string.IsNullOrWhiteSpace(error)) error = "运行中的 FileTabs 返回了错误响应。";
        return true;
    }

    private static string ToolResult(string idRaw, bool isError, string text)
    {
        var result = new
        {
            content = new[] { new { type = "text", text } },
            isError,
        };
        return ResultResponse(idRaw, JsonSerializer.Serialize(result, JsonOptions));
    }

    private static string ResultResponse(string idRaw, string resultRaw)
        => "{\"jsonrpc\":\"2.0\",\"id\":" + idRaw + ",\"result\":" + resultRaw + "}";

    private static string ErrorResponse(string idRaw, int code, string message)
    {
        var error = JsonSerializer.Serialize(new { code, message }, JsonOptions);
        return "{\"jsonrpc\":\"2.0\",\"id\":" + idRaw + ",\"error\":" + error + "}";
    }
}

/// <summary>
/// MCP 服务的运行期依赖。默认实现全部走真实应用状态；单元测试通过 init
/// 属性注入假的开关、管道转发与本地快照，避免连接运行中的 FileTabs 实例。
/// </summary>
internal sealed class McpRuntime
{
    /// <summary>每次 tools/call 调用：默认实时读取 settings.json，切换开关立即生效。</summary>
    public Func<bool> IsEnabled { get; init; } =
        () => AppStorage.LoadSettings()?.EnableMcpServer ?? false;

    /// <summary>经单实例管道转发；没有运行中的主实例时返回 (false, "")。</summary>
    public Func<ApiRequest, (bool Forwarded, string Response)> Forward { get; init; } =
        request => IntegrationApiCli.TryForward(request, out var response)
            ? (true, response)
            : (false, string.Empty);

    /// <summary>主实例未运行时读取本地持久化快照。</summary>
    public Func<ApiState> LoadLocalState { get; init; } = IntegrationApiCli.LoadStateFromStorage;

    /// <summary>open_path 前调用，把前台权限转交给运行中的主实例。</summary>
    public Action AllowForeground { get; init; } =
        () => ForegroundActivation.AllowRunningInstanceToTakeForeground();
}
