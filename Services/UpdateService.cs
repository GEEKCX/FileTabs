using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;

namespace FileTabs;

/// <summary>清单里的一个可下载文件。Sha256 是 64 位十六进制小写。</summary>
public sealed record UpdateAsset(string Url, long Size, string Sha256);

/// <summary>
/// GitHub Releases 静态更新清单（latest.json）。键为资产的逻辑名：
/// installer（Inno Setup 安装包）与 portable（单文件便携版）。
/// </summary>
public sealed record UpdateManifest(
    string Version,
    string? Notes,
    string? Page,
    IReadOnlyDictionary<string, UpdateAsset> Assets);

public enum UpdateCheckOutcome
{
    /// <summary>远端版本更高，且没有被用户跳过。</summary>
    Available,
    /// <summary>已经是最新版本。</summary>
    UpToDate,
    /// <summary>用户点过「跳过此版本」。</summary>
    Skipped,
    /// <summary>网络、HTTP 状态或清单格式问题。调用方只记日志，不弹窗。</summary>
    Failed,
}

public sealed record UpdateCheckResult(
    UpdateCheckOutcome Outcome,
    UpdateManifest? Manifest = null,
    string? Error = null);

/// <summary>下载、校验、启动安装的结果。失败时 Path 为 null。</summary>
public sealed record UpdateDownloadResult(bool Success, string? Path, string? Error);

/// <summary>
/// 应用内更新（PRD 3.3）：GitHub Releases 的 latest.json 版本检查 +
/// 下载后强制 SHA-256 校验，校验不一致绝不执行。
///
/// 网络失败一律是「静默失败」：返回 Failed，调用方写 app.log，不弹错误框。
/// 版本比较、清单解析与哈希校验都是纯函数，单测不需要联网。
/// </summary>
public static class UpdateService
{
    /// <summary>Releases 页面固定下载地址；发布流水线把 latest.json 传到这里。</summary>
    public const string DefaultFeedUrl =
        "https://github.com/GEEKCX/FileTabs/releases/latest/download/latest.json";

    private static readonly HttpClient Http = new()
    {
        Timeout = TimeSpan.FromSeconds(15),
    };

    static UpdateService()
    {
        Http.DefaultRequestHeaders.UserAgent.ParseAdd("FileTabs-UpdateChecker");
    }

    /// <summary>检查更新的 HTTP 超时（PRD 3.3：5 秒）。</summary>
    public static TimeSpan CheckTimeout { get; set; } = TimeSpan.FromSeconds(5);

    /// <summary>
    /// 远端版本是否严格高于当前版本。接受 "2.0.0"、"v2.0.0"、"2.0.0.1"；
    /// 预发布后缀（2.1.0-beta）按同一数字版本处理，不会因为 beta 字样
    /// 被当成新版本反复提示。
    /// </summary>
    public static bool IsNewer(string? currentVersion, string? candidateVersion)
    {
        var current = ParseVersion(currentVersion);
        var candidate = ParseVersion(candidateVersion);
        if (current is null || candidate is null) return false;
        return candidate > current;
    }

    private static Version? ParseVersion(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var value = text.Trim();
        if (value.Length > 0 && (value[0] == 'v' || value[0] == 'V')) value = value[1..];
        var cut = value.IndexOfAny(['-', '+']);
        if (cut >= 0) value = value[..cut];
        var parts = value.Split('.');
        if (parts.Length == 0) return null;
        var numbers = new int[Math.Max(parts.Length, 2)];
        for (var index = 0; index < parts.Length; index++)
        {
            if (!int.TryParse(parts[index], out var number) || number < 0) return null;
            numbers[index] = number;
        }
        return new Version(numbers[0], numbers[1], parts.Length > 2 ? numbers[2] : 0);
    }

