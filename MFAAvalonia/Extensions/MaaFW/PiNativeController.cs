using MaaFramework.Binding;
using Newtonsoft.Json;
using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;

namespace MFAAvalonia.Extensions.MaaFW;

internal sealed record IOSDeviceInfo(string Udid, string Name)
{
    public override string ToString() => string.IsNullOrWhiteSpace(Name) ? Udid : $"{Name} ({Udid})";
}

// TODO(binding): replace these v6.0 C API shims when Maa.Framework exposes the factories.
// Ownership and release stay with MaaController. The main session calls LinkStart exactly once.
internal sealed class PiNativeController : MaaController
{
    private PiNativeController(nint handle)
    {
        if (handle == 0) throw new InvalidOperationException("MaaFramework 未能创建控制器，请检查模块及配置。");
        SetHandle(handle, needReleased: true);
    }

    internal static MaaController DeferredWindow(MaaInterface.MaaResourceControllerWin32 options, DesktopWindowCoreConfig config)
    {
        if (!options.DeferredBinding || options.ClassRegex != null || options.WindowRegex != null)
            throw new InvalidDataException("win32.deferred_binding 不能与 class_regex 或 window_regex 同时使用。");
        return new PiNativeController(MaaWin32ControllerCreate(0, (ulong)config.ScreenCap, (ulong)config.Mouse, (ulong)config.KeyBoard));
    }

    internal static MaaController Custom(MaaInterface.MaaResourceControllerCustom? custom, string projectDirectory)
    {
        if (custom == null) throw new InvalidDataException("缺少 custom.library。");
        var path = custom.ResolveLibrary(projectDirectory);
        if (!File.Exists(path)) throw new FileNotFoundException("未找到项目控制器动态库。", path);
        // Only bundled libraries, never a symlink to an external plugin tree.
        for (FileSystemInfo? item = new FileInfo(path); item != null && item.FullName != projectDirectory;
             item = item is FileInfo file ? file.Directory : ((DirectoryInfo)item).Parent)
            if ((item.Attributes & FileAttributes.ReparsePoint) != 0)
                throw new InvalidDataException("custom.library 路径包含符号链接。");
        return new PiNativeController(MaaCustomControllerCreateFromLibrary(path, custom.Config?.ToString(Formatting.None) ?? "{}"));
    }

    internal static MaaController Linux(MaaInterface.MaaResourceControllerLinux options, string? socket)
        => new PiNativeController(MaaLinuxControllerCreate(options.CreateConfig(socket).ToString(Formatting.None)));

    internal static MaaController IOS(MaaInterface.MaaResourceControllerIOS options, IOSDeviceInfo? selected)
    {
        var udid = string.IsNullOrWhiteSpace(options.Udid) ? selected?.Udid : options.Udid;
        if (string.IsNullOrWhiteSpace(udid)) throw new InvalidDataException("未选择 iOS 设备。");
        return new PiNativeController(MaaIOSControllerCreate(udid, options.CaptureMethods(), options.ConnectionMethod(),
            options.Config?.ToString(Formatting.None) ?? "{}"));
    }

    internal static List<IOSDeviceInfo> FindIOS(MaaInterface.MaaResourceControllerIOS options)
    {
        var list = MaaToolkitIOSDeviceListCreate();
        if (list == 0) throw new InvalidOperationException("无法创建 iOS 设备列表。");
        try
        {
            if (MaaToolkitIOSDeviceFindWithOptions(options.ConnectionMethod(), options.Config?.ToString(Formatting.None) ?? "{}", 0, 0, list) == 0)
                throw new InvalidOperationException("iOS 设备枚举失败，请确认 xdb Server 已启动。");
            var devices = new List<IOSDeviceInfo>();
            var count = MaaToolkitIOSDeviceListSize(list);
            for (ulong i = 0; i < count; ++i)
            {
                var device = MaaToolkitIOSDeviceListAt(list, i);
                if (device == 0) continue;
                var udid = Marshal.PtrToStringUTF8(MaaToolkitIOSDeviceGetUdid(device));
                if (!string.IsNullOrWhiteSpace(udid))
                    devices.Add(new(udid, Marshal.PtrToStringUTF8(MaaToolkitIOSDeviceGetName(device)) ?? ""));
            }
            return devices;
        }
        finally { MaaToolkitIOSDeviceListDestroy(list); }
    }

    [DllImport("MaaFramework")] private static extern nint MaaWin32ControllerCreate(nint hwnd, ulong capture, ulong mouse, ulong keyboard);
    [DllImport("MaaFramework")] private static extern nint MaaCustomControllerCreateFromLibrary(
        [MarshalAs(UnmanagedType.LPUTF8Str)] string path, [MarshalAs(UnmanagedType.LPUTF8Str)] string config);
    [DllImport("MaaFramework")] private static extern nint MaaLinuxControllerCreate([MarshalAs(UnmanagedType.LPUTF8Str)] string config);
    [DllImport("MaaFramework")] private static extern nint MaaIOSControllerCreate([MarshalAs(UnmanagedType.LPUTF8Str)] string udid,
        ulong capture, int connection, [MarshalAs(UnmanagedType.LPUTF8Str)] string config);
    [DllImport("MaaToolkit")] private static extern nint MaaToolkitIOSDeviceListCreate();
    [DllImport("MaaToolkit")] private static extern void MaaToolkitIOSDeviceListDestroy(nint list);
    [DllImport("MaaToolkit")] private static extern byte MaaToolkitIOSDeviceFindWithOptions(int connection,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string options, nint cancel, nint user, nint list);
    [DllImport("MaaToolkit")] private static extern ulong MaaToolkitIOSDeviceListSize(nint list);
    [DllImport("MaaToolkit")] private static extern nint MaaToolkitIOSDeviceListAt(nint list, ulong index);
    [DllImport("MaaToolkit")] private static extern nint MaaToolkitIOSDeviceGetUdid(nint device);
    [DllImport("MaaToolkit")] private static extern nint MaaToolkitIOSDeviceGetName(nint device);
}
