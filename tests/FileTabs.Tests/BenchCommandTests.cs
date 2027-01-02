using System.Text.Json;

namespace FileTabs.Tests;

public sealed class BenchCommandTests
{
    [Fact]
    public void ParsesSuitesDirectoriesAndOutputPaths()
    {
        Assert.True(BenchCommand.TryParseArguments(
            ["--bench", "--suite", "hdd", "--dir", @"D:\Temp\ft-bench",
             "--json", @"docs\evidence\x.json"],
            out var options, out var error));
        Assert.Null(error);
        Assert.Equal("hdd", options.Suite);
        Assert.True(options.WantJson);
        Assert.Equal(@"docs\evidence\x.json", options.JsonPath);
        Assert.Equal(@"D:\Temp\ft-bench", options.Directory);
        Assert.Null(options.OutPath);

        Assert.True(BenchCommand.TryParseArguments(
            ["--bench", "--full", "--json"], out options, out error));
        Assert.Null(error);
        Assert.Equal("full", options.Suite);
        Assert.True(options.WantJson);
        Assert.Null(options.JsonPath);

        Assert.True(BenchCommand.TryParseArguments(
            ["--bench", "--suite", "full", "--out", "report.json"],
            out options, out error));
        Assert.Null(error);
        Assert.Equal("full", options.Suite);
        Assert.False(options.WantJson);
        Assert.Equal("report.json", options.OutPath);

        Assert.True(BenchCommand.TryParseArguments(
            ["--bench"], out options, out error));
        Assert.Null(error);
        Assert.Equal("quick", options.Suite);
        Assert.False(options.WantJson);
    }

    [Fact]
    public void RejectsUnknownArgumentsAndSuites()
    {
        Assert.False(BenchCommand.TryParseArguments(
            ["--bench", "--suite", "nope"], out _, out var error));
        Assert.NotNull(error);

        Assert.False(BenchCommand.TryParseArguments(
            ["--bench", "--dir"], out _, out error));
        Assert.NotNull(error);

        Assert.False(BenchCommand.TryParseArguments(
            ["--bench", "--wat"], out _, out error));
        Assert.NotNull(error);
    }

    [Fact]
    public void RejectsBenchmarkDataOnSystemDrive()
    {
        Assert.False(BenchCommand.TryResolveTargetDirectory(
            @"C:\Temp\ft-bench", out _, out var error));
        Assert.NotNull(error);
        Assert.Contains("C", error!);
    }

    [Fact]
    public void MedianHandlesOddAndEvenSamples()
    {
        var result = new BenchCommand.BenchResult("move_fast");
        result.Add(40);
        result.Add(10);
        Assert.Equal(25, result.Median);
        result.Add(100);
        result.Add(20);
        Assert.Equal(30, result.Median);
        result.Add(5);
        Assert.Equal(20, result.Median);
        Assert.Null(new BenchCommand.BenchResult("empty").Median);
    }

    [Fact]
    public void ReportJsonIncludesSamplesMsAndMedianMs()
    {
        var result = new BenchCommand.BenchResult("move_fast")
        {
            Count = 2_000,
            SetupMs = 12.34,
            Note = "测试",
        };
        result.Add(10.04);
        result.Add(30.02);
        result.Add(20.0);
        var report = new BenchCommand.BenchReport(
            "1.0.0", "win-x64", DateTimeOffset.UnixEpoch, "full", [result]);
        var json = report.ToJson();
        using var document = JsonDocument.Parse(json);
        var item = document.RootElement.GetProperty("items")[0];
        Assert.Equal("move_fast", item.GetProperty("name").GetString());
        Assert.Equal(3, item.GetProperty("samples").GetInt32());
        Assert.Equal(3, item.GetProperty("samplesMs").GetArrayLength());
        Assert.Equal(10.0, item.GetProperty("samplesMs")[0].GetDouble());
        Assert.Equal(20.0, item.GetProperty("medianMs").GetDouble());
        Assert.Equal(20.0, item.GetProperty("p50").GetDouble());
    }
}
