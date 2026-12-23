using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using System;
using System.IO;
using System.Linq;

namespace MFAAvalonia.Extensions.MaaFW;

public partial class MaaInterface
{
    public sealed class MaaResourceControllerCustom
    {
        [JsonProperty("library")] public string? Library { get; set; }
        [JsonProperty("config")] public JObject? Config { get; set; }

        internal string ResolveLibrary(string projectDirectory)
        {
            if (string.IsNullOrWhiteSpace(Library) || Path.IsPathRooted(Library))
                throw new InvalidDataException("custom.library 必须是相对于 interface.json 的路径。");
            var root = Path.GetFullPath(projectDirectory);
            var path = Path.GetFullPath(Library, root);
            var relative = Path.GetRelativePath(root, path);
            if (relative == ".." || relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal)
                || Path.IsPathRooted(relative))
                throw new InvalidDataException("custom.library 不能指向项目目录之外。");
            return path;
        }
    }

    public sealed class MaaResourceControllerBrowser
    {
        [JsonProperty("connection")] public string? Connection { get; set; }
        [JsonProperty("input")] public string? Input { get; set; }
        [JsonProperty("url")] public string? Url { get; set; }
        [JsonProperty("url_regex")] public string? UrlRegex { get; set; }
        [JsonProperty("title_regex")] public string? TitleRegex { get; set; }
        [JsonProperty("endpoint")] public string? Endpoint { get; set; }
        [JsonProperty("headless")] public bool? Headless { get; set; }
        [JsonProperty("width")] public int? Width { get; set; }
        [JsonProperty("height")] public int? Height { get; set; }
    }

    public sealed class MaaResourceControllerIOS
    {
        [JsonProperty("udid")] public string? Udid { get; set; }
        [JsonProperty("connection")] public string? Connection { get; set; }
        [JsonProperty("config")] public JObject? Config { get; set; }
        [JsonProperty("screencap")] public string? ScreenCap { get; set; }

        internal int ConnectionMethod() => Connection switch
        {
            null or "Auto" => 0, "USB" => 1, "WiFi" => 2,
            _ => throw new InvalidDataException($"ios.connection: {Connection}")
        };

        internal ulong CaptureMethods() => ScreenCap == null ? ulong.MaxValue :
            ScreenCap.Split(['|', ','], StringSplitOptions.TrimEntries).Aggregate(0UL, (mask, method) => mask | (method switch
            {
                "Stream" => 1UL, "ScreenshotService" => 2UL,
                _ => throw new InvalidDataException($"ios.screencap: {method}")
            }));
    }

    public sealed class MaaResourceControllerLinux
    {
        [JsonProperty("screencap")] public string? ScreenCap { get; set; }
        [JsonProperty("input")] public string? Input { get; set; }
        [JsonProperty("wlr_socket_path")] public string? WlrSocketPath { get; set; }
        [JsonProperty("use_win32_vk_code")] public bool UseWin32VkCode { get; set; }
        [JsonProperty("pipewire_source")] public string? PipeWireSource { get; set; }

        internal JObject CreateConfig(string? selectedSocket)
        {
            var capture = ScreenCap switch
            {
                null or "Wlr" => 1, "ExtImage" => 2, "Weston" => 8,
                _ => throw new NotSupportedException($"linux.screencap: {ScreenCap}")
            };
            var input = Input switch
            {
                null or "Wlr" => 1, "UInput" => 2, "None" => 0,
                _ => throw new NotSupportedException($"linux.input: {Input}")
            };
            var socket = capture == 8 ? selectedSocket : WlrSocketPath ?? selectedSocket;
            if (string.IsNullOrWhiteSpace(socket)) throw new InvalidDataException("未选择 Wayland socket。");
            return new JObject
            {
                ["screencap_method"] = capture, ["input_method"] = input,
                ["use_win32_vk_code"] = UseWin32VkCode,
                [capture == 8 ? "weston_socket_path" : "wlr_socket_path"] = socket
            };
        }
    }

    public partial class MaaResourceController
    {
        [JsonIgnore] public bool DeferredBinding => ControllerType == MaaControllerTypes.Win32 && Win32?.DeferredBinding == true;
        [JsonIgnore] public bool RequiresTarget => !DeferredBinding && ControllerType is not
            (MaaControllerTypes.None or MaaControllerTypes.PlayCover or MaaControllerTypes.Custom or MaaControllerTypes.Win32ChildSession)
            && !(ControllerType == MaaControllerTypes.IOS && !string.IsNullOrWhiteSpace(IOS?.Udid))
            && !(ControllerType == MaaControllerTypes.Linux && Linux?.ScreenCap != "Weston" && !string.IsNullOrWhiteSpace(Linux?.WlrSocketPath));

        internal bool SupportsHost(string host)
        {
            // TODO(Maa.Framework): 6.0.0 lacks Browser, HarmonyOS, ChildSession Provider and Gesture.
            // Never pass unsupported definitions to the legacy Adb/Win32 fallback.
            return ControllerType switch
            {
                MaaControllerTypes.Adb => true,
                MaaControllerTypes.Win32 or MaaControllerTypes.Gamepad => host == "windows",
                MaaControllerTypes.PlayCover => host == "macos",
                MaaControllerTypes.MacOS => host == "macos" && MacOS?.Input?.ToString() is not ("Gesture" or "4"),
                MaaControllerTypes.WlRoots => host == "linux",
                // TODO(binding): PipeWire requires Gamescope/Portal session ownership and Libei discovery.
                MaaControllerTypes.Linux => host == "linux" && Linux?.ScreenCap != "PipeWire" && Linux?.Input != "Libei",
                MaaControllerTypes.IOS => host is "windows" or "macos" or "linux",
                MaaControllerTypes.Custom => (Platforms == null || (Platforms.Contains(host)
                    && Platforms.Distinct(StringComparer.Ordinal).Count() == Platforms.Count
                    && Platforms.All(p => p is "windows" or "linux" or "macos" or "android"))),
                _ => false
            };
        }

        internal bool SupportsCurrentHost() => SupportsHost(OperatingSystem.IsAndroid() ? "android" :
            OperatingSystem.IsWindows() ? "windows" : OperatingSystem.IsMacOS() ? "macos" :
            OperatingSystem.IsLinux() ? "linux" : "unknown");
    }
}
