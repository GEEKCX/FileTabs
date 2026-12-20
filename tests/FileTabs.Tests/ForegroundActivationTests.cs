using FileTabs;

namespace FileTabs.Tests;

public sealed class ForegroundActivationTests
{
    [Fact]
    public void AttachesToForegroundThenTargetThread()
    {
        Assert.Equal(
            new uint[] { 0x20u, 0x30u },
            ForegroundActivation.PlanInputQueueAttachments(0x10u, 0x20u, 0x30u));
    }

    [Fact]
    public void SkipsCurrentAndZeroThreads()
    {
        Assert.Empty(ForegroundActivation.PlanInputQueueAttachments(0x10u, 0u, 0x10u));
        Assert.Empty(ForegroundActivation.PlanInputQueueAttachments(0x10u, 0x10u, 0u));
    }

    [Fact]
    public void SameForegroundAndTargetThreadIsAttachedOnce()
    {
        Assert.Equal(
            new uint[] { 0x20u },
            ForegroundActivation.PlanInputQueueAttachments(0x10u, 0x20u, 0x20u));
    }

    [Fact]
    public void TargetIsStillAttachedWhenForegroundIsCurrent()
    {
        Assert.Equal(
            new uint[] { 0x30u },
            ForegroundActivation.PlanInputQueueAttachments(0x10u, 0x10u, 0x30u));
    }
}
