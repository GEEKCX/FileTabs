namespace FileTabs;

/// <summary>
/// 面向用户的失败文案。标题必须是中文，正文必须带上路径或项目，
/// 系统原文只作为可展开的详细信息，不作为唯一内容。
/// </summary>
public static class UserFacingErrors
{
    public const string NavigateFailedTitle = "无法打开位置";
    public const string CopyPathFailedTitle = "复制路径失败";
    public const string OpenSearchResultFailedTitle = "无法打开搜索结果";

    public static string NavigateFailedBody(string path)
        => $"无法打开“{path}”。该位置可能不存在、已被移动，或网络连接不可用。";

    public static string CopyPathFailedBody()
        => "无法把路径复制到剪贴板，请稍后重试。";

    public static string OpenSearchResultFailedBody(string path)
        => $"无法打开“{path}”。该项目可能已被移动或删除。";

    public static string FileOperationFailedBody(string failureTitle, string? destination, string systemMessage)
    {
        var target = string.IsNullOrWhiteSpace(destination)
            ? string.Empty
            : $"无法完成到“{destination}”的操作。";
        if (string.IsNullOrWhiteSpace(target))
        {
            return string.IsNullOrWhiteSpace(systemMessage)
                ? failureTitle + "。"
                : systemMessage;
        }

        return string.IsNullOrWhiteSpace(systemMessage)
            ? target
            : target + " " + systemMessage;
    }

    public static string UnavailablePathHint(string path)
        => $"“{path}”暂时不可用，已显示此电脑。下次启动会再次尝试打开原位置。";
}

public enum NavigateFailureAction
{
    Close,
    Retry,
    OpenThisPc,
    Remove,
}
