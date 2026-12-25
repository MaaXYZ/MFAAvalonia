using MFAAvalonia.Extensions.MaaFW;
using System;
using System.Collections.Generic;
using Xunit;

namespace MFAAvalonia.OptionDefaults.Tests;

public class AgentShutdownTests
{
    private sealed class PlatformSession(bool fail) : IPlatformAgentSession
    {
        public int Calls { get; private set; }

        public void Dispose()
        {
            Calls++;
            if (fail) throw new InvalidOperationException("Simulated service shutdown failure");
        }
    }

    [Fact]
    public void FailedPlatformShutdownIsNotReplayedOrReportedAsSuccess()
    {
        var failed = new PlatformSession(true);
        var stopped = new PlatformSession(false);
        var unresolved = new AgentContext { PlatformSession = failed };
        var contexts = new List<AgentContext> { unresolved, new() { PlatformSession = stopped } };

        Assert.False(AgentHelper.KillAllAgents(contexts));
        Assert.Same(unresolved, Assert.Single(contexts));
        Assert.False(AgentHelper.KillAllAgents(contexts));
        Assert.Equal(1, failed.Calls);
        Assert.Equal(1, stopped.Calls);
    }
}
