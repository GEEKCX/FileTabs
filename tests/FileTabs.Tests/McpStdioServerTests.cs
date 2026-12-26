using System.IO;
using System.Text.Json;
using FileTabs;

namespace FileTabs.Tests;

public sealed class McpStdioServerTests
{
    private static readonly ApiState SampleState = new(
        0,
        [new ApiTab(@"C:\Windows", "Windows", true)],
        ["工作区 A"],
        [@"C:\Windows"],
        SecondPane: false);

    private static McpRuntime CreateRuntime(
        bool enabled = true,
        Func<bool>? isEnabled = null,
        Func<ApiRequest, (bool Forwarded, string Response)>? forward = null,
        Func<ApiState>? loadLocalState = null,
        Action? allowForeground = null) => new()
    {
        IsEnabled = isEnabled ?? (() => enabled),
        Forward = forward ?? (_ => (false, string.Empty)),
        LoadLocalState = loadLocalState ?? (() => SampleState),
        AllowForeground = allowForeground ?? (() => { }),
    };

    [Fact]
    public void InitializeEchoesProtocolVersionAndCapabilities()
    {
        var response = McpStdioServer.ProcessLine(
            """{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2025-03-26"}}""",
            CreateRuntime(enabled: false));

        Assert.NotNull(response);
        using var document = JsonDocument.Parse(response);
        var root = document.RootElement;
        Assert.Equal("2.0", root.GetProperty("jsonrpc").GetString());
        Assert.Equal(1, root.GetProperty("id").GetInt32());
        var result = root.GetProperty("result");
        Assert.Equal("2025-03-26", result.GetProperty("protocolVersion").GetString());
        Assert.True(result.GetProperty("capabilities").TryGetProperty("tools", out _));
        Assert.Equal("filetabs", result.GetProperty("serverInfo").GetProperty("name").GetString());
    }

    [Fact]
    public void InitializeUsesDefaultVersionWhenMissing()
    {
        var response = McpStdioServer.ProcessLine(
            """{"jsonrpc":"2.0","id":"init-1","method":"initialize","params":{}}""",
            CreateRuntime());

        Assert.NotNull(response);
        using var document = JsonDocument.Parse(response);
        Assert.Equal(
            McpStdioServer.DefaultProtocolVersion,
            document.RootElement.GetProperty("result").GetProperty("protocolVersion").GetString());
    }

    [Fact]
    public void NotificationsReturnNullAndPingReturnsEmptyObject()
    {
        Assert.Null(McpStdioServer.ProcessLine(
            """{"jsonrpc":"2.0","method":"notifications/initialized"}""",
            CreateRuntime()));
        Assert.Null(McpStdioServer.ProcessLine(
            """{"jsonrpc":"2.0","method":"notifications/cancelled","params":{"requestId":1}}""",
            CreateRuntime()));
        Assert.Null(McpStdioServer.ProcessLine(
            """{"jsonrpc":"2.0","method":"ping"}""",
            CreateRuntime()));

        var ping = McpStdioServer.ProcessLine(
            """{"jsonrpc":"2.0","id":2,"method":"ping"}""",
            CreateRuntime());
        Assert.NotNull(ping);
        using var document = JsonDocument.Parse(ping);
        Assert.Equal(JsonValueKind.Object, document.RootElement.GetProperty("result").ValueKind);
        Assert.Empty(document.RootElement.GetProperty("result").EnumerateObject());
    }

    [Fact]
    public void ToolsListReturnsExactFourReadOnlyNavigationTools()
    {
        var response = McpStdioServer.ProcessLine(
            """{"jsonrpc":"2.0","id":3,"method":"tools/list"}""",
            CreateRuntime(enabled: false));

        Assert.NotNull(response);
        using var document = JsonDocument.Parse(response);
        var tools = document.RootElement.GetProperty("result").GetProperty("tools");
        var names = tools.EnumerateArray().Select(t => t.GetProperty("name").GetString()!).ToArray();
        Assert.Equal(["get_state", "list_commands", "open_path", "run_command"], names);

        foreach (var tool in tools.EnumerateArray())
        {
            Assert.Equal("object", tool.GetProperty("inputSchema").GetProperty("type").GetString());
        }
    }

