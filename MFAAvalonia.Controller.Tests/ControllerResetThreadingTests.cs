using Avalonia.Threading;
using MaaFramework.Binding;
using MaaFramework.Binding.Buffers;
using MaaFramework.Binding.Custom;
using MFAAvalonia.Configuration;
using MFAAvalonia.Extensions.MaaFW;
using MFAAvalonia.ViewModels.Pages;
using System;
using System.Collections.Generic;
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
    public Task ResetDoesNotLoadKnownInstance() => fixture.Session.Dispatch<bool>(async () =>
    {
        var manager = MaaProcessorManager.Instance;
        var order = GetManagerField<List<string>>(manager, "_instanceOrder");
        var instanceId = $"unloaded-reset-{Guid.NewGuid():N}";
        var processor = new MaaProcessor(instanceId);
        order.Add(instanceId);
        try
        {
            await processor.ResetTaskerAsync().WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            Assert.False(manager.TryGetInstance(instanceId, out _));
            return true;
        }
        finally
        {
            RemoveTestInstance(manager, order, instanceId);
            processor.Dispose();
            processor.InstanceConfiguration.DeleteConfigFile();
        }
    }, TestContext.Current.CancellationToken);

    [Fact]
    public Task LoadingInstanceWithoutSavedResourceSelectsDefaultWithoutRecreatingQueue() => fixture.Session.Dispatch<bool>(async () =>
    {
        var manager = MaaProcessorManager.Instance;
        var order = GetManagerField<List<string>>(manager, "_instanceOrder");
        var instanceId = $"cold-resource-{Guid.NewGuid():N}";
        var config = new InstanceConfiguration(instanceId);
        // Supply a loaded catalogue without posting a refresh to the desktop tab bar in this headless test.
        var catalogue = typeof(MaaProcessor).GetField("<Interface>k__BackingField", BindingFlags.Static | BindingFlags.NonPublic)!;
        var previousInterface = MaaProcessor.Interface;
        order.Add(instanceId); // Same state as an instance restored lazily from the saved order.
        try
        {
            catalogue.SetValue(null, new MaaInterface
            {
                Resources =
                {
                    ["Official"] = new() { Name = "Official", Path = [] },
                    ["Localized"] = new() { Name = "Localized", Path = [] }
                }
            });
            Assert.False(config.TryGetLocalValue<string>(ConfigurationKeys.Resource, out _));

            var vm = Assert.IsType<TaskQueueViewModel>(manager.GetViewModel(instanceId));
            Assert.Equal("Official", vm.CurrentResource);
            Assert.Equal(2, vm.CurrentResources.Count);
            // Drain any reset requested by initial resource selection before checking the registry.
            await vm.Processor.ResetTaskerAsync().WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            Assert.True(new InstanceConfiguration(instanceId).TryGetLocalValue<string>(ConfigurationKeys.Resource, out var savedResource));
            Assert.Equal("Official", savedResource);
            Assert.Same(vm, manager.GetViewModel(instanceId));
            Assert.Same(vm.Processor, Assert.Single(MaaProcessor.Processors, p => p.InstanceId == instanceId));
            return true;
        }
        finally
        {
            catalogue.SetValue(null, previousInterface);
            RemoveTestInstance(manager, order, instanceId);
            config.DeleteConfigFile();
        }
    }, TestContext.Current.CancellationToken);

    private static void RemoveTestInstance(MaaProcessorManager manager, List<string> order, string instanceId)
    {
        order.Remove(instanceId);
        GetManagerField<Dictionary<string, MaaProcessor>>(manager, "_instances").Remove(instanceId);
        if (GetManagerField<Dictionary<string, TaskQueueViewModel>>(manager, "_viewModels").Remove(instanceId, out var vm))
        {
            vm.Dispose();
            vm.Processor.Dispose();
        }
    }

    private static T GetManagerField<T>(MaaProcessorManager manager, string field) =>
        (T)typeof(MaaProcessorManager).GetField(field, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(manager)!;

    [Fact]
    public Task ResetWaitsForExistingConnectionWithoutBlockingDispatcher() => fixture.Session.Dispatch<bool>(async () =>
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
        typeof(TaskQueueViewModel).GetField("_processorField", BindingFlags.Instance | BindingFlags.NonPublic)!
            .SetValue(viewModel, processor);
        var viewModels = GetManagerField<Dictionary<string, TaskQueueViewModel>>(MaaProcessorManager.Instance, "_viewModels");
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
            Assert.False(viewModel.IsConnected);
            return true;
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
