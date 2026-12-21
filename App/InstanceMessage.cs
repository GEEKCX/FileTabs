using System.IO;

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
    // 「打开文件夹并选中文件」：select|<folder>|<file>。Windows 路径不能
    // 含 '|'，所以第一个分隔符就是分界。
    private const string SelectPrefix = "select|";
    private const string SelectArgumentPrefix = "/select,";

    /// <summary>FILETABS_INSTANCE_KEY 的隔离后缀（沙箱测试实例互不干扰）。</summary>
    public static string InstanceKeySuffix { get; } =
        Environment.GetEnvironmentVariable("FILETABS_INSTANCE_KEY") is { Length: > 0 } key
            ? "." + key
            : string.Empty;

    /// <summary>单实例管道名；App 的管道服务与 --api CLI 共用这一个定义。</summary>
    public static string PipeName => "FileTabs.SingleInstance.Pipe" + InstanceKeySuffix;

    /// <summary>单实例互斥体名；App 与 --shell-open 的前置检测共用。</summary>
    public static string SingleInstanceMutexName =>
        @"Local\FileTabs.SingleInstance" + InstanceKeySuffix;

    /// <summary>唤醒运行中实例的命名事件；App 与 --shell-open 共用。</summary>
    public static string RestoreEventName =>
        @"Local\FileTabs.RestoreSignal" + InstanceKeySuffix;

    public static string ForNewTab(string path) => path;

    public static string ForInPlaceNavigation(string path) => NavigateInPlacePrefix + path;

    public static string ForApi(string payload) => ApiPrefix + payload;

    /// <summary>文件夹 + 要选中的文件（可为空，等价于只打开文件夹）。</summary>
    public static string ForSelect(string folderPath, string? itemPath)
        => SelectPrefix + folderPath + "|" + (itemPath ?? string.Empty);

    /// <summary>是否是集成协议请求；是的话返回 JSON 负载。</summary>
    public static bool TryParseApi(string? line, out string payload)
    {
        payload = string.Empty;
        if (line is null || !line.StartsWith(ApiPrefix, StringComparison.Ordinal)) return false;
        payload = line[ApiPrefix.Length..];
        return payload.Length > 0;
    }

    /// <summary>解析 select|&lt;folder&gt;|&lt;file&gt;；file 为空表示只开文件夹。</summary>
    public static bool TryParseSelect(
        string? line, out string folderPath, out string? itemPath)
    {
        folderPath = string.Empty;
        itemPath = null;
        if (line is null || !line.StartsWith(SelectPrefix, StringComparison.Ordinal))
        {
            return false;
        }
        var body = line[SelectPrefix.Length..];
        var separator = body.IndexOf('|');
        if (separator <= 0) return false;
        folderPath = body[..separator];
        var file = body[(separator + 1)..];
        itemPath = file.Length == 0 ? null : file;
        return true;
    }

    public static bool TryParse(string? line, out string path, out bool navigateInPlace)
    {
        path = string.Empty;
        navigateInPlace = false;
        if (string.IsNullOrEmpty(line)) return false;
        // API / select 请求不是路径：交给各自的解析器，不能误当成目录。
        if (line.StartsWith(ApiPrefix, StringComparison.Ordinal) ||
            line.StartsWith(SelectPrefix, StringComparison.Ordinal))
        {
            return false;
        }

        navigateInPlace = line.StartsWith(NavigateInPlacePrefix, StringComparison.Ordinal);
        path = navigateInPlace ? line[NavigateInPlacePrefix.Length..] : line;
        return path.Length > 0;
    }

    /// <summary>
    /// 解析本进程的启动参数：支持 /select,"&lt;file&gt;"、/select,&lt;file&gt;、
    /// /select &lt;file&gt;，以及直接传入一个已存在的文件路径（拖到 exe 上）。
    /// 只解析成 (folder, file)，不依赖窗口对象，便于单测。
    /// 普通目录参数故意不算 select：调用方还要据此区分“自己的 shell 视图
    /// 原地导航”和“外部应用开新标签”。
    /// </summary>
    public static bool TryParseSelectArguments(
        IReadOnlyList<string> args, out string folderPath, out string? itemPath)
    {
        folderPath = string.Empty;
        itemPath = null;
        if (args.Count == 0) return false;

        var first = args[0].Trim();
        string? target;
        if (first.Equals("/select", StringComparison.OrdinalIgnoreCase))
        {
            if (args.Count < 2) return false;
            target = args[1];
        }
        else if (first.StartsWith(SelectArgumentPrefix, StringComparison.OrdinalIgnoreCase))
        {
            target = first[SelectArgumentPrefix.Length..];
            if (target.Length == 0 && args.Count > 1) target = args[1];
        }
        else if (args.Count == 1 && File.Exists(first))
        {
            target = first;
        }
        else
        {
            return false;
        }

        target = Unquote(target.Trim());
        if (target.Length == 0) return false;

        if (Directory.Exists(target))
        {
            // /select 一个目录：打开它即可，没有可选的子项。
            folderPath = Path.IsPathRooted(target) ? target : Path.GetFullPath(target);
            return true;
        }
        if (!File.Exists(target)) return false;
        var fullTarget = Path.IsPathRooted(target) ? target : Path.GetFullPath(target);
        var parent = Path.GetDirectoryName(fullTarget);
        if (string.IsNullOrEmpty(parent)) return false;
        folderPath = parent;
        itemPath = fullTarget;
        return true;
    }

    /// <summary>
    /// 去掉命令行里可能残留的引号。/select,"C:\" 会被 CommandLineToArgvW
    /// 吃掉末尾反斜杠，收到 C:"，这里补回来。
    /// </summary>
    private static string Unquote(string value)
    {
        if (value.Length >= 2 && value[0] == '"' && value[^1] == '"')
        {
            return value[1..^1];
        }
        if (value.Length >= 2 && value[^1] == '"')
        {
            return value[..^1] + '\\';
        }
        return value;
    }
}