    [Fact]
    public void ToolsCallRejectsWhenDisabledAndChecksSwitchLive()
    {
        var enabled = false;
        var runtime = CreateRuntime(isEnabled: () => enabled);
        var call = """{"jsonrpc":"2.0","id":4,"method":"tools/call","params":{"name":"list_commands","arguments":{}}}""";

        var disabledResp = McpStdioServer.ProcessLine(call, runtime);
        Assert.NotNull(disabledResp);
        using (var doc = JsonDocument.Parse(disabledResp))
        {
            var result = doc.RootElement.GetProperty("result");
            Assert.True(result.GetProperty("isError").GetBoolean());
            Assert.Contains("设置 → 系统集成", result.GetProperty("content")[0].GetProperty("text").GetString());
        }

        // 模拟用户在设置页实时打开开关，无需重启 MCP 进程。
        enabled = true;
        var enabledResp = McpStdioServer.ProcessLine(call, runtime);
        Assert.NotNull(enabledResp);
        using (var doc = JsonDocument.Parse(enabledResp))
        {
            var result = doc.RootElement.GetProperty("result");
            Assert.False(result.GetProperty("isError").GetBoolean());
            var payload = result.GetProperty("content")[0].GetProperty("text").GetString()!;
            Assert.Contains("refresh", payload);
        }
    }

    [Fact]
    public void GetStateReturnsLiveAndLocalFallback()
    {
        var call = """{"jsonrpc":"2.0","id":5,"method":"tools/call","params":{"name":"get_state","arguments":{}}}""";

        var offlineResp = McpStdioServer.ProcessLine(call, CreateRuntime());
        Assert.NotNull(offlineResp);
        using (var doc = JsonDocument.Parse(offlineResp))
        {
            var result = doc.RootElement.GetProperty("result");
            Assert.False(result.GetProperty("isError").GetBoolean());
            using var inner = JsonDocument.Parse(result.GetProperty("content")[0].GetProperty("text").GetString()!);
            Assert.False(inner.RootElement.GetProperty("running").GetBoolean());
            Assert.Equal(@"C:\Windows", inner.RootElement.GetProperty("state").GetProperty("tabs")[0].GetProperty("path").GetString());
        }

        var liveJson = IntegrationApi.BuildStateResponse(SampleState);
        var liveResp = McpStdioServer.ProcessLine(call, CreateRuntime(forward: _ => (true, liveJson)));
        Assert.NotNull(liveResp);
        using (var doc = JsonDocument.Parse(liveResp))
        {
            var result = doc.RootElement.GetProperty("result");
            Assert.False(result.GetProperty("isError").GetBoolean());
            using var inner = JsonDocument.Parse(result.GetProperty("content")[0].GetProperty("text").GetString()!);
            Assert.True(inner.RootElement.GetProperty("running").GetBoolean());
        }
    }

    [Fact]
    public void OpenPathValidatesAndForwards()
    {
        var tempDir = Path.GetTempPath().TrimEnd(Path.DirectorySeparatorChar);
        var escapedDir = JsonSerializer.Serialize(tempDir);

        // 缺少 path
        var missingResp = McpStdioServer.ProcessLine(
            """{"jsonrpc":"2.0","id":6,"method":"tools/call","params":{"name":"open_path","arguments":{}}}""",
            CreateRuntime());
        AssertToolError(missingResp, "path");

        // 不存在的目录
        var nonExistent = McpStdioServer.ProcessLine(
            """{"jsonrpc":"2.0","id":7,"method":"tools/call","params":{"name":"open_path","arguments":{"path":"Z:\\__filetabs_nonexistent_dir__"}}}""",
            CreateRuntime());
        AssertToolError(nonExistent, "不存在");

        // 未运行时返回 isError
        var notRunning = McpStdioServer.ProcessLine(
            $"{{\"jsonrpc\":\"2.0\",\"id\":8,\"method\":\"tools/call\",\"params\":{{\"name\":\"open_path\",\"arguments\":{{\"path\":{escapedDir}}}}}}}",
            CreateRuntime(forward: _ => (false, string.Empty)));
        AssertToolError(notRunning, "未运行");

        // 正常转发并触发 ForegroundActivation
        var foregroundCalled = false;
        ApiRequest? captured = null;
        var okResp = McpStdioServer.ProcessLine(
            $"{{\"jsonrpc\":\"2.0\",\"id\":9,\"method\":\"tools/call\",\"params\":{{\"name\":\"open_path\",\"arguments\":{{\"path\":{escapedDir}}}}}}}",
            CreateRuntime(
                forward: req =>
                {
                    captured = req;
                    return (true, IntegrationApi.BuildOkResponse("open"));
                },
                allowForeground: () => foregroundCalled = true));
        Assert.True(foregroundCalled);
        Assert.NotNull(captured);
        Assert.Equal("open", captured!.Command);
        Assert.Equal(tempDir, captured.Path);
        AssertToolSuccess(okResp);
    }

