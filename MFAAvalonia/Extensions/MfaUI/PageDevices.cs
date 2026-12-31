using System;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using MFAAvalonia.Helper;
using MFAAvalonia.Helper.Converters;
using MFAAvalonia.Helper.ValueType;
using MFAAvalonia.ViewModels.Pages;

namespace MFAAvalonia.Extensions.MfaUI;

internal static class PageDevices
{
    internal static string? DeviceName(object d) => new DeviceDisplayConverter().Convert(d, typeof(string), null!, CultureInfo.CurrentCulture)?.ToString();
    private static string Label(string? name, string? label) => LanguageHelper.GetLocalizedDisplayName(label, name ?? "");
    internal static object Current(TaskQueueViewModel vm, bool connected) => new
    {
        deviceId = vm.CurrentDevice == null ? null : PageTasks.Id(vm.CurrentDevice),
        name = vm.GetCurrentControllerName(), type = vm.CurrentController.ToString(),
        connected, connecting = vm.Processor.IsConnecting, resolution = vm.LiveFrameResolution,
        requiresDevice = vm.RequiresDeviceSelection
    };

    internal static object? Read(TaskQueueViewModel vm, string method) => method switch
    {
        "controller.list" => vm.ControllerOptions.Select(c => new { name = c.Name, label = Label(c.Name, c.Label),
            type = c.Type, selected = c == vm.SelectedController }).ToArray(),
        "controller.devices" => vm.Devices.Where(d => d is not EmptyDevicePlaceholder).Select(d => new
        {
            id = PageTasks.Id(d), name = DeviceName(d),
            selected = ReferenceEquals(d, vm.CurrentDevice)
        }).ToArray(),
        "resource.list" => vm.CurrentResources.Select(r => new { name = r.Name, label = Label(r.Name, r.Label), selected = r.Name == vm.CurrentResource }).ToArray(),
        "resource.current" => new { name = vm.CurrentResource },
        _ => null
    };

    internal static async Task<bool> Change(TaskQueueViewModel vm, string method, string? key, Func<bool> current)
    {
        var processor = vm.Processor;
        if (processor.IsConnecting) throw new PageError("busy");
        switch (method)
        {
            case "controller.select":
                vm.SelectedController = vm.ControllerOptions.SingleOrDefault(c => c.Name == key && key != null)
                    ?? throw new PageError("unknown_controller");
                return vm.SelectedController.Name == key;
            case "controller.selectDevice":
                var device = vm.Devices.FirstOrDefault(d => d is not EmptyDevicePlaceholder && PageTasks.Id(d) == key)
                    ?? throw new PageError("unknown_device");
                vm.CurrentDevice = device;
                return ReferenceEquals(device, vm.CurrentDevice);
            case "controller.refresh":
                if (!vm.RequiresDeviceSelection) return false;
                await Task.Run(() => vm.AutoDetectDevice(showToast: false));
                return current();
            case "controller.connect":
            case "controller.reconnect":
                if (method == "controller.connect" && processor.IsMainControllerConnected()) return true;
                if (!vm.ReconnectCommand.CanExecute(null)) return false;
                await vm.ReconnectCommand.ExecuteAsync(null);
                return current() && processor.IsMainControllerConnected();
            case "controller.disconnect":
                await processor.ResetTaskerAsync(() => current() && !vm.IsRunning && !processor.IsTaskRunActive);
                return current() && !processor.IsMainControllerConnected();
            case "resource.select":
                if (string.IsNullOrEmpty(key) || !vm.CurrentResources.Any(r => r.Name == key)) throw new PageError("unknown_resource");
                vm.CurrentResource = key;
                return vm.CurrentResource == key;
            default: throw new PageError("unknown_method");
        }
    }
}
