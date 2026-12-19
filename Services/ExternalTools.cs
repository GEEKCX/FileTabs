using System.IO;
using System.Security;
using Microsoft.Win32;

namespace FileTabs;

/// <summary>
/// 系统集成里的「外部工具」：检测本机是否安装了 Everything 与 NekoDrop，
/// 供设置页显示状态和下载引导。FileTabs 不负责安装这两个工具。
/// </summary>
public static class ExternalTools
{
    public const string EverythingDownloadUrl = "https://www.voidtools.com/downloads/";

    public enum EverythingPresence
    {
        Running,
        InstalledNotRunning,
        NotFound,
    }

    public sealed record ToolStatus(string Hint, bool ShowDownload);

    /// <summary>
    /// Everything 同时有三种状态：SDK 能 IPC 通（运行中）、找到可执行文件但
    /// 没运行、完全没检测到。Everything 未运行不影响 FileTabs，搜索会回退本地。
    /// </summary>
    public static EverythingPresence DetectEverything()
    {
        if (EverythingClient.IsAvailable()) return EverythingPresence.Running;
        return FindEverythingExecutable() is not null
            ? EverythingPresence.InstalledNotRunning
            : EverythingPresence.NotFound;
    }

    public static string? FindEverythingExecutable()
        => NekoDropSender.FirstExisting(
            RegistryCandidates()
                .Concat(CommonCandidates())
                .Concat(PathCandidates()),
            File.Exists);

    public static ToolStatus GetEverythingStatus(EverythingPresence presence)
        => presence switch
        {
            EverythingPresence.Running => new ToolStatus(
                "运行中：全盘索引搜索已启用。", false),
            EverythingPresence.InstalledNotRunning => new ToolStatus(
                "已安装但未运行：启动 Everything 后即可使用全盘索引搜索；未运行时自动回退本地目录搜索。", false),
            _ => new ToolStatus(
                "未检测到本机安装或运行：当前使用本地目录搜索；安装并运行 Everything 后可使用全盘索引。", true),
        };

    public static ToolStatus GetNekoDropStatus(string? executablePath)
        => executablePath is null
            ? new ToolStatus(
                "未检测到本机安装；「NekoDrop 互传」扩展需先安装 NekoDrop，或点击右侧打开下载页。", true)
            : new ToolStatus(
                $"已检测到本机安装：{executablePath}", false);

    /// <summary>
    /// 从卸载项的 DisplayIcon / InstallLocation 推导 Everything.exe 候选路径。
    /// 便携版没有卸载项，会走常见目录与 PATH 探测。
    /// </summary>
    internal static IEnumerable<string> CandidatesFromUninstallEntry(
        string? displayIcon, string? installLocation)
    {
        var iconPath = NekoDropSender.ExtractExecutableFromDisplayIcon(displayIcon);
        if (iconPath is not null
            && iconPath.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
        {
            yield return iconPath;
        }
        if (!string.IsNullOrWhiteSpace(installLocation))
        {
            yield return Path.Combine(
                installLocation.Trim().Trim('"'), "Everything.exe");
        }
    }

    private static IEnumerable<string> RegistryCandidates()
    {
        var candidates = new List<string>();
        CollectUninstallCandidates(
            Registry.LocalMachine,
            @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall",
            candidates);
        CollectUninstallCandidates(
            Registry.LocalMachine,
            @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall",
            candidates);
        CollectUninstallCandidates(
            Registry.CurrentUser,
            @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall",
            candidates);
        CollectAppPathCandidate(Registry.LocalMachine, candidates);
        CollectAppPathCandidate(Registry.CurrentUser, candidates);
        return candidates;
    }

    private static void CollectUninstallCandidates(
        RegistryKey root, string uninstallSubKey, List<string> candidates)
    {
        try
        {
            using var baseKey = root.OpenSubKey(uninstallSubKey);
            if (baseKey is null) return;
            foreach (var name in baseKey.GetSubKeyNames())
            {
                try
                {
                    using var entry = baseKey.OpenSubKey(name);
                    if (entry is null) continue;
                    var displayName = entry.GetValue("DisplayName") as string;
                    if (string.IsNullOrWhiteSpace(displayName)
                        || !displayName.StartsWith("Everything", StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }
                    // 有 Publisher 时必须是 voidtools，避免把同名软件误认成 Everything。
                    if (entry.GetValue("Publisher") is string publisher
                        && !publisher.Contains("voidtools", StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }
                    candidates.AddRange(CandidatesFromUninstallEntry(
                        entry.GetValue("DisplayIcon") as string,
                        entry.GetValue("InstallLocation") as string));
                }
                catch (Exception ex) when (ex is SecurityException
                    or UnauthorizedAccessException or IOException)
                {
                    // 个别卸载项不可读时跳过即可。
                }
            }
        }
        catch (Exception ex) when (ex is SecurityException or UnauthorizedAccessException
            or IOException)
        {
            // 缺少该注册表分支不影响其它候选来源。
        }
    }

    private static void CollectAppPathCandidate(RegistryKey root, List<string> candidates)
    {
        try
        {
            using var key = root.OpenSubKey(
                @"SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths\Everything.exe");
            if (key?.GetValue(null) is string path && !string.IsNullOrWhiteSpace(path))
            {
                candidates.Add(path.Trim().Trim('"'));
            }
        }
        catch (Exception ex) when (ex is SecurityException or UnauthorizedAccessException
            or IOException)
        {
            // App Paths 只是补充来源。
        }
    }

    private static IEnumerable<string> CommonCandidates()
    {
        var roots = new List<string>();
        var programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        if (!string.IsNullOrEmpty(programFiles)) roots.Add(programFiles);
        var programFilesX86 =
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
        if (!string.IsNullOrEmpty(programFilesX86)) roots.Add(programFilesX86);
        var localPrograms = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Programs");
        if (!string.IsNullOrWhiteSpace(localPrograms)) roots.Add(localPrograms);

        foreach (var root in roots)
        {
            yield return Path.Combine(root, "Everything", "Everything.exe");
        }
    }

    private static IEnumerable<string> PathCandidates()
    {
        var pathVariable = Environment.GetEnvironmentVariable("PATH");
        if (string.IsNullOrEmpty(pathVariable)) yield break;
        foreach (var entry in pathVariable.Split(
                     Path.PathSeparator,
                     StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            string candidate;
            try
            {
                candidate = Path.Combine(entry.Trim('"'), "Everything.exe");
            }
            catch (ArgumentException)
            {
                continue;
            }
            yield return candidate;
        }
    }
}
