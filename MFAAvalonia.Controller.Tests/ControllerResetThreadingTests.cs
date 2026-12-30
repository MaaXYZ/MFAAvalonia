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
public sealed class ControllerResetThreadingTests(ControllerTestSession fixture) : IClassFixture<ControllerTestSession>
{
    [Fact]
    public Task ResetWaitsForExistingConnectionWithoutBlockingDispatcher() => fixture.Session.Dispatch(async () =>
    {
        Assert.True(Dispatcher.UIThread.CheckAccess());
        var instanceId = $"reset-probe-{Guid.NewGuid():N}";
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

            var token = TestContext.Current.CancellationToken;
            using var unblock = new ManualResetEventSlim();
            var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            probe.OnConnected = () =>
            {
                entered.TrySetResult();
                unblock.Wait(TimeSpan.FromSeconds(10), token);
            };
            var connection = Task.Run(() => processor.TestConnecting(token), token);
            Task? reset = null;
            try
            {
                await entered.Task.WaitAsync(TimeSpan.FromSeconds(5), token);
                reset = processor.ResetTaskerAsync();
                await Dispatcher.UIThread.InvokeAsync(() =>
                {
                    Assert.False(reset.IsCompleted);
                    Assert.Same(tasker, processor.MaaTasker);
                });
            }
            finally
            {
                unblock.Set();
                await connection.WaitAsync(TimeSpan.FromSeconds(10), token);
                if (reset != null) await reset.WaitAsync(TimeSpan.FromSeconds(10), token);
            }
            Assert.Null(processor.MaaTasker);
            Assert.False(processor.IsConnecting);
        }
        finally
        {
            viewModels.Remove(processor.InstanceId);
            processor.Dispose();
        }
    }, TestContext.Current.CancellationToken);

    // Only connection operations are used; the native custom-controller bridge is exercised without a real device.
    public class ConnectionProbeController : DispatchProxy
    {
        internal Action? OnConnected;

        protected override object? Invoke(MethodInfo? method, object?[]? args)
        {
            switch (method?.Name)
            {
                case "get_Name": return "Connection probe test";
                case nameof(IMaaCustomController.Connect):
                    return true;
                case nameof(IMaaCustomController.Connected):
                    OnConnected?.Invoke();
                    return true;
                case nameof(IMaaCustomController.RequestUuid): return ((IMaaStringBuffer)args![0]!).TrySetValue("connection-probe-test");
                case nameof(IMaaCustomController.GetFeatures): return default(ControllerFeatures);
                case nameof(IDisposable.Dispose): return null;
                default: return false;
            }
        }
    }
}
