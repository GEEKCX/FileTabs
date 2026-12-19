using System.IO;

namespace FileTabs.Tests;

public sealed class ExternalToolsTests
{
    [Fact]
    public void GetEverythingStatus_OnlyOffersDownloadWhenNotDetected()
    {
        var running = ExternalTools.GetEverythingStatus(ExternalTools.EverythingPresence.Running);
        var installed = ExternalTools.GetEverythingStatus(
            ExternalTools.EverythingPresence.InstalledNotRunning);
        var missing = ExternalTools.GetEverythingStatus(ExternalTools.EverythingPresence.NotFound);

        Assert.False(running.ShowDownload);
        Assert.Contains("运行中", running.Hint);
        Assert.False(installed.ShowDownload);
        Assert.Contains("未运行", installed.Hint);
        Assert.True(missing.ShowDownload);
        Assert.Contains("未检测到", missing.Hint);
    }

    [Fact]
    public void GetNekoDropStatus_OffersDownloadOnlyWhenMissing()
    {
        var found = ExternalTools.GetNekoDropStatus(@"C:\Program Files\nekodrop\nekodrop.exe");
        var missing = ExternalTools.GetNekoDropStatus(null);

        Assert.False(found.ShowDownload);
        Assert.Contains(@"C:\Program Files\nekodrop\nekodrop.exe", found.Hint);
        Assert.True(missing.ShowDownload);
        Assert.Contains("未检测到", missing.Hint);
    }

    [Fact]
    public void CandidatesFromUninstallEntry_UsesDisplayIconThenInstallLocation()
    {
        var candidates = ExternalTools.CandidatesFromUninstallEntry(
            "\"D:\\Tools\\Everything\\Everything.exe\",0",
            "E:\\Everything\\").ToArray();

        Assert.Equal(
            new[]
            {
                @"D:\Tools\Everything\Everything.exe",
                Path.Combine("E:\\Everything\\", "Everything.exe"),
            },
            candidates);

        var iconOnly = ExternalTools.CandidatesFromUninstallEntry(
            @"D:\Tools\Everything\Everything.ico", null).ToArray();
        Assert.Empty(iconOnly);
    }

    [Fact]
    public void FindEverythingExecutable_ReturnsNullOrExistingFile()
    {
        var executable = ExternalTools.FindEverythingExecutable();
        if (executable is not null)
        {
            Assert.True(File.Exists(executable), executable);
        }
    }
}
