using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace FileTabs;

/// <summary>一次 v1 协议请求。Path / Id / Reply 按 Command 选择性使用。</summary>
public sealed record ApiRequest(
    int Version, string Command, string? Path, string? Id, string? Reply);

/// <summary>state 里的一个标签。</summary>
public sealed record ApiTab(string Path, string Title, bool Active);

/// <summary>
/// state 里的搜索快照（只读）：搜索面板此刻的状态。外部脚本靠它在没有
/// Everything 的环境里验证本地降级链路，不需要读屏。
/// </summary>
public sealed record ApiSearchState(
    string? SearchBackend,
    string SearchQuery,
    int SearchCount,
    string? SearchStatus);

/// <summary>
/// state 返回的窗口快照：标签、工作区名、最近访问与双栏状态。
/// </summary>
public sealed record ApiState(
    int ActiveIndex,
    IReadOnlyList<ApiTab> Tabs,
    IReadOnlyList<string> Workspaces,
    IReadOnlyList<string> Recent,
    bool SecondPane)
{
    /// <summary>
    /// 可选的检索快照。为 null 时整个键不输出，旧调用方看到的 v1 JSON 不变。
    /// </summary>
    public ApiSearchState? Search { get; init; }
}

/// <summary>run 可以执行的只读 / 纯导航命令。</summary>
public sealed record ApiCommand(string Id, string Title, string Description);

/// <summary>
/// 外部工具集成协议 v1：只读 + 导航，不暴露删除、移动、重命名、粘贴等
/// 任何文件系统写操作。三种传输共用同一个 JSON 协议：
/// - CLI：<c>FileTabs.exe --api '{"v":1,"cmd":"state"}'</c>；
/// - 单实例管道：<c>api|{"v":1,"cmd":"state"}</c>；
/// - WM_COPYDATA：dwData = 0x46544150（"FTAP"），lpData 为 UTF-16 请求。
/// 需要回复时在请求里写 <c>"reply":"C:\\temp\\out.json"</c>，响应会写入
/// 这个文件（调用方自己创建临时路径并读回）。
/// </summary>
public static class IntegrationApi
{
    public const int ProtocolVersion = 1;

    /// <summary>WM_COPYDATA.dwData：'F' 'T' 'A' 'P'（0x46544150）。</summary>
    public const uint WmCopyDataMagic = 0x46544150;

    public const int WmCopyData = 0x004A;

    // 协议对外是 camelCase（v/cmd/state/activeIndex…），与 C# 属性名解耦：
    // 属性重命名不会变更线上格式。
    private static readonly JsonSerializerOptions WriteOptions = new()
    {
        WriteIndented = false,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    };

    /// <summary>run 白名单：只有这三个，全部只读或纯导航。</summary>
    public static IReadOnlyList<ApiCommand> Commands { get; } =
    [
        new("refresh", "刷新当前文件夹", "重新枚举焦点窗格的文件列表（只读）"),
        new("new-tab", "新建标签页", "在默认起始位置打开新标签页（导航）"),
        new("quick-look", "快速预览", "预览焦点窗格里的选中项（只读）"),
    ];

    public static bool IsKnownCommand(string? command) => command switch
    {
        "state" or "open" or "commands" or "run" => true,
        _ => false,
    };

    public static bool IsRunnableCommand(string? id)
        => Commands.Any(command => string.Equals(command.Id, id, StringComparison.Ordinal));

    public static bool TryParseRequest(string? json, out ApiRequest request, out string error)
    {
        request = new ApiRequest(0, string.Empty, null, null, null);
        error = string.Empty;
        if (string.IsNullOrWhiteSpace(json))
        {
            error = "empty request";
            return false;
        }

        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(json);
        }
        catch (JsonException)
        {
            error = "request is not valid JSON";
            return false;
        }

        using (document)
        {
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                error = "request must be a JSON object";
                return false;
            }

            var version = ReadInt(root, "v") ?? 0;
            if (version != ProtocolVersion)
            {
                error = $"unsupported protocol version {version}";
                return false;
            }

            var command = ReadString(root, "cmd");
            if (string.IsNullOrWhiteSpace(command))
            {
                error = "missing cmd";
                return false;
            }
            if (!IsKnownCommand(command))
            {
                error = $"unsupported cmd {command}";
                return false;
            }

