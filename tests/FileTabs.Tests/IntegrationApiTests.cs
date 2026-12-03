using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using FileTabs;

namespace FileTabs.Tests;

public sealed class IntegrationApiTests
{
    [Fact]
    public void ParsesStateRequest()
    {
        Assert.True(IntegrationApi.TryParseRequest(
            """{"v":1,"cmd":"state"}""", out var request, out var error));
        Assert.Empty(error);
        Assert.Equal(1, request.Version);
        Assert.Equal("state", request.Command);
        Assert.Null(request.Path);
        Assert.Null(request.Reply);
    }

    [Fact]
    public void ParsesOpenRequestWithPathAndReply()
    {
        Assert.True(IntegrationApi.TryParseRequest(
            """{"v":1,"cmd":"open","path":"D:\\Projects","reply":"C:\\temp\\out.json"}""",
            out var request, out var error));
        Assert.Empty(error);
        Assert.Equal("open", request.Command);
        Assert.Equal(@"D:\Projects", request.Path);
        Assert.Equal(@"C:\temp\out.json", request.Reply);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("{ not json")]
    [InlineData("[1,2,3]")]
    [InlineData("""{"v":2,"cmd":"state"}""")]
    [InlineData("""{"v":1}""")]
    [InlineData("""{"v":1,"cmd":"delete"}""")]
    public void RejectsInvalidRequests(string? json)
    {
        Assert.False(IntegrationApi.TryParseRequest(json, out _, out var error));
        Assert.False(string.IsNullOrEmpty(error));
    }

    [Fact]
    public void CommandsAreWhitelistedAndReadOnly()
    {
        Assert.NotEmpty(IntegrationApi.Commands);
        Assert.Equal(IntegrationApi.Commands.Count,
            IntegrationApi.Commands.Select(command => command.Id).Distinct().Count());
        foreach (var command in IntegrationApi.Commands)
        {
            Assert.True(IntegrationApi.IsRunnableCommand(command.Id));
            // 白名单之外的写操作永远不会出现在 run 列表里。
            Assert.DoesNotContain(command.Id, new[] { "delete", "move", "rename", "paste" });
            Assert.False(string.IsNullOrWhiteSpace(command.Title));
        }
        Assert.False(IntegrationApi.IsRunnableCommand("delete"));
        Assert.False(IntegrationApi.IsRunnableCommand(null));
        Assert.True(IntegrationApi.IsKnownCommand("state"));
        Assert.False(IntegrationApi.IsKnownCommand("delete"));
    }

    [Fact]
    public void StateResponseIsValidJson()
    {
        var state = new ApiState(
            1,
            [
                new ApiTab(@"C:\Windows", "Windows", false),
                new ApiTab(@"D:\Projects", "Projects", true),
            ],
            ["工作区 A"],
            [@"D:\Projects"],
            SecondPane: true);

        var json = IntegrationApi.BuildStateResponse(state);
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        Assert.Equal(1, root.GetProperty("v").GetInt32());
        Assert.True(root.GetProperty("ok").GetBoolean());
        Assert.Equal("state", root.GetProperty("cmd").GetString());

        var stateElement = root.GetProperty("state");
        Assert.Equal(1, stateElement.GetProperty("activeIndex").GetInt32());
        Assert.True(stateElement.GetProperty("secondPane").GetBoolean());
        var tabs = stateElement.GetProperty("tabs");
        Assert.Equal(2, tabs.GetArrayLength());
        Assert.Equal(@"D:\Projects", tabs[1].GetProperty("path").GetString());
        Assert.True(tabs[1].GetProperty("active").GetBoolean());
        Assert.Equal("工作区 A",
            stateElement.GetProperty("workspaces")[0].GetString());
        Assert.Equal(@"D:\Projects", stateElement.GetProperty("recent")[0].GetString());
    }

