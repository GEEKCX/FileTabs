using System.IO;

namespace FileTabs.Tests;

public sealed class NekoDropSenderTests
{
    [Fact]
    public void NormalizePaths_KeepsExistingUniqueItemsAndDropsMissing()
    {
        var root = Path.Combine(Path.GetTempPath(), "filetabs-neko-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var file = Path.Combine(root, "report.txt");
            var folder = Path.Combine(root, "资料");
            File.WriteAllText(file, "x");
            Directory.CreateDirectory(folder);

            var result = NekoDropSender.NormalizePaths(new[]
            {
                file,
                file.ToUpperInvariant(),
                folder,
                Path.Combine(root, "missing.txt"),
                "",
                "   ",
            });

            Assert.Equal(new[] { Path.GetFullPath(file), Path.GetFullPath(folder) }, result);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void CreateStartInfo_PutsSendFlagBeforePaths()
    {
        var paths = new[] { @"C:\one.txt", @"C:\two files" };
        var info = NekoDropSender.CreateStartInfo(@"C:\Program Files\nekodrop\nekodrop.exe", paths);

        Assert.False(info.UseShellExecute);
        Assert.Equal(
            new[] { "--send", paths[0], paths[1] },
            info.ArgumentList.ToArray());
    }

    [Fact]
    public void CreateStartInfo_WithoutPaths_StartsNekoDropDirectly()
    {
        var info = NekoDropSender.CreateStartInfo(
            @"C:\Program Files\nekodrop\nekodrop.exe", Array.Empty<string>());

        Assert.False(info.UseShellExecute);
        Assert.Empty(info.ArgumentList);
    }

    [Fact]
    public void FirstExisting_ReturnsFirstMatchingCandidateInOrder()
    {
        var candidates = new[] { "", @"C:\missing.exe", @"C:\second.exe", @"C:\third.exe" };
        var found = NekoDropSender.FirstExisting(
            candidates, candidate => candidate == @"C:\second.exe" || candidate == @"C:\third.exe");

        Assert.Equal(@"C:\second.exe", found);
        Assert.Null(NekoDropSender.FirstExisting(candidates, _ => false));
    }

    [Theory]
    [InlineData("\"C:\\Program Files\\nekodrop\\nekodrop.exe\",0", @"C:\Program Files\nekodrop\nekodrop.exe")]
    [InlineData(@"C:\Program Files\nekodrop\nekodrop.exe,0", @"C:\Program Files\nekodrop\nekodrop.exe")]
    [InlineData(@"C:\Program Files\nekodrop\nekodrop.exe", @"C:\Program Files\nekodrop\nekodrop.exe")]
    [InlineData("", null)]
    [InlineData(null, null)]
    public void ExtractExecutableFromDisplayIcon_StripsQuotesAndIconIndex(
        string? displayIcon, string? expected)
    {
        Assert.Equal(expected, NekoDropSender.ExtractExecutableFromDisplayIcon(displayIcon));
    }

    [Fact]
    public void CandidatesFromUninstallEntry_PrefersDisplayIconThenInstallLocation()
    {
        var candidates = NekoDropSender.CandidatesFromUninstallEntry(
            "\"D:\\Apps\\nekodrop\\nekodrop.exe\",0",
            "E:\\NekoDrop\\").ToArray();

        Assert.Equal(
            new[] { @"D:\Apps\nekodrop\nekodrop.exe", Path.Combine(@"E:\NekoDrop\", "nekodrop.exe") },
            candidates);

        var iconOnly = NekoDropSender.CandidatesFromUninstallEntry(
            @"D:\Apps\nekodrop\nekodrop.ico", null).ToArray();
        Assert.Empty(iconOnly);
    }

    [Fact]
    public void FindExecutable_ReturnsNullOrExistingFile()
    {
        var executable = NekoDropSender.FindExecutable();
        if (executable is not null)
        {
            Assert.True(File.Exists(executable), executable);
        }
    }

    [Fact]
    public void Registry_ExposesNekoDropExtensionAsCustomLauncherWithSendIcon()
    {
        var feature = ExtensionsRegistry.Find("nekodrop-send");

        Assert.NotNull(feature);
        Assert.Equal(ExtensionPresentation.Custom, feature.Presentation);
        Assert.Equal(LucideIconKind.Send, feature.Icon);
        Assert.Null(feature.CreateContent);
    }
}