    public static bool TryParseManifest(
        string? json,
        out UpdateManifest? manifest,
        out string? error)
    {
        manifest = null;
        error = null;
        if (string.IsNullOrWhiteSpace(json))
        {
            error = "empty manifest";
            return false;
        }

        try
        {
            using var document = JsonDocument.Parse(json);
            if (document.RootElement.ValueKind != JsonValueKind.Object)
            {
                error = "manifest root is not an object";
                return false;
            }

            var root = document.RootElement;
            if (!root.TryGetProperty("version", out var versionElement)
                || versionElement.ValueKind != JsonValueKind.String
                || string.IsNullOrWhiteSpace(versionElement.GetString()))
            {
                error = "manifest has no version";
                return false;
            }

            var assets = new Dictionary<string, UpdateAsset>(StringComparer.OrdinalIgnoreCase);
            if (root.TryGetProperty("assets", out var assetsElement)
                && assetsElement.ValueKind == JsonValueKind.Object)
            {
                foreach (var property in assetsElement.EnumerateObject())
                {
                    if (property.Value.ValueKind != JsonValueKind.Object) continue;
                    var asset = property.Value;
                    var url = asset.TryGetProperty("url", out var urlElement)
                        && urlElement.ValueKind == JsonValueKind.String
                        ? urlElement.GetString()
                        : null;
                    var sha = asset.TryGetProperty("sha256", out var shaElement)
                        && shaElement.ValueKind == JsonValueKind.String
                        ? shaElement.GetString()?.Trim().ToLowerInvariant()
                        : null;
                    if (!IsHttpUrl(url) || !IsSha256Hex(sha)) continue;
                    var size = asset.TryGetProperty("size", out var sizeElement)
                        && sizeElement.TryGetInt64(out var value)
                        ? value
                        : 0;
                    assets[property.Name] = new UpdateAsset(url!, size, sha!);
                }
            }

            manifest = new UpdateManifest(
                versionElement.GetString()!.Trim(),
                ReadString(root, "notes"),
                ReadString(root, "page"),
                assets);
            return true;
        }
        catch (JsonException ex)
        {
            error = "invalid JSON: " + ex.Message;
            return false;
        }
    }

    private static string? ReadString(JsonElement element, string name)
        => element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    private static bool IsHttpUrl(string? url)
        => Uri.TryCreate(url, UriKind.Absolute, out var uri)
           && (uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == Uri.UriSchemeHttp);

    private static bool IsSha256Hex(string? value)
        => value is { Length: 64 } && value.All(Uri.IsHexDigit);

    /// <summary>下载哪一份：安装版优先，没装过就用便携版。</summary>
    public static string? PickAssetKey(UpdateManifest manifest, bool preferInstaller)
    {
        var first = preferInstaller ? "installer" : "portable";
        var second = preferInstaller ? "portable" : "installer";
        if (manifest.Assets.ContainsKey(first)) return first;
        if (manifest.Assets.ContainsKey(second)) return second;
        return manifest.Assets.Keys.FirstOrDefault();
    }

    /// <summary>文件内容的 SHA-256（小写十六进制）。</summary>
    public static string ComputeSha256(string filePath)
    {
        using var stream = File.OpenRead(filePath);
        return Convert.ToHexStringLower(SHA256.HashData(stream));
    }

