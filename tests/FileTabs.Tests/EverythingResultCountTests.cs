namespace FileTabs.Tests;

public sealed class EverythingResultCountTests
{
    [Fact]
    public void BelowLimit_ShowsExactCount()
        => Assert.Equal("12 个结果", EverythingResultCount.Format(12, totalHits: 12));

    [Fact]
    public void FullPageWithoutTotal_SaysThereMayBeMore()
        => Assert.Equal("显示前 100 项，可能还有更多结果。", EverythingResultCount.Format(100));

    [Fact]
    public void FullPageWithLargerTotal_ShowsBothCounts()
        => Assert.Equal("共 240 项，显示前 100 项。", EverythingResultCount.Format(100, totalHits: 240));

    [Fact]
    public void FullPageWhenTotalEqualsShown_DoesNotClaimTruncation()
        => Assert.Equal("100 个结果", EverythingResultCount.Format(100, totalHits: 100));
}
