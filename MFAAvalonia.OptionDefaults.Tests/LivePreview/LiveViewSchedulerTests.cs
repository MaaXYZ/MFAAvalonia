using MFAAvalonia.LivePreview;
using System;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace MFAAvalonia.OptionDefaults.Tests;

public class LiveViewSchedulerTests
{
    [Fact]
    public void IdlePollingIsBoundedAndNeverFasterThanConfiguredRate()
    {
        Assert.Equal(250, LiveViewScheduler.Interval(120, LiveViewPoll.Idle));
        Assert.Equal(1000, LiveViewScheduler.Interval(1, LiveViewPoll.Idle));
        Assert.Equal(1000d / 30, LiveViewScheduler.Interval(double.NaN, LiveViewPoll.Normal));
        Assert.Equal(5, LiveViewScheduler.Interval(120, LiveViewPoll.InFlight));
        Assert.Equal(25, LiveViewScheduler.Interval(1, LiveViewPoll.InFlight));
    }

    [Fact]
    public async Task CaptureCanPauseChangeRateAndResumeWithoutOverlapping()
    {
        var token = TestContext.Current.CancellationToken;
        var first = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var second = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var release = new ManualResetEventSlim();
        var calls = 0;
        using var scheduler = new LiveViewScheduler(120, () =>
        {
            if (Interlocked.Increment(ref calls) == 1)
            {
                first.TrySetResult();
                release.Wait(TimeSpan.FromSeconds(5), token);
            }
            else second.TrySetResult();
            return LiveViewPoll.Normal;
        });
        scheduler.SetEnabled(true);
        await first.Task.WaitAsync(TimeSpan.FromSeconds(5), token);
        try
        {
            await Task.Delay(80, token);
            scheduler.SetEnabled(false);
            scheduler.SetRate(60);
            Assert.Equal(1, Volatile.Read(ref calls));
        }
        finally { release.Set(); }
        await Task.Delay(80, token);
        Assert.False(second.Task.IsCompleted);
        scheduler.SetEnabled(true);
        await second.Task.WaitAsync(TimeSpan.FromSeconds(5), token);
        scheduler.Dispose();
        scheduler.SetEnabled(true);
    }
}