            request = new ApiRequest(
                version,
                command!,
                ReadString(root, "path"),
                ReadString(root, "id"),
                ReadString(root, "reply"));
            return true;
        }
    }

    /// <summary>
    /// 把请求重新序列化成规范化 JSON（CLI 转发时注入 reply 路径）。
    /// 键名按协议固定为 v/cmd/path/id/reply，不能跟着 C# 属性名变成
    /// version/command。
    /// </summary>
    public static string SerializeRequest(ApiRequest request)
        => JsonSerializer.Serialize(new RequestBody(
            request.Version, request.Command, request.Path, request.Id, request.Reply),
            WriteOptions);

    public static string BuildStateResponse(ApiState state)
        => JsonSerializer.Serialize(
            new StateResponse(ProtocolVersion, true, "state", state), WriteOptions);

    public static string BuildCommandsResponse()
        => JsonSerializer.Serialize(
            new CommandsResponse(ProtocolVersion, true, "commands", Commands), WriteOptions);

    public static string BuildOkResponse(string command)
        => JsonSerializer.Serialize(
            new OkResponse(ProtocolVersion, true, command), WriteOptions);

    public static string BuildErrorResponse(string? command, string error)
        => JsonSerializer.Serialize(
            new ErrorResponse(ProtocolVersion, false,
                string.IsNullOrWhiteSpace(command) ? "unknown" : command, error),
            WriteOptions);

    /// <summary>
    /// WM_COPYDATA 解码：校验魔数并把 UTF-16 负载读成字符串。cbData 是字节数，
    /// 末尾 NUL 会被去掉；魔数不匹配时返回 false（不是我们的消息）。
    /// </summary>
    public static bool TryReadCopyData(IntPtr lParam, out string json)
    {
        json = string.Empty;
        if (lParam == IntPtr.Zero) return false;
        CopyDataStruct data;
        try
        {
            data = Marshal.PtrToStructure<CopyDataStruct>(lParam);
        }
        catch (Exception ex) when (ex is ArgumentException or AccessViolationException)
        {
            return false;
        }
        if ((long)data.dwData != WmCopyDataMagic || data.cbData <= 0 || data.lpData == IntPtr.Zero)
        {
            return false;
        }
        try
        {
            json = (Marshal.PtrToStringUni(data.lpData, data.cbData / 2) ?? string.Empty)
                .TrimEnd('\0');
        }
        catch (AccessViolationException)
        {
            return false;
        }
        return json.Length > 0;
    }

    /// <summary>请求带 reply 路径时把响应写到那里；写失败只记日志。</summary>
    public static void WriteReplyIfRequested(ApiRequest request, string response)
    {
        if (string.IsNullOrWhiteSpace(request.Reply)) return;
        try
        {
            var directory = Path.GetDirectoryName(Path.GetFullPath(request.Reply));
            if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
            File.WriteAllText(request.Reply, response, new UTF8Encoding(false));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException
            or ArgumentException or NotSupportedException)
        {
            AppStorage.Log($"API reply write failed: {ex.Message}");
        }
    }

    private static string? ReadString(JsonElement root, string name)
    {
        if (!root.TryGetProperty(name, out var value)) return null;
        return value.ValueKind == JsonValueKind.String ? value.GetString() : null;
    }

    private static int? ReadInt(JsonElement root, string name)
    {
        if (!root.TryGetProperty(name, out var value)) return null;
        return value.TryGetInt32(out var parsed) ? parsed : 0;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct CopyDataStruct
    {
        public IntPtr dwData;
        public int cbData;
        public IntPtr lpData;
    }

    private sealed record RequestBody(
        [property: JsonPropertyName("v")] int V,
        [property: JsonPropertyName("cmd")] string Cmd,
        [property: JsonPropertyName("path")] string? Path,
        [property: JsonPropertyName("id")] string? Id,
        [property: JsonPropertyName("reply")] string? Reply);

    private sealed record StateResponse(
        int V, bool Ok, string Cmd, ApiState State);

    private sealed record CommandsResponse(
        int V, bool Ok, string Cmd, IReadOnlyList<ApiCommand> Commands);

    private sealed record OkResponse(int V, bool Ok, string Cmd);

    private sealed record ErrorResponse(int V, bool Ok, string Cmd, string Error);
}

