namespace FileTabs.Tests;

public sealed class UserFacingErrorsTests
{
    private const string Target = @"D:\资料\报告";

    [Fact]
    public void MessagesIncludeThePath()
    {
        Assert.Contains(Target, UserFacingErrors.NavigateFailedBody(Target));
        Assert.Contains(Target, UserFacingErrors.OpenSearchResultFailedBody(Target));
        Assert.Contains(Target, UserFacingErrors.UnavailablePathHint(Target));
    }

    [Fact]
    public void FileOperationFailureKeepsDestinationAndSystemMessage()
    {
        var body = UserFacingErrors.FileOperationFailedBody("粘贴失败", Target, "拒绝访问");
        Assert.Contains(Target, body);
        Assert.EndsWith("拒绝访问", body);
        Assert.Equal($"无法完成到“{Target}”的操作。", UserFacingErrors.FileOperationFailedBody("粘贴失败", Target, " "));
    }

    [Theory]
    [InlineData("拒绝访问", "拒绝访问")]
    [InlineData("", "删除失败。")]
    public void FileOperationFailureWithoutDestinationFallsBack(string systemMessage, string expected)
        => Assert.Equal(expected, UserFacingErrors.FileOperationFailedBody("删除失败", null, systemMessage));
}
