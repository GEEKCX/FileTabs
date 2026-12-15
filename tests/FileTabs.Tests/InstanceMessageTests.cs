using System.IO;
using FileTabs;

namespace FileTabs.Tests;

public sealed class InstanceMessageTests
{
    [Fact]
    public void PlainPathMeansNewTab()
    {
        Assert.True(InstanceMessage.TryParse(@"C:\work", out var path, out var inPlace));
        Assert.Equal(@"C:\work", path);
        Assert.False(inPlace);
    }

    [Fact]
    public void NavigatePrefixMeansInPlace()
    {
        var message = InstanceMessage.ForInPlaceNavigation(@"C:\work\project");
        Assert.True(InstanceMessage.TryParse(message, out var path, out var inPlace));
        Assert.Equal(@"C:\work\project", path);
        Assert.True(inPlace);
    }

    [Fact]
    public void EmptyOrNullLinesAreRejected()
    {
        Assert.False(InstanceMessage.TryParse(null, out _, out _));
        Assert.False(InstanceMessage.TryParse("", out _, out _));
        Assert.False(InstanceMessage.TryParse("nav|", out _, out _));
    }

    [Fact]
    public void PrefixInsideThePathIsNotMistakenForIt()
    {
        var message = InstanceMessage.ForNewTab(@"C:\a\nav|b");
        Assert.True(InstanceMessage.TryParse(message, out var path, out var inPlace));
        Assert.Equal(@"C:\a\nav|b", path);
        Assert.False(inPlace);
    }

    [Fact]
    public void ApiPrefixIsNotTreatedAsAPath()
    {
        var message = InstanceMessage.ForApi("{\"v\":1,\"cmd\":\"state\"}");
        Assert.StartsWith("api|", message, StringComparison.Ordinal);
        // 同一条管道上，API 请求不能被当成目录路径去导航。
        Assert.False(InstanceMessage.TryParse(message, out _, out _));

        Assert.True(InstanceMessage.TryParseApi(message, out var payload));
        Assert.Equal("{\"v\":1,\"cmd\":\"state\"}", payload);
    }

    [Fact]
    public void ApiPrefixRequiresAPayloadAndSharesThePipeName()
    {
        Assert.False(InstanceMessage.TryParseApi(null, out _));
        Assert.False(InstanceMessage.TryParseApi("api|", out _));
        Assert.False(InstanceMessage.TryParseApi(@"C:\work", out _));
        // nav| 不是 API 请求。
        Assert.False(InstanceMessage.TryParseApi(
            InstanceMessage.ForInPlaceNavigation(@"C:\work"), out _));
        // 管道名由 InstanceMessage 统一给出，CLI 与管道服务必须一致。
        Assert.Contains("FileTabs.SingleInstance.Pipe", InstanceMessage.PipeName,
            StringComparison.Ordinal);
    }

    [Fact]
    public void SelectMessageRoundTripsFolderAndFile()
    {
        var message = InstanceMessage.ForSelect(@"C:\Work", @"C:\Work\report.txt");

        Assert.StartsWith("select|", message, StringComparison.Ordinal);
        Assert.True(InstanceMessage.TryParseSelect(message, out var folder, out var file));
        Assert.Equal(@"C:\Work", folder);
        Assert.Equal(@"C:\Work\report.txt", file);

        // select| 不能被普通路径解析器当成目录。
        Assert.False(InstanceMessage.TryParse(message, out _, out _));
    }

    [Fact]
    public void SelectMessageAllowsAFolderOnlyTarget()
    {
        var message = InstanceMessage.ForSelect(@"C:\Work", null);
        Assert.True(InstanceMessage.TryParseSelect(message, out var folder, out var file));
        Assert.Equal(@"C:\Work", folder);
        Assert.Null(file);
    }

    [Fact]
    public void SelectProtocolRejectsMalformedAndForeignMessages()
    {
        Assert.False(InstanceMessage.TryParseSelect(null, out _, out _));
        Assert.False(InstanceMessage.TryParseSelect("select|", out _, out _));
        Assert.False(InstanceMessage.TryParseSelect(@"C:\work", out _, out _));
        Assert.False(InstanceMessage.TryParseSelect(
            InstanceMessage.ForApi("{\"v\":1}"), out _, out _));
    }

    [Fact]
    public void SelectArgumentsSupportAllSlashSelectForms()
    {
        var file = CreateTempFile();
        try
        {
            var expectedFolder = Path.GetDirectoryName(file)!;

            Assert.True(InstanceMessage.TryParseSelectArguments(
                new[] { $"/select,{file}" }, out var folder, out var item));
            Assert.Equal(expectedFolder, folder);
            Assert.Equal(file, item);

            Assert.True(InstanceMessage.TryParseSelectArguments(
                new[] { "/select", file }, out folder, out item));
            Assert.Equal(expectedFolder, folder);
            Assert.Equal(file, item);

            // 带引号的写法（Windows 会把引号去掉，这里防御性处理）。
            Assert.True(InstanceMessage.TryParseSelectArguments(
                new[] { $"/select,\"{file}\"" }, out folder, out item));
            Assert.Equal(expectedFolder, folder);
            Assert.Equal(file, item);

            Assert.True(InstanceMessage.TryParseSelectArguments(
                new[] { "/SELECT,", file }, out folder, out item));
            Assert.Equal(expectedFolder, folder);
            Assert.Equal(file, item);
        }
        finally
        {
            DeleteTempFile(file);
        }
    }

    [Fact]
    public void BareExistingFileMeansSelect()
    {
        var file = CreateTempFile();
        try
        {
            Assert.True(InstanceMessage.TryParseSelectArguments(
                new[] { file }, out var folder, out var item));
            Assert.Equal(Path.GetDirectoryName(file), folder);
            Assert.Equal(file, item);
        }
        finally
        {
            DeleteTempFile(file);
        }
    }

    [Fact]
    public void BareDirectoryIsNotASelectRequest()
    {
        // 目录参数必须继续走 nav| / 普通路径，否则自己的 shell 视图打开
        // 文件夹时会被误判成外部 reveal 而新开标签。
        var file = CreateTempFile();
        try
        {
            var folder = Path.GetDirectoryName(file)!;
            Assert.False(InstanceMessage.TryParseSelectArguments(
                new[] { folder }, out _, out _));
        }
        finally
        {
            DeleteTempFile(file);
        }
    }

    [Fact]
    public void NonExistentSelectTargetIsRejected()
    {
        var missing = Path.Combine(Path.GetTempPath(), "filetabs_missing_" + Guid.NewGuid().ToString("N"));
        Assert.False(InstanceMessage.TryParseSelectArguments(
            new[] { $"/select,{missing}" }, out _, out _));
        Assert.False(InstanceMessage.TryParseSelectArguments(Array.Empty<string>(), out _, out _));
        Assert.False(InstanceMessage.TryParseSelectArguments(new[] { "/select" }, out _, out _));
    }

    private static string CreateTempFile()
    {
        var folder = Path.Combine(
            Path.GetTempPath(), "filetabs_select_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        var file = Path.Combine(folder, "report.txt");
        File.WriteAllText(file, "x");
        return file;
    }

    private static void DeleteTempFile(string file)
    {
        var folder = Path.GetDirectoryName(file);
        if (folder is not null && Directory.Exists(folder))
        {
            Directory.Delete(folder, recursive: true);
        }
    }
}
