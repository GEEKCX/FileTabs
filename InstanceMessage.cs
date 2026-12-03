namespace FileTabs;

/// <summary>
/// Wire format for the single-instance pipe. The running instance has to know
/// whether a path came from its own Explorer view (the user is browsing: stay
/// in the current tab) or from another app (open a tab). The child process
/// detects that from its parent and tags the message.
/// </summary>
public static class InstanceMessage
{
    private const string NavigateInPlacePrefix = "nav|";
    // 集成协议请求与前缀：管道同一条连接上复用，前缀命中时按 API 处理，
    // 不再当作目录路径。
    private const string ApiPrefix = "api|";

    /// <summary>FILETABS_INSTANCE_KEY 的隔离后缀（沙箱测试实例互不干扰）。</summary>
    public static string InstanceKeySuffix { get; } =
        Environment.GetEnvironmentVariable("FILETABS_INSTANCE_KEY") is { Length: > 0 } key
            ? "." + key
            : string.Empty;

    /// <summary>单实例管道名；App 的管道服务与 --api CLI 共用这一个定义。</summary>
    public static string PipeName => "FileTabs.SingleInstance.Pipe" + InstanceKeySuffix;

    public static string ForNewTab(string path) => path;

    public static string ForInPlaceNavigation(string path) => NavigateInPlacePrefix + path;

    public static string ForApi(string payload) => ApiPrefix + payload;

    /// <summary>是否是集成协议请求；是的话返回 JSON 负载。</summary>
    public static bool TryParseApi(string? line, out string payload)
    {
        payload = string.Empty;
        if (line is null || !line.StartsWith(ApiPrefix, StringComparison.Ordinal)) return false;
        payload = line[ApiPrefix.Length..];
        return payload.Length > 0;
    }

    public static bool TryParse(string? line, out string path, out bool navigateInPlace)
    {
        path = string.Empty;
        navigateInPlace = false;
        if (string.IsNullOrEmpty(line)) return false;
        // API 请求不是路径：交给 TryParseApi，不能误当成目录。
        if (line.StartsWith(ApiPrefix, StringComparison.Ordinal)) return false;

        navigateInPlace = line.StartsWith(NavigateInPlacePrefix, StringComparison.Ordinal);
        path = navigateInPlace ? line[NavigateInPlacePrefix.Length..] : line;
        return path.Length > 0;
    }
}
