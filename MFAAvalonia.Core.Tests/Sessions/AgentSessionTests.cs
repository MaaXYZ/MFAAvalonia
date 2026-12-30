using System;
using System.Threading.Tasks;
using MFAAvalonia.Extensions.MaaFW.Sessions;
using Xunit;

namespace MFAAvalonia.Core.Tests;

public class AgentSessionTests
{
    [Fact]
    public void OneSuccessfulRetryCannotHideAnotherAgentsFailure()
    {
        var platform = new object();
        var process = new object();
        var attempts = 0;
        var session = new AgentSession<object>(context => context == process && ++attempts > 1);
        session.Register(platform);
        session.Register(process);
        Assert.False(session.Stop());
        Assert.False(session.Stop());
        Assert.False(session.Stop());
        Assert.Equal(2, attempts);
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
        var slow = new object();
        var attempts = 0;
        var completed = 0;
        var session = new AgentSession<object>(context =>
            context == slow ? ++attempts > 1 : ++completed == 1);
        Assert.False(session.TryActivate(_ => true));
        session.Register(new());
        session.Register(slow);
        Assert.False(session.TryActivate(_ => false));
        Assert.False(session.Stop());
        Assert.True(session.Stop());
        Assert.True(session.Stop());
        Assert.Equal(2, attempts);
        Assert.Equal(1, completed);
    }

    [Fact]
    public async Task ExitCallbackCanReturnWhileCleanupWaitsForProcess()
    {
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var resume = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var context = new object();
        var session = new AgentSession<object>(_ =>
        {
            entered.SetResult();
            resume.Task.WaitAsync(TimeSpan.FromSeconds(10)).GetAwaiter().GetResult();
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

    [Fact]
    public void ClientCreationCompatibilityStateIsScopedToSession()
    {
        var first = new AgentSession<object>(_ => true);
        var second = new AgentSession<object>(_ => true);
        Assert.False(first.HasCreatedClient);
        first.MarkClientCreated();
        Assert.True(first.HasCreatedClient);
        Assert.False(second.HasCreatedClient);
    }
}
