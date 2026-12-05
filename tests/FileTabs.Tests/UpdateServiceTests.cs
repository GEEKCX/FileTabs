using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;

namespace FileTabs.Tests;

/// <summary>
/// UpdateService 的纯逻辑：版本比较、清单解析、资产选择与 SHA-256 校验。
/// 网络路径（CheckAsync / DownloadAsync）不在这里覆盖。
/// </summary>
public sealed class UpdateServiceTests
{
    [Theory]
    [InlineData("1.6.1", "2.0.0", true)]
    [InlineData("1.6.1", "1.6.2", true)]
    [InlineData("1.6.1", "1.6.10", true)]
    [InlineData("1.6.1", "v1.7.0", true)]
    [InlineData("2.0.0", "2.0.0", false)]
    [InlineData("2.0.0", "v2.0.0", false)]
    [InlineData("2.0.0", "1.9.9", false)]
    [InlineData("2.0.0", "2.0.0-beta", false)]
    [InlineData("", "2.0.0", false)]
    [InlineData("1.6.1", null, false)]
    [InlineData("1.6.1", "latest", false)]
    public void IsNewer_ComparesDottedVersions(string current, string? candidate, bool expected)
        => Assert.Equal(expected, UpdateService.IsNewer(current, candidate));

    private const string ValidManifest = """
        {
          "version": "2.0.0",
          "notes": "Initial v2 release",
          "page": "https://github.com/GEEKCX/FileTabs/releases/tag/v2.0.0",
          "assets": {
            "installer": {
              "url": "https://github.com/GEEKCX/FileTabs/releases/download/v2.0.0/FileTabs-2.0.0-setup.exe",
              "size": 54000000,
              "sha256": "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa"
            },
            "portable": {
              "url": "https://github.com/GEEKCX/FileTabs/releases/download/v2.0.0/FileTabs-2.0.0-win-x64.exe",
              "size": 42000000,
              "sha256": "bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb"
            }
          }
        }
        """;

    [Fact]
    public void TryParseManifest_ReadsVersionNotesAndAssets()
    {
        Assert.True(UpdateService.TryParseManifest(
            ValidManifest, out var manifest, out var error), error);

        Assert.NotNull(manifest);
        Assert.Equal("2.0.0", manifest!.Version);
        Assert.Equal("Initial v2 release", manifest.Notes);
        Assert.Equal(2, manifest.Assets.Count);
        Assert.Equal(54000000, manifest.Assets["installer"].Size);
        Assert.StartsWith("https://github.com/", manifest.Assets["portable"].Url);
    }

    [Theory]
    [InlineData("")]
    [InlineData("not json")]
    [InlineData("[]")]
    [InlineData("{\"assets\":{}}")]
    [InlineData("{\"version\":\"  \"}")]
    public void TryParseManifest_RejectsIncompleteDocuments(string json)
        => Assert.False(UpdateService.TryParseManifest(json, out _, out _));

    [Fact]
    public void TryParseManifest_DropsAssetsWithoutUsableUrlOrHash()
    {
        const string json = """
            {
              "version": "2.0.0",
              "assets": {
                "installer": { "url": "file:///C:/tmp/x.exe", "sha256": "cccccccccccccccccccccccccccccccccccccccccccccccccccccccccccccccc" },
                "broken": { "url": "https://example.com/x.exe", "sha256": "xyz" }
              }
            }
            """;

        Assert.True(UpdateService.TryParseManifest(json, out var manifest, out _));
        Assert.Empty(manifest!.Assets);
    }

    [Fact]
    public void PickAssetKey_PrefersInstallerThenFallsBack()
    {
        Assert.True(UpdateService.TryParseManifest(ValidManifest, out var manifest, out _));
        Assert.Equal("installer", UpdateService.PickAssetKey(manifest!, preferInstaller: true));
        Assert.Equal("portable", UpdateService.PickAssetKey(manifest!, preferInstaller: false));

        var portableOnly = new UpdateManifest(
            "2.0.0", null, null,
            new Dictionary<string, UpdateAsset>
            {
                ["portable"] = new("https://example.com/a.exe", 1,
                    new string('a', 64)),
            });
        Assert.Equal("portable",
            UpdateService.PickAssetKey(portableOnly, preferInstaller: true));
        Assert.Null(UpdateService.PickAssetKey(
            new UpdateManifest("2.0.0", null, null,
                new Dictionary<string, UpdateAsset>()), preferInstaller: true));
    }

    [Fact]
    public void Sha256Matches_AcceptsOnlyTheExactDigest()
    {
        var directory = Path.Combine(Path.GetTempPath(), "FileTabs.Tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        var file = Path.Combine(directory, "payload.bin");
        try
        {
            File.WriteAllText(file, "hello");
            // 已知的 SHA-256("hello")。
            const string digest = "2cf24dba5fb0a30e26e83b2ac5b9e29e1b161e5c1fa7425e73043362938b9824";

            Assert.Equal(digest, UpdateService.ComputeSha256(file));
            Assert.True(UpdateService.Sha256Matches(file, digest));
            Assert.True(UpdateService.Sha256Matches(file, digest.ToUpperInvariant()));

            File.AppendAllText(file, "!");
            Assert.False(UpdateService.Sha256Matches(file, digest));
            Assert.False(UpdateService.Sha256Matches(file, "not-a-digest"));
            Assert.False(UpdateService.Sha256Matches(
                Path.Combine(directory, "missing.bin"), digest));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    /// <summary>返回固定字节内容的最小 Handler，用于给 DownloadAsync 注入假网络响应。</summary>
    private sealed class StubHandler(byte[] content) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken)
            => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(content),
            });
    }

    [Fact]
    public async Task DownloadAsync_WrongHash_DeletesFileAndFails()
    {
        var directory = Path.Combine(Path.GetTempPath(), "FileTabs.Tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        var fileName = "FileTabs-2.0.0-win-x64.exe";
        var expectedPath = Path.Combine(directory, fileName);
        using var client = new HttpClient(new StubHandler(Encoding.UTF8.GetBytes("payload")));
        var asset = new UpdateAsset(
            "https://example.com/x.exe", 7, new string('a', 64)); // 故意给错误哈希。
        try
        {
            var result = await UpdateService.DownloadAsync(
                client, asset, directory, fileName, null, CancellationToken.None);

            Assert.False(result.Success);
            Assert.Null(result.Path);
            Assert.False(File.Exists(expectedPath)); // 临时文件必须已被删除。
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }
}