    [Fact]
    public void RunCommandEnforcesWhitelistAndHandlesOffline()
    {
        var unsafeResp = McpStdioServer.ProcessLine(
            """{"jsonrpc":"2.0","id":10,"method":"tools/call","params":{"name":"run_command","arguments":{"id":"delete"}}}""",
            CreateRuntime(forward: _ => (true, IntegrationApi.BuildOkResponse("run"))));
        AssertToolError(unsafeResp, "delete");

        var unknownTool = McpStdioServer.ProcessLine(
            """{"jsonrpc":"2.0","id":11,"method":"tools/call","params":{"name":"delete_file","arguments":{}}}""",
            CreateRuntime());
        AssertToolError(unknownTool, "未知工具");

        var offlineResp = McpStdioServer.ProcessLine(
            """{"jsonrpc":"2.0","id":12,"method":"tools/call","params":{"name":"run_command","arguments":{"id":"refresh"}}}""",
            CreateRuntime(forward: _ => (false, string.Empty)));
        AssertToolError(offlineResp, "未运行");

        var okResp = McpStdioServer.ProcessLine(
            """{"jsonrpc":"2.0","id":13,"method":"tools/call","params":{"name":"run_command","arguments":{"id":"refresh"}}}""",
            CreateRuntime(forward: req => (true, IntegrationApi.BuildOkResponse(req.Command))));
        AssertToolSuccess(okResp);
    }

    [Fact]
    public void RejectsInvalidJsonAndUnknownMethods()
    {
        var parseErr = McpStdioServer.ProcessLine("{ bad json", CreateRuntime());
        Assert.NotNull(parseErr);
        using (var doc = JsonDocument.Parse(parseErr))
        {
            Assert.Equal(-32700, doc.RootElement.GetProperty("error").GetProperty("code").GetInt32());
        }

        var methodErr = McpStdioServer.ProcessLine(
            """{"jsonrpc":"2.0","id":14,"method":"resources/list"}""",
            CreateRuntime());
        Assert.NotNull(methodErr);
        using (var doc = JsonDocument.Parse(methodErr))
        {
            Assert.Equal(-32601, doc.RootElement.GetProperty("error").GetProperty("code").GetInt32());
        }
    }

    [Fact]
    public void BuildClientConfigJsonEscapesWindowsPath()
    {
        var exePath = @"C:\Users\Demo\AppData\Local\Programs\FileTabs\FileTabs.exe";
        var json = McpStdioServer.BuildClientConfigJson(exePath);
        using var document = JsonDocument.Parse(json);
        var server = document.RootElement.GetProperty("mcpServers").GetProperty("filetabs");
        Assert.Equal(exePath, server.GetProperty("command").GetString());
        Assert.Equal("--mcp-stdio", server.GetProperty("args")[0].GetString());
    }

    [Fact]
    public void AppSettingsDefaultsEnableMcpServerToFalseForLegacyJson()
    {
        var settings = JsonSerializer.Deserialize<AppSettings>("""{"ShowBookmarkBar":true}""");
        Assert.NotNull(settings);
        Assert.False(settings!.EnableMcpServer);
    }

    private static void AssertToolError(string? response, string expectedSubstring)
    {
        Assert.NotNull(response);
        using var doc = JsonDocument.Parse(response);
        var result = doc.RootElement.GetProperty("result");
        Assert.True(result.GetProperty("isError").GetBoolean());
        Assert.Contains(expectedSubstring, result.GetProperty("content")[0].GetProperty("text").GetString());
    }

    private static void AssertToolSuccess(string? response)
    {
        Assert.NotNull(response);
        using var doc = JsonDocument.Parse(response);
        var result = doc.RootElement.GetProperty("result");
        Assert.False(result.GetProperty("isError").GetBoolean());
    }
}
