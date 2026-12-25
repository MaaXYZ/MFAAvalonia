using MFAAvalonia.Helper;
using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Xunit;

namespace MFAAvalonia.OptionDefaults.Tests;

public class StartupDiagnosticsTests : IDisposable
{
    private readonly string root = Directory.CreateTempSubdirectory().FullName;
    private StartupDiagnostics Begin() => StartupDiagnostics.Start(root, TimeSpan.FromMilliseconds(150));

    [Fact]
    public async Task SlowStartupWritesStageToLogWithoutUserInteraction()
    {
        using var monitor = Begin();
        StartupDiagnostics.Stage("test-stage");
        var token = TestContext.Current.CancellationToken;
        using var deadline = System.Threading.CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromSeconds(5));
        while (!Directory.GetFiles(root).Any(path => new FileInfo(path).Length > 0))
            await Task.Delay(20, deadline.Token);
        var log = File.ReadAllText(Assert.Single(Directory.GetFiles(root)));
        Assert.Contains("test-stage", log);
        Assert.Contains("启动超时", log);
    }

    [Fact]
    public async Task WindowOpenedCancelsTimeout()
    {
        using var monitor = Begin();
        // The IsVisible binding can show the window before CreateView returns to App.
        StartupDiagnostics.WindowOpened();
        StartupDiagnostics.Stage("waiting-for-window");
        StartupDiagnostics.WindowOpened();
        await Task.Delay(300, TestContext.Current.CancellationToken);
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