    /// <summary>校验文件哈希；expected 不是 64 位十六进制时直接视为不匹配。</summary>
    public static bool Sha256Matches(string filePath, string? expectedHex)
    {
        if (!IsSha256Hex(expectedHex) || !File.Exists(filePath)) return false;
        try
        {
            var actual = ComputeSha256(filePath);
            return CryptographicOperations.FixedTimeEquals(
                System.Text.Encoding.ASCII.GetBytes(actual),
                // 清单里的哈希可能来自大小写不同的工具（PowerShell 输出大写）。
                System.Text.Encoding.ASCII.GetBytes(expectedHex!.ToLowerInvariant()));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>
    /// 拉取并解析清单。任何失败都收敛成 Failed + Error，绝不抛出：
    /// 后台静默检查不应该让网络问题变成崩溃或弹窗。
    /// </summary>
    public static async Task<UpdateCheckResult> CheckAsync(
        string feedUrl,
        string currentVersion,
        string? skippedVersion,
        CancellationToken cancellationToken)
    {
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(CheckTimeout);
            using var response = await Http.GetAsync(
                feedUrl, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
            if (!response.IsSuccessStatusCode)
            {
                return new UpdateCheckResult(
                    UpdateCheckOutcome.Failed,
                    Error: $"HTTP {(int)response.StatusCode}");
            }
            var json = await response.Content.ReadAsStringAsync(timeout.Token);
            if (!TryParseManifest(json, out var manifest, out var error))
            {
                return new UpdateCheckResult(UpdateCheckOutcome.Failed, Error: error);
            }
            if (!IsNewer(currentVersion, manifest!.Version))
            {
                return new UpdateCheckResult(UpdateCheckOutcome.UpToDate, manifest);
            }
            if (skippedVersion is not null
                && string.Equals(NormalizeVersionText(skippedVersion),
                    NormalizeVersionText(manifest.Version),
                    StringComparison.OrdinalIgnoreCase))
            {
                return new UpdateCheckResult(UpdateCheckOutcome.Skipped, manifest);
            }
            return new UpdateCheckResult(UpdateCheckOutcome.Available, manifest);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return new UpdateCheckResult(UpdateCheckOutcome.Failed, Error: "cancelled");
        }
        catch (OperationCanceledException)
        {
            return new UpdateCheckResult(UpdateCheckOutcome.Failed, Error: "timeout");
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException)
        {
            return new UpdateCheckResult(UpdateCheckOutcome.Failed, Error: ex.Message);
        }
    }

    private static string NormalizeVersionText(string text)
    {
        var value = text.Trim();
        return value.Length > 0 && (value[0] == 'v' || value[0] == 'V') ? value[1..] : value;
    }

    /// <summary>
    /// 流式下载到 targetDirectory，边下边算哈希。哈希不一致时删除临时
    /// 文件并返回失败——绝不能把未校验的文件交给安装程序。
    /// </summary>
    public static Task<UpdateDownloadResult> DownloadAsync(
        UpdateAsset asset,
        string targetDirectory,
        string fileName,
        IProgress<double>? progress,
        CancellationToken cancellationToken)
        => DownloadAsync(Http, asset, targetDirectory, fileName, progress, cancellationToken);

    /// <summary>
    /// 可注入 HttpClient 的内部重载，仅用于单测。生产路径走上面的公开重载。
    /// </summary>
    internal static async Task<UpdateDownloadResult> DownloadAsync(
        HttpClient client,
        UpdateAsset asset,
        string targetDirectory,
        string fileName,
        IProgress<double>? progress,
        CancellationToken cancellationToken)
    {
        // 远端 Version 可能含路径分隔符，必须先挡住穿越再拼路径。
        if (string.IsNullOrWhiteSpace(fileName)
            || Path.GetFileName(fileName) != fileName
            || Path.IsPathRooted(fileName))
        {
            return new UpdateDownloadResult(false, null, "invalid file name");
        }

        var root = Path.GetFullPath(targetDirectory);
        var rootWithSeparator = root.TrimEnd(Path.DirectorySeparatorChar,
            Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
        string? path = null;
        try
        {
            Directory.CreateDirectory(root);
            path = Path.GetFullPath(Path.Combine(root, fileName));
            if (!path.StartsWith(rootWithSeparator, StringComparison.OrdinalIgnoreCase))
            {
                return new UpdateDownloadResult(false, null, "file escaped target directory");
            }

            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromMinutes(10));
            using var response = await client.GetAsync(
                asset.Url, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
            if (!response.IsSuccessStatusCode)
            {
                return new UpdateDownloadResult(false, null, $"HTTP {(int)response.StatusCode}");
            }

            var total = response.Content.Headers.ContentLength ?? asset.Size;
            await using (var source = await response.Content.ReadAsStreamAsync(timeout.Token))
            await using (var destination = new FileStream(
                path, FileMode.Create, FileAccess.Write, FileShare.None, 81920, useAsync: true))
            using (var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256))
            {
                var buffer = new byte[81920];
                long read = 0;
                int count;
                while ((count = await source.ReadAsync(buffer, timeout.Token)) > 0)
                {
                    await destination.WriteAsync(buffer.AsMemory(0, count), timeout.Token);
                    hash.AppendData(buffer, 0, count);
                    read += count;
                    if (total > 0) progress?.Report((double)read / total);
                }

                var actual = Convert.ToHexStringLower(hash.GetHashAndReset());
                if (!CryptographicOperations.FixedTimeEquals(
                        System.Text.Encoding.ASCII.GetBytes(actual),
                        System.Text.Encoding.ASCII.GetBytes(asset.Sha256.ToLowerInvariant())))
                {
                    destination.Close();
                    TryDelete(path);
                    return new UpdateDownloadResult(
                        false, null, "SHA-256 mismatch; the download was deleted");
                }
            }

            return new UpdateDownloadResult(true, path, null);
        }
        catch (OperationCanceledException)
        {
            if (path is not null) TryDelete(path);
            return new UpdateDownloadResult(false, null, "cancelled");
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException
            or UnauthorizedAccessException)
        {
            if (path is not null) TryDelete(path);
            return new UpdateDownloadResult(false, null, ex.Message);
        }
    }

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // 临时目录清理失败不影响校验结论。
        }
    }

    /// <summary>启动安装包 / 打开便携版所在目录。返回是否成功拉起。</summary>
    public static bool TryLaunch(string path)
    {
        try
        {
            Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
            return true;
        }
        catch (Exception ex)
        {
            AppStorage.Log($"update launch failed: {ex.GetType().Name}: {ex.Message}");
            return false;
        }
    }

    /// <summary>下载目录：%TEMP%\FileTabs-Update。</summary>
    public static string DownloadDirectory
        => Path.Combine(Path.GetTempPath(), "FileTabs-Update");

    /// <summary>当前程序集版本（三段），用于显示与比较。</summary>
    public static string CurrentVersion
        => typeof(UpdateService).Assembly.GetName().Version is { } version
            ? version.ToString(3)
            : "0.0.0";
}
