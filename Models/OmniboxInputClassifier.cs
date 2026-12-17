using System.IO;

namespace FileTabs;

/// <summary>统一 Omnibox 对一次输入判定的意图。</summary>
public enum OmniboxIntent
{
    /// <summary>空输入：什么都不执行。</summary>
    None,
    /// <summary>路径形态：导航到目标目录，目标是文件时打开它。</summary>
    Navigate,
    /// <summary>以 &gt; 开头：在命令面板的动作里过滤并执行。</summary>
    Command,
    /// <summary>普通关键词：Everything 在线走全盘搜索，离线回退本地递归搜索。</summary>
    Search,
}

/// <summary>
/// 判定结果。Argument 按意图解释：Navigate 是可直接交给导航的路径
/// （已去引号、展开环境变量、相对路径已补全），Command 是过滤词，
/// Search 是关键词原文。
/// </summary>
public sealed record OmniboxDecision(OmniboxIntent Intent, string Argument)
{
    public static readonly OmniboxDecision Empty = new(OmniboxIntent.None, string.Empty);
}

/// <summary>
/// Omnibox 输入的意图分类：路径 / &gt; 命令 / 搜索词。纯函数，不碰窗口，
/// 也不访问文件系统——"当前目录下是否存在同名条目"由调用方以委托注入，
/// 这样单测不需要真实目录。
///
/// 判定顺序（先命中先赢）：
/// 1. 空白 → None；以 &gt; 开头 → Command。
/// 2. 显式路径语法 → Navigate，不论目标是否存在：
///    盘符（C:\、D:/x、C:）、UNC（\\server\share）、Shell 命名空间
///    （::{GUID}、shell:Downloads）、以分隔符开头（\Windows）、相对前缀（.\、..\）。
///    输错了路径的人要看到的是"路径不存在"，而不是被拉去搜索一个带反斜杠的词。
/// 3. 普通文本恰好像是当前目录下的条目（相对子目录或文件）→ Navigate。
/// 4. 其余一律是搜索词——文件名里不可能出现 \ 或 /，但 Everything 的路径
///    匹配与本地递归搜索都能用到带分隔符的关键词，所以不存在的 a/b 仍按搜索处理。
/// </summary>
public static class OmniboxInputClassifier
{
    private enum PathShape
    {
        Plain,
        Drive,
        Unc,
        ShellNamespace,
        Rooted,
        DotPrefix,
    }

    public static OmniboxDecision Classify(
        string? text,
        string? currentDirectory = null,
        Func<string, bool>? pathExists = null)
    {
        var raw = (text ?? string.Empty).Trim();
        if (raw.Length == 0) return OmniboxDecision.Empty;

        if (raw[0] == '>')
        {
            return new OmniboxDecision(OmniboxIntent.Command, raw[1..].Trim());
        }

        var expanded = Environment.ExpandEnvironmentVariables(Unquote(raw)).Trim();
        if (expanded.Length == 0) return OmniboxDecision.Empty;

        switch (ShapeOf(expanded))
        {
            case PathShape.Drive:
                // "C:" 单独输入按盘符根处理；GetFullPath 会给出该盘的"当前目录"，
                // 那是 Win32 的遗留语义，不是用户在地址栏里想表达的意思。
                return new OmniboxDecision(OmniboxIntent.Navigate, expanded.Length == 2
                    ? expanded + Path.DirectorySeparatorChar
                    : expanded);
            case PathShape.Unc:
            case PathShape.ShellNamespace:
                return new OmniboxDecision(OmniboxIntent.Navigate, expanded);
            case PathShape.Rooted:
            case PathShape.DotPrefix:
                return new OmniboxDecision(OmniboxIntent.Navigate, Resolve(expanded, currentDirectory));
        }

        if (pathExists is not null && TryCombine(currentDirectory, expanded) is { } candidate
            && pathExists(candidate))
        {
            return new OmniboxDecision(OmniboxIntent.Navigate, candidate);
        }

        return new OmniboxDecision(OmniboxIntent.Search, raw);
    }

