using System.IO;

namespace FileTabs.Tests;

public sealed class FileOperationTrackerTests
{
    [Fact]
    public async Task StaysBusyUntilEveryOperationEnds()
    {
        var tracker = new FileOperationTracker();
        Assert.False(tracker.IsBusy);
        Assert.True(tracker.WhenIdleAsync().IsCompleted);

        tracker.Begin();
        tracker.Begin();
        var idle = tracker.WhenIdleAsync();
        tracker.End();
        Assert.True(tracker.IsBusy);
        Assert.False(idle.IsCompleted);

        tracker.End();
        await idle.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.False(tracker.IsBusy);
    }

    [Theory]
    [InlineData(true, false, false, true)]
    [InlineData(false, false, false, false)]
    [InlineData(true, true, false, false)]
    [InlineData(true, false, true, false)]
    public void ConfirmsOnlyWhenUserExitWouldInterrupt(bool busy, bool hideToTray, bool sessionEnding, bool expected)
        => Assert.Equal(expected, FileOperationTracker.ShouldConfirmExit(busy, hideToTray, sessionEnding));

    [Theory]
    [InlineData(unchecked((int)0x80270000))]
    [InlineData(unchecked((int)0x800704C7))]
    public void UserCancellationIsNotReportedAsFailure(int hr)
        => Assert.Throws<OperationCanceledException>(() => ShellFileOperations.ThrowIfPerformFailed(hr));

    [Fact]
    public void OtherPerformResultsKeepTheirMeaning()
    {
        ShellFileOperations.ThrowIfPerformFailed(0);
        Assert.Throws<UnauthorizedAccessException>(
            () => ShellFileOperations.ThrowIfPerformFailed(unchecked((int)0x80070005)));
    }

    [Fact]
    public async Task BackgroundOperationIsTrackedAndFailuresPropagate()
    {
        using var gate = new ManualResetEventSlim();
        var apartment = ApartmentState.Unknown;
        var operation = ShellFileOperations.RunOnStaThread(() =>
        {
            apartment = Thread.CurrentThread.GetApartmentState();
            gate.Wait(TimeSpan.FromSeconds(10));
            throw new IOException("boom");
        }, IntPtr.Zero);

        Assert.True(ShellFileOperations.Tracker.IsBusy);
        gate.Set();
        await Assert.ThrowsAsync<IOException>(() => operation);
        Assert.Equal(ApartmentState.STA, apartment);
        Assert.False(ShellFileOperations.Tracker.IsBusy);
    }
}
