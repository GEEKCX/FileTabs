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
}
