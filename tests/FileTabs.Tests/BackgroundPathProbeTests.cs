using System.IO;

namespace FileTabs.Tests;

public sealed class BackgroundPathProbeTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("filetabs-probe-").FullName;

    public void Dispose() => Directory.Delete(_root, recursive: true);

    [Theory]
    [InlineData(@"\\server\share", true)]
    [InlineData("//server/share", true)]
    [InlineData(@"C:\Windows", false)]
    [InlineData(@"\Windows", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void RecognizesUncPaths(string? path, bool expected)
        => Assert.Equal(expected, BackgroundPathProbe.IsUncPath(path));

    [Fact]
    public async Task DistinguishesFoldersFilesAndMissingPaths()
    {
        var file = Path.Combine(_root, "a.txt");
        File.WriteAllText(file, "a");
        var missing = Path.Combine(_root, "missing");

        Assert.True(await BackgroundPathProbe.PathExistsAsync(_root));
        Assert.True(await BackgroundPathProbe.PathExistsAsync(file));
        Assert.False(await BackgroundPathProbe.PathExistsAsync(missing));

        Assert.True(await BackgroundPathProbe.DirectoryExistsAsync(_root));
        Assert.False(await BackgroundPathProbe.DirectoryExistsAsync(file));
        Assert.False(await BackgroundPathProbe.DirectoryExistsAsync(missing));
    }

    [Fact]
    public async Task InvalidPathIsReportedMissing()
    {
        Assert.False(await BackgroundPathProbe.PathExistsAsync("bad\0path"));
        Assert.False(await BackgroundPathProbe.DirectoryExistsAsync("bad\0path"));
    }

    [Fact]
    public async Task ReadyDrivesIncludeTheSystemDrive()
    {
        var system = Path.GetPathRoot(Environment.SystemDirectory);
        var drives = await BackgroundPathProbe.GetReadyDrivesAsync();
        Assert.Contains(drives, d => string.Equals(d.RootPath, system, StringComparison.OrdinalIgnoreCase));
    }
}
