namespace FileTabs.Tests;

public sealed class ViewReadinessTests
{
    private static ViewReadiness Loaded()
    {
        var state = new ViewReadiness();
        state.BeginNavigation();
        state.CompleteNavigation(@"C:\Data", 0);
        state.MarkEnumerated();
        return state;
    }

    [Fact]
    public void FirstLoadWaitsForEnumeration()
    {
        var state = new ViewReadiness();
        state.BeginNavigation();
        Assert.False(state.IsReady);
        state.CompleteNavigation(@"C:\Data", 1000);
        Assert.False(state.IsReady);
        state.MarkEnumerated();
        Assert.True(state.IsReady);
        Assert.Equal(TimeSpan.Zero, state.RemainingWait(1000));
    }

    [Fact]
    public void FailedOrStalledNavigationKeepsPreviousViewReady()
    {
        var state = Loaded();
        state.BeginNavigation();
        Assert.True(state.IsReady);
        state.FailNavigation();
        Assert.True(state.IsReady);
    }

    [Fact]
    public void EnumerationBeforeCompletionIsKept()
    {
        var state = new ViewReadiness();
        state.BeginNavigation();
        state.MarkEnumerated();
        state.CompleteNavigation(@"C:\Data", 0);
        Assert.True(state.IsReady);

        state.BeginNavigation();
        state.CompleteNavigation(@"C:\Other", 10);
        Assert.False(state.IsReady);
    }

    [Theory]
    [InlineData(@"C:\Windows\WinSxS", 10)]
    [InlineData(@"\\server\share", 10)]
    [InlineData("::{26EE0668-A00A-44D7-9371-BEB064C98683}", 3)]
    public void WaitIsBoundedFromNavigationCompletion(string path, int seconds)
    {
        var state = new ViewReadiness();
        state.BeginNavigation();
        state.CompleteNavigation(path, 5000);

        Assert.Equal(TimeSpan.FromSeconds(seconds - 1), state.RemainingWait(6000));
        Assert.Equal(TimeSpan.Zero, state.RemainingWait(5000 + seconds * 1000));

        state.GiveUpWaiting();
        Assert.True(state.IsReady);
        state.Reset();
        Assert.False(state.IsReady);
    }
}
