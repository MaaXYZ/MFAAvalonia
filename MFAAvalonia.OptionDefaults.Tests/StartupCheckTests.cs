using MFAAvalonia.Helper;
using System;
using System.Threading.Tasks;
using Xunit;

namespace MFAAvalonia.OptionDefaults.Tests;

public class StartupCheckTests
{
    [Theory]
    [InlineData(0)]
    [InlineData(10)]
    public async Task LateNetworkResultCannotStartInstallation(int milliseconds)
    {
        var network = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var installed = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        await VersionChecker.RunStartupCheckAsync(TimeSpan.FromMilliseconds(milliseconds), async claim =>
        {
            await network.Task;
            installed.SetResult(claim());
        }).WaitAsync(TimeSpan.FromSeconds(3));
        network.SetResult();
        Assert.False(await installed.Task.WaitAsync(TimeSpan.FromSeconds(3)));
    }

    [Fact]
    public async Task StartupWaitsForCommittedInstallationEvenAfterTimeout()
    {
        var install = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var committed = false;
        var startup = VersionChecker.RunStartupCheckAsync(TimeSpan.FromMilliseconds(10), claim =>
        {
            committed = claim();
            return install.Task;
        });
        await Task.Delay(50);
        Assert.True(committed);
        Assert.False(startup.IsCompleted);
        install.SetResult();
        await startup.WaitAsync(TimeSpan.FromSeconds(3));
    }
}