    private static PathShape ShapeOf(string text)
    {
        if (text.Length >= 2 && char.IsAsciiLetter(text[0]) && text[1] == ':') return PathShape.Drive;
        if (text.StartsWith(@"\\", StringComparison.Ordinal)
            || text.StartsWith("//", StringComparison.Ordinal)) return PathShape.Unc;
        if (text.StartsWith("::", StringComparison.Ordinal)
            || text.StartsWith("shell:", StringComparison.OrdinalIgnoreCase)) return PathShape.ShellNamespace;
        if (text[0] == Path.DirectorySeparatorChar || text[0] == Path.AltDirectorySeparatorChar)
        {
            return PathShape.Rooted;
        }
        if (text.StartsWith(@".\", StringComparison.Ordinal)
            || text.StartsWith("./", StringComparison.Ordinal)
            || text.StartsWith(@"..\", StringComparison.Ordinal)
            || text.StartsWith("../", StringComparison.Ordinal)) return PathShape.DotPrefix;
        return PathShape.Plain;
    }

    /// <summary>
    /// 把"以分隔符开头"与".\ ..\"两种相对写法补成绝对路径。当前目录不是
    /// 文件系统路径（"此电脑"这类 Shell 位置）或未知时不去猜，原样返回；
    /// 补不出来也一样，交给导航去报"路径不存在"。
    /// </summary>
    private static string Resolve(string expanded, string? currentDirectory)
    {
        try
        {
            if (!IsFileSystemPath(currentDirectory)) return expanded;
            var current = Path.GetFullPath(currentDirectory!);
            if (expanded[0] == Path.DirectorySeparatorChar
                || expanded[0] == Path.AltDirectorySeparatorChar)
            {
                // "\Windows"：相对当前盘符根，而不是相对当前目录。Combine 遇到
                // 以分隔符开头的第二段会丢掉第一段，所以先剥掉开头那个分隔符。
                var driveRoot = Path.GetPathRoot(current);
                if (string.IsNullOrEmpty(driveRoot)) return expanded;
                current = driveRoot!;
                expanded = expanded.TrimStart(
                    Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                // 只输入一个 "\" 或 "/" 时，剥掉开头分隔符后什么都不剩；
                // 它表示的就是当前盘符根。不提前返回的话下面 KeepDirectoryShape
                // 会访问空串末尾而抛 IndexOutOfRangeException。
                if (expanded.Length == 0) return driveRoot;
            }
            return KeepDirectoryShape(expanded, Path.GetFullPath(Path.Combine(current, expanded)));
        }
        catch (Exception ex) when (IsPathFailure(ex))
        {
            return expanded;
        }
    }

    // 用户以分隔符结尾表示"这是个目录"；GetFullPath 会去掉它，导航到
    // "C:\Windows" 与 "C:\Windows\" 等价，但面包屑与标签标题的形态不同。
    private static string KeepDirectoryShape(string expanded, string resolved)
        => IsSeparator(expanded[^1]) && !IsSeparator(resolved[^1])
            ? resolved + Path.DirectorySeparatorChar
            : resolved;

    private static bool IsSeparator(char value)
        => value == Path.DirectorySeparatorChar || value == Path.AltDirectorySeparatorChar;

    /// <summary>只有带盘符根或 UNC 根的目录才能作为相对路径的基准。</summary>
    private static bool IsFileSystemPath(string? directory)
        => !string.IsNullOrWhiteSpace(directory) && Path.IsPathFullyQualified(directory);

    private static string? TryCombine(string? currentDirectory, string name)
    {
        if (!IsFileSystemPath(currentDirectory) || name.Length == 0) return null;
        try
        {
            return Path.GetFullPath(Path.Combine(currentDirectory!, name));
        }
        catch (Exception ex) when (IsPathFailure(ex))
        {
            return null;
        }
    }

    // 非法字符、过长、Shell 位置都会在这里以不同异常浮出来；它们都只是
    // "这不是一条能补全的路径"，不是错误。
    private static bool IsPathFailure(Exception ex)
        => ex is ArgumentException or IOException or NotSupportedException
            or System.Security.SecurityException;

    /// <summary>去掉整对包裹的引号；只有一边引号或引号在中间的原样保留。</summary>
    private static string Unquote(string text)
        => text.Length >= 2 && text[0] == '"' && text[^1] == '"' ? text[1..^1] : text;
}
