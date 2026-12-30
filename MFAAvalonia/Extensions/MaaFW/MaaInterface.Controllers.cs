using MaaFramework.Binding;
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

        internal IosConnectionMethod ConnectionMethod() => Connection switch
        {
            null or "Auto" => IosConnectionMethod.Auto, "USB" => IosConnectionMethod.USB, "WiFi" => IosConnectionMethod.WiFi,
            _ => throw new InvalidDataException($"ios.connection: {Connection}")
        };

        internal IosScreencapMethods CaptureMethods() => ScreenCap == null ? IosScreencapMethods.Default :
            ScreenCap.Split(['|', ','], StringSplitOptions.TrimEntries).Aggregate(IosScreencapMethods.None, (mask, method) => mask | (method switch
            {
                "Stream" => IosScreencapMethods.Stream, "ScreenshotService" => IosScreencapMethods.ScreenshotService,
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

        [JsonIgnore] internal bool RequiresGamescope => ScreenCap == "PipeWire" || Input == "Libei";
        [JsonIgnore] internal bool RequiresSocketSelection => ScreenCap == "Weston"
            || ((ScreenCap is null or "Wlr" or "ExtImage" || Input is null or "Wlr")
                && string.IsNullOrWhiteSpace(WlrSocketPath));
        [JsonIgnore] internal bool SupportsPipeWireSource => ScreenCap != "PipeWire" || PipeWireSource is null or "Gamescope";

        internal bool CanUseGamescope(GamescopeInstanceInfo instance) =>
            (ScreenCap != "PipeWire" || instance.PipeWireNodeId != 0)
            && (Input != "Libei" || !string.IsNullOrWhiteSpace(instance.EisSocketPath));

        internal JObject CreateConfig(string? selectedSocket, GamescopeInstanceInfo? gamescope = null)
        {
            var capture = ScreenCap switch
            {
                null or "Wlr" => LinuxScreencapMethod.Wlr,
                "ExtImage" => LinuxScreencapMethod.ExtImage,
                "PipeWire" => LinuxScreencapMethod.PipeWire,
                "Weston" => LinuxScreencapMethod.Weston,
                _ => throw new NotSupportedException($"linux.screencap: {ScreenCap}")
            };
            var input = Input switch
            {
                null or "Wlr" => LinuxInputMethod.Wlr,
                "UInput" => LinuxInputMethod.UInput,
                "Libei" => LinuxInputMethod.Libei,
                "None" => LinuxInputMethod.None,
                _ => throw new NotSupportedException($"linux.input: {Input}")
            };
            if (!SupportsPipeWireSource)
                throw new NotSupportedException($"linux.pipewire_source: {PipeWireSource}");

            var config = new JObject
            {
                ["screencap_method"] = (ulong)capture, ["input_method"] = (ulong)input,
                ["use_win32_vk_code"] = UseWin32VkCode
            };
            if (capture is LinuxScreencapMethod.Wlr or LinuxScreencapMethod.ExtImage or LinuxScreencapMethod.Weston
                || input == LinuxInputMethod.Wlr)
            {
                var socket = RequiresSocketSelection ? selectedSocket : WlrSocketPath;
                if (string.IsNullOrWhiteSpace(socket)) throw new InvalidDataException("未选择 Wayland socket。");
                config[capture == LinuxScreencapMethod.Weston ? "weston_socket_path" : "wlr_socket_path"] = socket;
            }
            if (RequiresGamescope && (gamescope == null || !CanUseGamescope(gamescope)))
                throw new InvalidDataException("未选择支持所需截图或输入方式的 Gamescope 实例。");
            if (capture == LinuxScreencapMethod.PipeWire)
                config["pw_node_id"] = gamescope!.PipeWireNodeId;
            if (input == LinuxInputMethod.Libei)
                config["eis_socket_path"] = gamescope!.EisSocketPath;
            return config;
        }
    }

    public partial class MaaResourceController
    {
        [JsonIgnore] public bool DeferredBinding => ControllerType == MaaControllerTypes.Win32 && Win32?.DeferredBinding == true;
        [JsonIgnore] public bool RequiresTarget => !DeferredBinding && ControllerType is not
            (MaaControllerTypes.None or MaaControllerTypes.PlayCover or MaaControllerTypes.Custom or MaaControllerTypes.Win32ChildSession)
            && !(ControllerType == MaaControllerTypes.IOS && !string.IsNullOrWhiteSpace(IOS?.Udid))
            && !(ControllerType == MaaControllerTypes.Linux && Linux is { RequiresSocketSelection: false, RequiresGamescope: false });

        internal bool SupportsHost(string host)
        {
            // The 6.0.0 runtime does not provide Browser, HarmonyOS, ChildSession Provider or Gesture.
            // Never pass unsupported definitions to the legacy Adb/Win32 fallback.
            return ControllerType switch
            {
                MaaControllerTypes.Adb => true,
                MaaControllerTypes.Win32 or MaaControllerTypes.Gamepad => host == "windows",
                MaaControllerTypes.PlayCover => host == "macos",
                MaaControllerTypes.MacOS => host == "macos" && MacOS?.Input?.ToString() is not ("Gesture" or "4"),
                MaaControllerTypes.WlRoots => host == "linux",
                // Only direct Gamescope capture is enabled; Portal needs a safe FD handoff to the native controller.
                MaaControllerTypes.Linux => host == "linux" && Linux?.SupportsPipeWireSource != false,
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
