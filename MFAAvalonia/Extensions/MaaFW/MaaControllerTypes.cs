using System;

namespace MFAAvalonia.Extensions.MaaFW;
public enum MaaControllerTypes
{
    None = 0,
    Win32 = 1,
    Adb = 2,
    PlayCover = 4,
    Gamepad = 8,
    MacOS = 16,
    WlRoots = 32,
    Linux = 64,
    IOS = 128,
    HarmonyOS = 256,
    Browser = 512,
    Custom = 1024,
    Win32ChildSession = 2048,
}

public static class MaaControllerHelper
{
    extension(MaaControllerTypes controllerType)
    {
        public string ToResourceKey()
        {
            return controllerType switch
            {
                MaaControllerTypes.Win32 => "TabWin32",
                MaaControllerTypes.Adb => "TabADB",
                MaaControllerTypes.PlayCover => "TabPlayCover",
                MaaControllerTypes.Gamepad => "TabGamepad",
                MaaControllerTypes.MacOS => "TabMacOS",
                MaaControllerTypes.WlRoots => "WlRoots",
                _ => controllerType.ToString()
            };
        }
        public string ToJsonKey()
        {
            return controllerType switch
            {
                MaaControllerTypes.Win32 => "win32",
                MaaControllerTypes.Adb => "adb",
                MaaControllerTypes.PlayCover => "playcover",
                MaaControllerTypes.Gamepad => "gamepad",
                MaaControllerTypes.MacOS => "macos",
                MaaControllerTypes.WlRoots => "wlroots",
                _ => controllerType.ToString().ToLowerInvariant()
            };
        }
    }

    public static MaaControllerTypes ToMaaControllerTypes(this string? type, MaaControllerTypes defaultValue = MaaControllerTypes.Adb)
    {
        if (string.IsNullOrWhiteSpace(type))
            return defaultValue;
        if (Enum.TryParse<MaaControllerTypes>(type, true, out var known) && Enum.IsDefined(known))
            return known;
        if (type.Contains("playcover", StringComparison.OrdinalIgnoreCase))
            return MaaControllerTypes.PlayCover;
        if (type.Contains("gamepad", StringComparison.OrdinalIgnoreCase))
            return MaaControllerTypes.Gamepad;
        if (type.Contains("macos", StringComparison.OrdinalIgnoreCase))
            return MaaControllerTypes.MacOS;
        if (type.Contains("wlroots", StringComparison.OrdinalIgnoreCase))
            return MaaControllerTypes.WlRoots;
        if (type.Contains("win32", StringComparison.OrdinalIgnoreCase))
            return MaaControllerTypes.Win32;
        if (type.Contains("adb", StringComparison.OrdinalIgnoreCase))
            return MaaControllerTypes.Adb;
        return defaultValue;
    }
}

