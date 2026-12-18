using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Security;
using Microsoft.Win32;

namespace FileTabs;

/// <summary>
/// 定位本机安装的 NekoDrop 并通过 <c>nekodrop.exe --send &lt;路径…&gt;</c>
/// 把文件交给它发送；没有选中文件时直接启动 <c>nekodrop.exe</c>。
/// FileTabs 只做入口，协议和无线网卡都留在 NekoDrop 里。
/// </summary>
public static class NekoDropSender
{
    public const string ReleasesUrl = "https://github.com/zheznanohana/nekodrop/releases/latest";

    public sealed record SendResult(bool Success, string Message, string? ExecutablePath);

    /// <summary>
    /// 过滤掉空值、不存在项和重复路径（忽略大小写）；返回规范化的完整路径。
    /// NekoDrop 自己也会按 exists() 过滤参数，这里提前做是为了给界面一个诚实的结果。
    /// </summary>
    public static IReadOnlyList<string> NormalizePaths(IEnumerable<string> paths)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var result = new List<string>();
        foreach (var raw in paths)
        {
            if (string.IsNullOrWhiteSpace(raw)) continue;
            string fullPath;
            try
            {
                fullPath = Path.GetFullPath(raw);
            }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException
                or PathTooLongException or SecurityException)
            {
                continue;
            }
            if (!File.Exists(fullPath) && !Directory.Exists(fullPath)) continue;
            if (seen.Add(fullPath)) result.Add(fullPath);
        }
        return result;
    }

    /// <summary>
    /// 构造启动参数：有路径时 <c>--send</c> 必须排在路径前面；没有路径时不带参数，
    /// 只打开 NekoDrop 主界面。
    /// </summary>
    public static ProcessStartInfo CreateStartInfo(
        string executablePath, IReadOnlyList<string> paths)
    {
        var info = new ProcessStartInfo(executablePath)
        {
            UseShellExecute = false,
        };
        if (paths.Count > 0)
        {
            info.ArgumentList.Add("--send");
            foreach (var path in paths)
            {
                info.ArgumentList.Add(path);
            }
        }
        return info;
    }

    /// <summary>
    /// 按可信度从高到低查找 nekodrop.exe：运行中的进程 → 卸载注册表 →
    /// App Paths → 常见安装目录 → PATH。找不到返回 null。
    /// </summary>
    public static string? FindExecutable()
        => FirstExisting(
            RunningProcessCandidates()
                .Concat(RegistryCandidates())
                .Concat(CommonCandidates())
                .Concat(PathCandidates()),
            File.Exists);

    public static SendResult Launch(IEnumerable<string> paths)
    {
        var normalized = NormalizePaths(paths);
        var executable = FindExecutable();
        if (executable is null)
        {
            AppStorage.Log("NekoDrop launch: executable not found.");
            return new SendResult(false, "未找到 NekoDrop，请先安装后再使用。", null);
        }

        try
        {
            using var process = Process.Start(CreateStartInfo(executable, normalized));
            if (normalized.Count > 0)
            {
                AppStorage.Log(
                    $"NekoDrop launch: launched with {normalized.Count} item(s) via {executable}.");
                return new SendResult(
                    true,
                    $"已启动 NekoDrop 并提交 {normalized.Count} 项，请在 NekoDrop 窗口选择接收设备。",
                    executable);
            }
            AppStorage.Log($"NekoDrop launch: launched without files via {executable}.");
            return new SendResult(true, "已启动 NekoDrop。", executable);
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException
            or IOException)
        {
            AppStorage.Log($"NekoDrop launch: failed to start {executable}: {ex.Message}");
            return new SendResult(false, $"启动 NekoDrop 失败：{ex.Message}", executable);
        }
    }

    public static bool OpenReleasesPage(out string? error)
    {
        try
        {
            using var _ = Process.Start(new ProcessStartInfo(ReleasesUrl)
            {
                UseShellExecute = true,
            });
            error = null;
            return true;
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException
            or IOException)
        {
            AppStorage.Log($"NekoDrop download page: failed to open: {ex.Message}");
            error = ex.Message;
            return false;
        }
    }

    internal static string? FirstExisting(
        IEnumerable<string> candidates, Func<string, bool> fileExists)
    {
        foreach (var candidate in candidates)
        {
            if (string.IsNullOrWhiteSpace(candidate)) continue;
            try
            {
                if (fileExists(candidate)) return candidate;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException
                or ArgumentException or NotSupportedException)
            {
                // 探测单个候选失败不影响后面的候选。
            }
        }
        return null;
    }

    /// <summary>
    /// 从卸载项的 DisplayIcon 取出可执行文件路径。
    /// Inno Setup 会写成 <c>"C:\...\nekodrop.exe",0</c> 或 <c>C:\...\nekodrop.exe,0</c>。
    /// </summary>
    internal static string? ExtractExecutableFromDisplayIcon(string? displayIcon)
    {
        if (string.IsNullOrWhiteSpace(displayIcon)) return null;
        var text = displayIcon.Trim();
        if (text.StartsWith('"'))
        {
            var end = text.IndexOf('"', 1);
            text = end > 1 ? text[1..end] : text.Trim('"');
        }
        else
        {
            var comma = text.LastIndexOf(',');
            if (comma > 0 && int.TryParse(text[(comma + 1)..].Trim(), out _))
            {
                text = text[..comma].Trim();
            }
        }
        return text.Length == 0 ? null : text;
    }

    internal static IEnumerable<string> CandidatesFromUninstallEntry(
        string? displayIcon, string? installLocation)
    {
        var iconPath = ExtractExecutableFromDisplayIcon(displayIcon);
        if (iconPath is not null && iconPath.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
        {
            yield return iconPath;
        }
        if (!string.IsNullOrWhiteSpace(installLocation))
        {
            yield return Path.Combine(
                installLocation.Trim().Trim('"'), "nekodrop.exe");
        }
    }

    private static IEnumerable<string> RunningProcessCandidates()
    {
        var result = new List<string>();
        try
        {
            foreach (var process in Process.GetProcessesByName("nekodrop"))
            {
                try
                {
                    if (process.MainModule?.FileName is { Length: > 0 } path)
                    {
                        result.Add(path);
                    }
                }
                catch (Exception ex) when (ex is Win32Exception or InvalidOperationException
                    or NotSupportedException)
                {
                    // 提升权限运行的进程可能读不到 MainModule；继续用其它候选。
                }
                finally
                {
                    process.Dispose();
                }
            }
        }
        catch (Exception ex) when (ex is InvalidOperationException or NotSupportedException
            or Win32Exception)
        {
            // 进程枚举失败时直接退回注册表与目录探测。
        }
        return result;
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
                    if (entry?.GetValue("DisplayName") is not string displayName
                        || !displayName.Contains("nekodrop", StringComparison.OrdinalIgnoreCase))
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
                @"SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths\nekodrop.exe");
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
            yield return Path.Combine(root, "nekodrop", "nekodrop.exe");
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
                candidate = Path.Combine(entry.Trim('"'), "nekodrop.exe");
            }
            catch (ArgumentException)
            {
                continue;
            }
            yield return candidate;
        }
    }
}
