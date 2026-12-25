using System;
using System.Threading.Tasks;
using MFAAvalonia.Extensions.MaaFW;
using Xunit;

namespace MFAAvalonia.Core.Tests;

public class AgentSessionTests
{
    [Fact]
    public void EmptyProcessListDoesNotMaskFailedPlatformShutdown()
    {
        var session = new AgentSession<object>(contexts =>
        {
            contexts.Clear();
            return false;
        });
        session.Register(new());
        Assert.False(session.Stop());
        Assert.False(session.Stop());
    }

    [Fact]
    public void OnlyCurrentProcessCanInvalidateOnce()
    {
        var old = new object();
        var current = new object();
        var session = new AgentSession<object>(_ => true);
        session.Register(current);
        Assert.True(session.TryActivate(_ => true));
        Assert.False(session.TryInvalidate(old, _ => true));
        Assert.False(session.TryInvalidate(current, _ => false));
        Assert.True(session.IsReady);
        Assert.True(session.TryInvalidate(current, _ => true));
        Assert.False(session.TryInvalidate(current, _ => true));
        Assert.False(session.TryActivate(_ => true));
        Assert.Throws<InvalidOperationException>(() => session.Register(old));
    }

    [Fact]
    public void RetryOnlyTouchesProcessesThatDidNotExit()
    {
        var calls = 0;
        var session = new AgentSession<object>(contexts =>
        {
            calls++;
            contexts.RemoveAt(0);
            return contexts.Count == 0;
        });
        Assert.False(session.TryActivate(_ => true));
        session.Register(new());
        session.Register(new());
        Assert.False(session.TryActivate(_ => false));
        Assert.False(session.Stop());
        Assert.True(session.Stop());
        Assert.True(session.Stop());
        Assert.Equal(2, calls);
    }

    [Fact]
    public async Task ExitCallbackCanReturnWhileCleanupWaitsForProcess()
    {
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var resume = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var context = new object();
        var session = new AgentSession<object>(contexts =>
        {
            entered.SetResult();
            resume.Task.WaitAsync(TimeSpan.FromSeconds(10)).GetAwaiter().GetResult();
            contexts.Clear();
            return true;
        });
        session.Register(context);
        Assert.True(session.TryActivate(_ => true));
        var cleanup = Task.Run(session.Stop);
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.False(await Task.Run(() => session.TryInvalidate(context, _ => true))
                .WaitAsync(TimeSpan.FromSeconds(3)));
        }
        finally
        {
            resume.SetResult();
        }
        Assert.True(await cleanup);
    }
}
