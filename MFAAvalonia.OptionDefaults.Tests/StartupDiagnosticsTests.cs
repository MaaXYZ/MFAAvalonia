using MFAAvalonia.Helper;
using System;
using System.IO;
using System.Threading.Tasks;
using Xunit;

namespace MFAAvalonia.OptionDefaults.Tests;

public class StartupDiagnosticsTests : IDisposable
{
    private readonly string root = Directory.CreateTempSubdirectory().FullName;
    private readonly TaskCompletionSource<string> notice = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private StartupDiagnostics Begin() => StartupDiagnostics.Start(root, TimeSpan.FromMilliseconds(150),
        message => notice.TrySetResult(message));

    [Fact]
    public async Task SlowStartupReportsStageAndLogLocation()
    {
        using var monitor = Begin();
        StartupDiagnostics.Stage("test-stage");
        var message = await notice.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var path = Assert.Single(Directory.GetFiles(root));
        Assert.Contains(path, message);
        Assert.Contains("test-stage", File.ReadAllText(path));
    }

    [Fact]
    public async Task WindowOpenedCancelsTimeout()
    {
        using var monitor = Begin();
        StartupDiagnostics.WindowOpened();
        await Task.Delay(300);
        Assert.False(notice.Task.IsCompleted);
        Assert.Empty(Directory.GetFiles(root));
    }

    [Fact]
    public void EarlyFailureWritesExceptionAndStageWithoutLogger()
    {
        using var monitor = Begin();
        StartupDiagnostics.Stage("before-logger");
        StartupDiagnostics.Failed(new InvalidOperationException("test-failure"), "startup");
        var log = File.ReadAllText(Assert.Single(Directory.GetFiles(root)));
        Assert.Contains("test-failure", log);
        Assert.Contains("before-logger", log);
    }

    public void Dispose() => Directory.Delete(root, true);
}
