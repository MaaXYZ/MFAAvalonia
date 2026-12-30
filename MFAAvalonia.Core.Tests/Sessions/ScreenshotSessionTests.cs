using System;
using System.Threading;
using System.Threading.Tasks;
using MFAAvalonia.Extensions.MaaFW.Sessions;
using Xunit;

namespace MFAAvalonia.Core.Tests;

public class ScreenshotSessionTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(5);

    private static ScreenshotSession<object> Create(Action<object> release, TimeSpan delay = default) =>
        new(value => { release(value); return Task.FromResult(true); }, e => throw e, delay);

    [Fact]
    public async Task FailuresAreConsecutiveAndScopedToTheSession()
    {
        var session = Create(_ => { });
        void AlmostFailed()
        {
            for (var i = 0; i < 19; i++) Assert.False(session.RecordResult(false));
        }
        AlmostFailed();
        Assert.False(session.RecordResult(true));
        AlmostFailed();
        session.ResetFailures();
        AlmostFailed();
        Assert.True(session.RecordResult(false));
        Assert.True(await session.Detach());
        AlmostFailed();
        Assert.True(await session.Detach(close: true));
        for (var i = 0; i < 25; i++) Assert.False(session.RecordResult(false));
    }

    [Fact]
    public async Task PrewarmAndPollingShareOneCreationAndRetirement()
    {
        var created = 0;
        var released = 0;
        var session = Create(_ => released++);
        var ready = new TaskCompletionSource<object?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var first = session.Start(_ => { created++; return ready.Task; }, Token);
        Assert.Same(first, session.Start(_ => throw new Exception(), Token));
        Assert.Null(session.Acquire());
        var value = new object();
        ready.SetResult(value);
        await first.WaitAsync(Timeout, Token);
        Assert.Same(value, session.Current);
        var reader = session.Acquire()!;
        var frame = session.Acquire()!;
        var retirement = session.Detach();
        Assert.Same(retirement, session.Detach());
        Assert.Null(session.Acquire());
        reader.Dispose();
        reader.Dispose();
        Assert.False(retirement.IsCompleted);
        Assert.Equal(0, released);
        frame.Dispose();
        Assert.True(await retirement.WaitAsync(Timeout, Token));
        Assert.Equal(1, created);
        Assert.Equal(1, released);
    }

    [Fact]
    public async Task TimedOutDisconnectOwnsLateNativeResultAndBlocksReplacement()
    {
        var late = new TaskCompletionSource<object?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var released = 0;
        var session = Create(_ => released++);
        var init = session.Start(_ => late.Task, Token);
        var retirement = session.Detach();
        await Assert.ThrowsAsync<TimeoutException>(() => retirement.WaitAsync(TimeSpan.Zero, Token));
        await session.Start(_ => throw new Exception(), Token);
        Assert.Null(session.Current);
        late.SetResult(new());
        await init.WaitAsync(Timeout, Token);
        Assert.True(await retirement.WaitAsync(Timeout, Token));
        Assert.Null(session.Current);
        Assert.Equal(1, released);
        await session.Start(_ => Task.FromResult<object?>(new()), Token);
        Assert.NotNull(session.Current);
        Assert.True(await session.Detach(close: true).WaitAsync(Timeout, Token));
        await session.Start(_ => throw new Exception(), Token);
        Assert.Null(session.Current);
        Assert.Equal(2, released);
    }

    [Fact]
    public async Task CallerCancellationNeverPublishesSuccessfulLateLink()
    {
        using var cancel = new CancellationTokenSource();
        var late = new TaskCompletionSource<object?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var released = 0;
        var session = Create(_ => released++);
        var init = session.Start(_ => late.Task, cancel.Token);
        cancel.Cancel();
        late.SetResult(new());
        await init.WaitAsync(Timeout, Token);
        Assert.True(await session.Detach().WaitAsync(Timeout, Token));
        Assert.Null(session.Current);
        Assert.Equal(1, released);
    }

    [Fact]
    public async Task DisconnectCancelsCooperativeInitialization()
    {
        var session = Create(_ => throw new Exception());
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var init = session.Start(async token =>
        {
            started.SetResult();
            await Task.Delay(System.Threading.Timeout.Infinite, token);
            return null;
        }, Token);
        await started.Task.WaitAsync(Timeout, Token);
        Assert.True(await session.Detach(close: true).WaitAsync(Timeout, Token));
        await init;
        Assert.Null(session.Current);
    }

    [Fact]
    public async Task SharedControllerIsOnlyDisposedByMainAfterLastReader()
    {
        var disposed = 0;
        var session = Create(_ => throw new Exception());
        var main = new MainTaskerSession<object>(new(), _ => true, _ => disposed++);
        var frame = session.Acquire(main.Tasker)!;
        var drain = session.Detach();
        var retire = main.RetireAsync(session.ReadersDrained);
        Assert.False(retire.IsCompleted);
        Assert.Equal(0, disposed);
        frame.Dispose();
        Assert.True(await drain.WaitAsync(Timeout, Token));
        Assert.True(await retire.WaitAsync(Timeout, Token));
        Assert.Equal(1, disposed);
    }

    [Fact]
    public async Task FailedInitializationBacksOffInsteadOfRetryingEveryFrame()
    {
        var session = Create(_ => throw new Exception(), TimeSpan.FromMinutes(1));
        var count = 0;
        for (var i = 0; i < 100; i++)
            await session.Start(_ => { count++; return Task.FromResult<object?>(null); }, Token);
        Assert.Equal(1, count);
        Assert.Null(session.Current);
    }

    [Fact]
    public async Task FailedRetirementCanBeRetriedWithoutReplacingTheOwnedHandle()
    {
        var attempts = 0;
        var released = new object();
        var retired = new System.Collections.Generic.List<object>();
        var session = new ScreenshotSession<object>(value =>
        {
            retired.Add(value);
            return Task.FromResult(++attempts > 1);
        }, e => throw e, default);
        await session.Start(_ => Task.FromResult<object?>(released), Token);
        Assert.False(await session.Detach().WaitAsync(Timeout, Token));
        Assert.Null(session.Current);

        var replacement = new object();
        await session.Start(_ => Task.FromResult<object?>(replacement), Token);
        Assert.Same(replacement, session.Current);
        Assert.Equal(2, attempts);
        Assert.Collection(retired, value => Assert.Same(released, value), value => Assert.Same(released, value));

        Assert.True(await session.Detach(close: true).WaitAsync(Timeout, Token));
        Assert.Equal(3, attempts);
    }

    [Fact]
    public async Task FactoryExceptionDoesNotPoisonNextConnection()
    {
        Exception? failure = null;
        var session = new ScreenshotSession<object>(_ => Task.FromResult(true), e => failure = e, default);
        await session.Start(_ => throw new InvalidOperationException(), Token);
        Assert.IsType<InvalidOperationException>(failure);
        Assert.Null(session.Current);
        await session.Start(_ => Task.FromResult<object?>(new()), Token);
        Assert.NotNull(session.Current);
        Assert.True(await session.Detach().WaitAsync(Timeout, Token));
    }

    [Fact]
    public async Task ReconnectWithConcurrentReadersBalancesEveryHandle()
    {
        var created = 0;
        var released = 0;
        var session = Create(_ => Interlocked.Increment(ref released));
        Task<object?> CreateHandle(CancellationToken token)
        {
            Interlocked.Increment(ref created);
            return Task.FromResult<object?>(new());
        }
        for (var i = 0; i < 100; i++)
        {
            var starts = new Task[8];
            for (var j = 0; j < starts.Length; j++)
                starts[j] = Task.Run(() => session.Start(CreateHandle, Token), Token);
            await Task.WhenAll(starts).WaitAsync(Timeout, Token);
            var first = session.Acquire()!;
            var second = session.Acquire()!;
            Assert.Same(first.Value, second.Value);
            var retiring = session.Detach();
            await Task.WhenAll(Task.Run(first.Dispose, Token), Task.Run(second.Dispose, Token));
            Assert.True(await retiring.WaitAsync(Timeout, Token));
        }
        Assert.Equal(100, created);
        Assert.Equal(created, released);
    }
}
