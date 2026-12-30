using MaaFramework.Binding;
using Newtonsoft.Json;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;

namespace MFAAvalonia.Extensions.MaaFW;

// Construct unlinked controllers: MaaProcessor owns the connection job and disposal.
internal static class PiControllerFactory
{
    internal static MaaController DeferredWindow(MaaInterface.MaaResourceControllerWin32 options, DesktopWindowCoreConfig config)
    {
        if (!options.DeferredBinding || options.ClassRegex != null || options.WindowRegex != null)
            throw new InvalidDataException("win32.deferred_binding 不能与 class_regex 或 window_regex 同时使用。");
        var controller = new MaaWin32Controller(0, config.ScreenCap, config.Mouse, config.KeyBoard, LinkOption.None);
        if (!controller.IsInvalid) return controller;
        controller.Dispose();
        throw new InvalidOperationException("MaaFramework 未能创建延迟绑定控制器。");
    }

    internal static MaaController Custom(MaaInterface.MaaResourceControllerCustom? custom, string projectDirectory)
    {
        if (custom == null) throw new InvalidDataException("缺少 custom.library。");
        var root = Path.GetFullPath(projectDirectory);
        var path = custom.ResolveLibrary(root);
        if (!File.Exists(path)) throw new FileNotFoundException("未找到项目控制器动态库。", path);
        // Only bundled libraries, never a symlink to an external plugin tree.
        for (FileSystemInfo? item = new FileInfo(path); item != null && Path.GetRelativePath(root, item.FullName) != ".";
             item = item is FileInfo file ? file.Directory : ((DirectoryInfo)item).Parent)
            if ((item.Attributes & FileAttributes.ReparsePoint) != 0)
                throw new InvalidDataException("custom.library 路径包含符号链接。");
        return new MaaLibraryController(path, custom.Config?.ToString(Formatting.None) ?? "{}", LinkOption.None);
    }

    internal static MaaController Linux(MaaInterface.MaaResourceControllerLinux options, LinuxTargetInfo? target)
    {
        // PipeWire node IDs and EIS sockets can change when Gamescope restarts.
        var gamescope = options.RequiresGamescope && target?.GamescopeDisplay is uint display
            ? MaaProcessor.Toolkit.FindGamescopeInstances().FirstOrDefault(instance =>
                instance.DisplayNumber == display && options.CanUseGamescope(instance))
            : null;
        return new MaaLinuxController(options.CreateConfig(target?.SocketPath, gamescope).ToString(Formatting.None), LinkOption.None);
    }

    internal static MaaController IOS(MaaInterface.MaaResourceControllerIOS options, IOSDeviceInfo? selected)
    {
        var udid = string.IsNullOrWhiteSpace(options.Udid) ? selected?.Udid : options.Udid;
        if (string.IsNullOrWhiteSpace(udid)) throw new InvalidDataException("未选择 iOS 设备。");
        return new MaaIosController(udid, options.CaptureMethods(), options.ConnectionMethod(),
            options.Config?.ToString(Formatting.None) ?? "{}", LinkOption.None);
    }

    internal static List<IOSDeviceInfo> FindIOS(MaaInterface.MaaResourceControllerIOS options, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var success = MaaProcessor.Toolkit.IosDevice.Find(out var devices, out var warnings, options.ConnectionMethod(),
            options.Config?.ToString(Formatting.None) ?? "{}", token);
        token.ThrowIfCancellationRequested();
        if (!success)
            throw new InvalidOperationException(string.IsNullOrWhiteSpace(warnings)
                ? "iOS 设备枚举失败，请确认 xdb Server 已启动。" : $"iOS 设备枚举失败：{warnings}");
        return devices.Where(device => !string.IsNullOrWhiteSpace(device.Udid))
            .Select(device => new IOSDeviceInfo(device.Udid, device.Name)).ToList();
    }
}