    [Fact]
    public void OkAndErrorResponsesAreValidJson()
    {
        using (var ok = JsonDocument.Parse(IntegrationApi.BuildOkResponse("open")))
        {
            Assert.True(ok.RootElement.GetProperty("ok").GetBoolean());
            Assert.Equal("open", ok.RootElement.GetProperty("cmd").GetString());
        }

        using var error = JsonDocument.Parse(
            IntegrationApi.BuildErrorResponse("run", "unknown or unsafe command"));
        Assert.False(error.RootElement.GetProperty("ok").GetBoolean());
        Assert.Equal("run", error.RootElement.GetProperty("cmd").GetString());
        Assert.Equal("unknown or unsafe command",
            error.RootElement.GetProperty("error").GetString());

        using var commands = JsonDocument.Parse(IntegrationApi.BuildCommandsResponse());
        Assert.Equal(IntegrationApi.Commands.Count,
            commands.RootElement.GetProperty("commands").GetArrayLength());
    }

    [Fact]
    public void SerializeRequestRoundTripsAndCarriesReply()
    {
        var request = new ApiRequest(1, "open", @"D:\Projects", null, @"C:\temp\r.json");
        var json = IntegrationApi.SerializeRequest(request);
        Assert.True(IntegrationApi.TryParseRequest(json, out var parsed, out _));
        Assert.Equal("open", parsed.Command);
        Assert.Equal(@"D:\Projects", parsed.Path);
        Assert.Equal(@"C:\temp\r.json", parsed.Reply);
        // 没有用到的字段不写进 JSON（DefaultIgnoreCondition.WhenWritingNull）。
        Assert.DoesNotContain("\"id\"", json);
    }

    [Fact]
    public void CopyDataPayloadIsDecodedOnlyWithTheFtapMagic()
    {
        var json = """{"v":1,"cmd":"state"}""";
        var bytes = Encoding.Unicode.GetBytes(json + "\0");
        var payload = Marshal.AllocHGlobal(bytes.Length);
        var header = Marshal.AllocHGlobal(Marshal.SizeOf<CopyDataProbe>());
        try
        {
            Marshal.Copy(bytes, 0, payload, bytes.Length);

            Marshal.StructureToPtr(new CopyDataProbe
            {
                dwData = (IntPtr)0x46544150,
                cbData = bytes.Length,
                lpData = payload,
            }, header, false);
            Assert.True(IntegrationApi.TryReadCopyData(header, out var text));
            Assert.Equal(json, text);

            // 魔数不匹配：不是我们的消息，不能被当成协议请求处理。
            Marshal.StructureToPtr(new CopyDataProbe
            {
                dwData = (IntPtr)7,
                cbData = bytes.Length,
                lpData = payload,
            }, header, false);
            Assert.False(IntegrationApi.TryReadCopyData(header, out _));

            // 空负载与空指针都不能崩。
            Marshal.StructureToPtr(new CopyDataProbe
            {
                dwData = (IntPtr)0x46544150,
                cbData = 0,
                lpData = payload,
            }, header, false);
            Assert.False(IntegrationApi.TryReadCopyData(header, out _));
            Assert.False(IntegrationApi.TryReadCopyData(IntPtr.Zero, out _));
        }
        finally
        {
            Marshal.FreeHGlobal(header);
            Marshal.FreeHGlobal(payload);
        }
    }

    [Fact]
    public void ReplyIsWrittenWhenRequestedAndSkippedOtherwise()
    {
        var directory = Path.Combine(
            Path.GetTempPath(), $"filetabs-api-{Guid.NewGuid():N}");
        var reply = Path.Combine(directory, "reply.json");
        try
        {
            IntegrationApi.WriteReplyIfRequested(
                new ApiRequest(1, "state", null, null, reply), """{"ok":true}""");
            Assert.Equal("""{"ok":true}""", File.ReadAllText(reply));

            // 没有 reply 路径时什么都不写。
            IntegrationApi.WriteReplyIfRequested(
                new ApiRequest(1, "state", null, null, null), "x");
            Assert.Single(Directory.EnumerateFiles(directory));
        }
        finally
        {
            try
            {
                if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // 临时目录遗留不影响测试结论。
            }
        }
    }

    /// <summary>与 IntegrationApi 内部的 COPYDATASTRUCT 布局一致的探针结构。</summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct CopyDataProbe
    {
        public IntPtr dwData;
        public int cbData;
        public IntPtr lpData;
    }
}