/// <summary>
/// --api 的命令行入口。所有输出都是 JSON 一行，退出码：0 = 有正常响应，
/// 2 = 请求本身无效，1 = 请求有效但没有可执行的目标。
/// 有正在运行的实例时把请求经单实例管道转发给它（state 拿到的是实时
/// 窗口状态）；没有实例时 state / commands 读数据目录里的持久化快照，
/// open / run 返回 no running instance 错误，不会自己去操作窗口。
/// </summary>
internal static class IntegrationApiCli
{
    public static int Run(string[] args)
    {
        // args[0] 是 --api；协议允许 JSON 被 shell 拆成多个参数。
        var payload = args.Length > 1
            ? string.Join(' ', args, 1, args.Length - 1)
            : string.Empty;

        if (!IntegrationApi.TryParseRequest(payload, out var request, out var error))
        {
            Console.WriteLine(IntegrationApi.BuildErrorResponse("unknown", error));
            return 2;
        }

        // state / commands 有本地快照可用；open / run 必须交给运行中的实例。
        var localFallback = request.Command is "state" or "commands";

        // 外部工具拉起的 CLI 进程同样是「由前台程序启动」，把前台权限转交
        // 给运行中的实例，open 才能真正把 FileTabs 窗口带到最前面。
        if (request.Command == "open") ForegroundActivation.AllowRunningInstanceToTakeForeground();

        if (TryForward(request, out var response) && response.Length > 0)
        {
            Console.WriteLine(response);
            return 0;
        }

        if (localFallback)
        {
            Console.WriteLine(request.Command == "state"
                ? IntegrationApi.BuildStateResponse(LoadStateFromStorage())
                : IntegrationApi.BuildCommandsResponse());
            return 0;
        }

        Console.WriteLine(IntegrationApi.BuildErrorResponse(
            request.Command, "no running instance is listening on this instance key"));
        return 1;
    }

    /// <summary>
    /// 读取数据目录里的本地持久化快照（state / commands 的本地回退）。
    /// 同时供 MCP stdio 服务在主实例未运行时返回本地快照。
    /// </summary>
    internal static ApiState LoadStateFromStorage()
    {
        var session = AppStorage.LoadSession();
        var tabs = new List<ApiTab>();
        if (session is not null)
        {
            for (var index = 0; index < session.Tabs.Count; index++)
            {
                var path = session.Tabs[index];
                if (string.IsNullOrWhiteSpace(path)) continue;
                var title = index < session.Titles.Count ? session.Titles[index] : null;
                if (string.IsNullOrWhiteSpace(title))
                {
                    title = Path.GetFileName(path.TrimEnd(
                        Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
                }
                if (string.IsNullOrWhiteSpace(title)) title = path;
                tabs.Add(new ApiTab(path, title, index == session.ActiveIndex));
            }
        }

        var workspaces = AppStorage.LoadWorkspaces()
            .Select(workspace => workspace.Name)
            .Where(name => !string.IsNullOrWhiteSpace(name))
            .ToList();
        var recent = AppStorage.LoadRecentLocations()
            .Where(location => location is not null
                && !string.IsNullOrWhiteSpace(location.Path))
            .OrderByDescending(location => location.VisitedAt)
            .Select(location => location.Path)
            .Take(20)
            .ToList();
        var settings = AppStorage.LoadSettings() ?? new AppSettings();

        return new ApiState(
            session?.ActiveIndex ?? -1,
            tabs,
            workspaces,
            recent,
            settings.ShowSecondPane);
    }

    /// <summary>
    /// 经单实例管道把请求转给运行中的实例，等它把响应写进临时回复文件。
    /// 没有实例（管道不在）、超时或访问被拒时返回 false，由调用方回退。
    /// 同时供 MCP stdio 服务复用（state / open / run）。
    /// </summary>
    internal static bool TryForward(ApiRequest request, out string response)
    {
        response = string.Empty;
        var replyPath = Path.Combine(
            Path.GetTempPath(), $"filetabs-api-{Guid.NewGuid():N}.json");
        try
        {
            var forward = request with { Reply = replyPath };
            using var client = new NamedPipeClientStream(
                ".", InstanceMessage.PipeName, PipeDirection.Out);
            // 400ms 足够本机连接，也足够在"没有实例"时尽快回退。
            client.Connect(400);
            using (var writer = new StreamWriter(client, new UTF8Encoding(false)))
            {
                writer.AutoFlush = true;
                writer.WriteLine(InstanceMessage.ForApi(
                    IntegrationApi.SerializeRequest(forward)));
            }

            var deadline = DateTime.UtcNow.AddSeconds(3);
            while (DateTime.UtcNow < deadline)
            {
                if (File.Exists(replyPath))
                {
                    var text = File.ReadAllText(replyPath);
                    if (text.Length > 0)
                    {
                        response = text;
                        return true;
                    }
                }
                Thread.Sleep(50);
            }
            return false;
        }
        catch (Exception ex) when (ex is IOException or TimeoutException
            or UnauthorizedAccessException or OperationCanceledException)
        {
            return false;
        }
        finally
        {
            try
            {
                if (File.Exists(replyPath)) File.Delete(replyPath);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // 临时回复文件留在 %TEMP% 里没有副作用。
            }
        }
    }
}
