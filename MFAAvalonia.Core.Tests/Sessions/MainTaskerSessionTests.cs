using System;
using System.Threading;
using System.Threading.Tasks;
using MFAAvalonia.Extensions.MaaFW;
using Xunit;

namespace MFAAvalonia.Core.Tests;

public class MainTaskerSessionTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RetirementWaitsForNativeLinkEvenWhenItFaults(bool fault)
    {
        var link = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = 0;
        var session = new MainTaskerSession<object>(new(), _ => ++calls == 1, _ => calls++, link.Task);
        var retirement = session.RetireAsync();
        Assert.False(retirement.IsCompleted);
        Assert.Equal(0, calls);
        if (fault)
            link.SetException(new InvalidOperationException());
        else
            link.SetResult();
        Assert.True(await retirement.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.Equal(2, calls);
    }

    [Fact]
    public async Task TimeoutDoesNotDisposeOrStartAnotherStop()
    {
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var resume = new ManualResetEventSlim();
        var stops = 0;
        var releases = 0;
        var session = new MainTaskerSession<object>(new(), _ =>
        {
            Interlocked.Increment(ref stops);
            entered.TrySetResult();
            return resume.Wait(TimeSpan.FromSeconds(10));
        }, _ => Interlocked.Increment(ref releases));

        var stop = session.StopAsync();
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Same(stop, session.StopAsync());
            var retirement = session.RetireAsync();
            await Assert.ThrowsAsync<TimeoutException>(() => retirement.WaitAsync(TimeSpan.Zero));
            Assert.Same(retirement, session.RetireAsync());
            Assert.Same(retirement, session.StopAsync());
            Assert.Equal(0, releases);
        }
        finally
        {
            resume.Set();
        }
        Assert.True(await session.RetireAsync());
        Assert.True(await session.StopAsync());
        Assert.Equal(1, stops);
        Assert.Equal(1, releases);
    }

    [Fact]
    public async Task FailedStopRetainsOwnershipUntilRetry()
    {
        var attempts = 0;
        var releases = 0;
        var session = new MainTaskerSession<object>(new(), _ => ++attempts > 1, _ => releases++);
        Assert.False(await session.RetireAsync());
        Assert.Equal(0, releases);
        Assert.True(await session.RetireAsync());
        Assert.True(await session.RetireAsync());
        Assert.Equal(2, attempts);
        Assert.Equal(1, releases);
    }

    [Fact]
    public async Task PartialReleaseIsNeverReplayed()
    {
        var releases = 0;
        var session = new MainTaskerSession<object>(new(), _ => true, _ =>
        {
            releases++;
            throw new InvalidOperationException();
        });
        var retirement = session.RetireAsync();
        await Assert.ThrowsAsync<InvalidOperationException>(() => retirement);
        Assert.Same(retirement, session.RetireAsync());
        Assert.Equal(1, releases);
    }

    [Fact]
    public void RestartCallbackRunsOnceAfterOwnerHasLeft()
    {
        var gate = new TaskRunGate();
        Assert.True(gate.TryBegin(out var first));
        long next = 0;
        Assert.True(gate.TryAfterRun(first, () => Assert.True(gate.TryBegin(out next))));
        Assert.False(gate.TryEnd(first + 1));
        Assert.Equal(0, next);
        Assert.True(gate.TryEnd(first));
        Assert.True(gate.IsCurrent(next));
        Assert.False(gate.TryAfterRun(first, () => throw new Exception()));
        Assert.False(gate.TryEnd(first));
        Assert.True(gate.TryEnd(next));
    }
}