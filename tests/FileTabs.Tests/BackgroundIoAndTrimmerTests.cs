using FileTabs;

namespace FileTabs.Tests;

public sealed class BackgroundIoAndTrimmerTests
{
    private sealed class FakeBackgroundIo : IBackgroundIoNative
    {
        public bool BeginResult { get; set; } = true;
        public int BeginCalls { get; private set; }
        public int EndCalls { get; private set; }
        public List<string> Events { get; } = new();

        public bool Begin()
        {
            BeginCalls++;
            Events.Add("begin");
            return BeginResult;
        }

        public void End()
        {
            EndCalls++;
            Events.Add("end");
        }
    }

    [Fact]
    public void ScopePairsBeginAndEnd()
    {
        var native = new FakeBackgroundIo();

        using (BackgroundIoScope.Enter(native))
        {
            Assert.Equal(1, native.BeginCalls);
            Assert.Equal(0, native.EndCalls);
        }

        Assert.Equal(1, native.BeginCalls);
        Assert.Equal(1, native.EndCalls);
        Assert.Equal(["begin", "end"], native.Events);
    }

    [Fact]
    public void ScopeDoesNotEndWhenBeginFails()
    {
        var native = new FakeBackgroundIo { BeginResult = false };

        using (BackgroundIoScope.Enter(native))
        {
        }

        Assert.Equal(1, native.BeginCalls);
        Assert.Equal(0, native.EndCalls);
    }

    [Fact]
    public void ScopeDisposeTwiceEndsOnlyOnce()
    {
        var native = new FakeBackgroundIo();
        var scope = BackgroundIoScope.Enter(native);

        scope.Dispose();
        scope.Dispose();

        Assert.Equal(1, native.BeginCalls);
        Assert.Equal(1, native.EndCalls);
    }

    [Fact]
    public void TrimmerWaitsAFullSixtySecondsWhileHidden()
    {
        var start = new DateTime(2026, 12, 3, 0, 0, 0, DateTimeKind.Utc);
        var trims = 0;
        using var trimmer = new IdleMemoryTrimmer(
            () => trims++, TimeSpan.FromSeconds(60), () => start);

        trimmer.SetVisible(false);

        Assert.False(trimmer.TryTrim(start.AddSeconds(59)));
        Assert.Equal(0, trims);
        Assert.True(trimmer.TryTrim(start.AddSeconds(60)));
        Assert.Equal(1, trims);

        // 已经瘦身一次后，还隐藏着也不会反复执行。
        Assert.False(trimmer.TryTrim(start.AddSeconds(120)));
        Assert.Equal(1, trims);
    }

    [Fact]
    public void TrimmerCancelsWhenTheWindowIsVisibleAgain()
    {
        var start = new DateTime(2026, 12, 3, 0, 0, 0, DateTimeKind.Utc);
        var trims = 0;
        using var trimmer = new IdleMemoryTrimmer(
            () => trims++, TimeSpan.FromSeconds(60), () => start);

        trimmer.SetVisible(false);
        trimmer.SetVisible(true);

        Assert.False(trimmer.TryTrim(start.AddSeconds(120)));
        Assert.Equal(0, trims);
        Assert.False(trimmer.TryTrim(start.AddSeconds(300)));
        Assert.Equal(0, trims);
    }

    [Fact]
    public void TrimmerRearmsAfterItHasTrimmed()
    {
        var start = new DateTime(2026, 12, 3, 0, 0, 0, DateTimeKind.Utc);
        var now = start;
        var trims = 0;
        using var trimmer = new IdleMemoryTrimmer(
            () => trims++, TimeSpan.FromSeconds(60), () => now);

        trimmer.SetVisible(false);
        Assert.True(trimmer.TryTrim(start.AddSeconds(60)));
        Assert.Equal(1, trims);

        // 再次隐藏从新的时刻重新计时；不能拿上一次的隐藏时间马上执行。
        now = start.AddSeconds(61);
        trimmer.SetVisible(false);
        Assert.False(trimmer.TryTrim(start.AddSeconds(120)));
        Assert.True(trimmer.TryTrim(start.AddSeconds(121)));
        Assert.Equal(2, trims);
    }

    [Fact]
    public void TrimCallbackFailureDoesNotEscapeTheScheduler()
    {
        var start = new DateTime(2026, 12, 3, 0, 0, 0, DateTimeKind.Utc);
        using var trimmer = new IdleMemoryTrimmer(
            () => throw new InvalidOperationException("simulated trim failure"),
            TimeSpan.FromSeconds(60),
            () => start);

        trimmer.SetVisible(false);

        Assert.True(trimmer.TryTrim(start.AddSeconds(60)));
    }
}
