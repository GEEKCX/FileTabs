using Xunit;

namespace FileTabs.Tests;

/// <summary>
/// ShellViewQuery 的 COM 返回码判定。IShellItem::GetAttributes 对文件
/// （请求位里 SFGAO_FOLDER 不存在）返回 S_FALSE(1) 而不是 S_OK(0)，
/// 早期把 S_FALSE 当失败会让"选中文件"被整体跳过，工具栏按钮永远灰着。
/// </summary>
public sealed class ShellViewQueryTests
{
    [Theory]
    [InlineData(0)]
    [InlineData(1)] // S_FALSE：属性部分存在，out 参数仍然有效
    public void Succeeded_AcceptsOkAndFalse(int hr)
        => Assert.True(ShellViewQuery.Succeeded(hr));

    [Theory]
    [InlineData(unchecked((int)0x80004005))] // E_FAIL
    [InlineData(unchecked((int)0x80070005))] // E_ACCESSDENIED
    public void Succeeded_RejectsFailures(int hr)
        => Assert.False(ShellViewQuery.Succeeded(hr));
}
