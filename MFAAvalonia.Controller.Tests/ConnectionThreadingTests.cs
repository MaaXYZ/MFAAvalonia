using Avalonia.Threading;
using MaaFramework.Binding;
using MaaFramework.Binding.Buffers;
using MaaFramework.Binding.Custom;
using MFAAvalonia.Configuration;
using MFAAvalonia.Extensions.MaaFW;
using MFAAvalonia.ViewModels.Pages;
using System;
using System.IO;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace MFAAvalonia.Controller.Tests;

[Collection("Processor settings")]
public sealed class ConnectionThreadingTests(ControllerTestSession fixture) : IClassFixture<ControllerTestSession>
{
    [Fact]
    public Task InteractiveConnectionChecksNativeStateOffUiThreadWithoutRelinking() => fixture.Session.Dispatch(async () =>
    {
        var token = TestContext.Current.CancellationToken;
        Assert.True(Dispatcher.UIThread.CheckAccess());
        var instanceId = $"connection-probe-{Guid.NewGuid():N}";
        var config = new InstanceConfiguration(instanceId, Path.Combine(Path.GetTempPath(), instanceId + ".json"),
            new MFAConfiguration(instanceId, "unused", new()));
        var viewModel = (TaskQueueViewModel)RuntimeHelpers.GetUninitializedObject(typeof(TaskQueueViewModel));
        var api = DispatchProxy.Create<IMaaCustomController, ConnectionProbeController>();
        var probe = (ConnectionProbeController)api;
        using var controller = new MaaCustomController(api);
        using var resource = new MaaResource();
        using var tasker = new MaaTasker(controller, resource, DisposeOptions.None);
        var processor = new MaaProcessor(instanceId, config);
        var viewModels = (System.Collections.IDictionary)typeof(MaaProcessorManager)
            .GetField("_viewModels", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(MaaProcessorManager.Instance)!;
        viewModels[processor.InstanceId] = viewModel;
        try
        {
            viewModel.SetConnected(true);
            processor.SetTasker(tasker);

            await CheckOnWorker(() => processor.ReconnectAsync(token));
            await CheckOnWorker(() => processor.TestConnecting(token));

            Assert.Same(tasker, processor.MaaTasker);
            Assert.Equal(1, probe.ConnectCalls);
        }
        finally
        {
            viewModels.Remove(processor.InstanceId);
            processor.Dispose();
        }

        async Task CheckOnWorker(Func<Task> connect)
        {
            probe.UiThreadChecks = 0;
            probe.WorkerThreadChecks = 0;
            await connect();
            Assert.Equal(0, probe.UiThreadChecks);
            Assert.True(probe.WorkerThreadChecks > 0);
        }
    }, TestContext.Current.CancellationToken);

    [Fact]
    public Task PageNodeUsesSyntheticFrameAndReleasesQueueGate() => fixture.Session.Dispatch(async () =>
    {
        var id = Guid.NewGuid().ToString("N");
        var config = new InstanceConfiguration(id, Path.Combine(Path.GetTempPath(), id + ".json"),
            new MFAConfiguration(id, "unused", new()));
        var api = DispatchProxy.Create<IMaaCustomController, ConnectionProbeController>();
        using var controller = new MaaCustomController(api);
        using var resource = new MaaResource();
        Assert.True(resource.OverridePipeline("""{"Demo":{"recognition":"DirectHit","action":"DoNothing"}}"""));
        using var tasker = new MaaTasker(controller, resource, DisposeOptions.None);
        var processor = new MaaProcessor(id, config);
        try
        {
            processor.SetTasker(tasker);
            var snapshot = System.Text.Json.JsonSerializer.SerializeToElement(processor.PageTaskerSnapshot());
            Assert.Equal(id, snapshot.GetProperty("instanceId").GetString());
            Assert.True(snapshot.GetProperty("connected").GetBoolean());
            var result = await processor.RunPageNode(tasker, "Demo", true);
            Assert.True(System.Text.Json.JsonSerializer.SerializeToElement(result).GetProperty("hit").GetBoolean());
            Assert.False(processor.IsTaskRunActive);
            Assert.Equal(true, await processor.RunPageNode(tasker, "Demo", false));
            Assert.False(processor.IsTaskRunActive);
            await Assert.ThrowsAsync<MFAAvalonia.Extensions.MfaUI.PageError>(() => processor.RunPageNode(tasker, "Missing", true));
            Assert.False(processor.IsTaskRunActive);
        }
        finally { processor.Dispose(); }
    }, TestContext.Current.CancellationToken);

    // Exercise the native custom-controller bridge without a real device.
    public class ConnectionProbeController : DispatchProxy
    {
        internal int ConnectCalls;
        internal int UiThreadChecks;
        internal int WorkerThreadChecks;

        protected override object? Invoke(MethodInfo? method, object?[]? args)
        {
            switch (method?.Name)
            {
                case "get_Name": return "Connection probe test";
                case nameof(IMaaCustomController.Screencap):
                    return ((IMaaImageBuffer)args![0]!).TrySetEncodedData(Convert.FromBase64String(
                        "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mNk+A8AAQUBAScY42YAAAAASUVORK5CYII="));
                case nameof(IMaaCustomController.Connect):
                    Interlocked.Increment(ref ConnectCalls);
                    return true;
                case nameof(IMaaCustomController.Connected):
                    if (Dispatcher.UIThread.CheckAccess()) Interlocked.Increment(ref UiThreadChecks);
                    else Interlocked.Increment(ref WorkerThreadChecks);
                    return true;
                case nameof(IMaaCustomController.RequestUuid): return ((IMaaStringBuffer)args![0]!).TrySetValue("connection-probe-test");
                case nameof(IMaaCustomController.GetFeatures): return default(ControllerFeatures);
                case nameof(IDisposable.Dispose): return null;
                default: return false;
            }
        }
    }
}
