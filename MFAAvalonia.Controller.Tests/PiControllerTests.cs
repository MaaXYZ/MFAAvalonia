using MaaFramework.Binding;
using MFAAvalonia.Extensions.MaaFW;
using Newtonsoft.Json;
using System;
using System.IO;
using Xunit;
using PiDefinition = MFAAvalonia.Extensions.MaaFW.MaaInterface.MaaResourceController;

namespace MFAAvalonia.Controller.Tests;

public class PiControllerTests
{
    [Theory]
    [InlineData("Browser")]
    [InlineData("Win32ChildSession")]
    [InlineData("HarmonyOS")]
    public void UnavailableBackendsAreNotAdbOrWin32(string type)
    {
        var controller = new PiDefinition { Type = type };
        Assert.Equal(type, controller.ControllerType.ToString());
        Assert.False(controller.SupportsHost("windows"));
        Assert.False(controller.SupportsHost("linux"));
    }

    [Fact]
    public void CustomLibraryUsesProjectRootAndDeclaredPlatforms()
    {
        var custom = JsonConvert.DeserializeObject<PiDefinition>("""
            {"name":"local","type":"Custom","platforms":["windows"],"custom":{"library":"plugins/local.dll"}}
            """)!;
        Assert.True(custom.SupportsHost("windows"));
        Assert.False(custom.SupportsHost("linux"));
        Assert.False(custom.RequiresTarget);
        Assert.Equal(Path.GetFullPath("plugins/local.dll"), custom.Custom!.ResolveLibrary(Environment.CurrentDirectory));
        custom.Custom.Library = "../escape.dll";
        Assert.Throws<InvalidDataException>(() => custom.Custom.ResolveLibrary(Environment.CurrentDirectory));
        custom.Platforms = ["windows", "windows"];
        Assert.False(custom.SupportsHost("windows"));
    }

    [Fact]
    public void WestonUsesSelectedSocketOnlyInRuntimeConfig()
    {
        var linux = JsonConvert.DeserializeObject<PiDefinition>("""
            {"type":"Linux","linux":{"screencap":"Weston","input":"UInput","use_win32_vk_code":true}}
            """)!;
        Assert.True(linux.SupportsHost("linux"));
        Assert.True(linux.RequiresTarget);
        var config = linux.Linux!.CreateConfig("/run/test");
        Assert.Equal("/run/test", (string?)config["weston_socket_path"]);
        Assert.Null(config["wlr_socket_path"]);
        Assert.DoesNotContain("/run/test", JsonConvert.SerializeObject(linux));
    }

    [Fact]
    public void GamescopePipeWireAndLibeiUseDiscoveredValuesOnlyAtRuntime()
    {
        var linux = JsonConvert.DeserializeObject<PiDefinition>("""
            {"type":"Linux","linux":{"screencap":"PipeWire","input":"Libei"}}
            """)!;
        var instance = new GamescopeInstanceInfo(12, 71, "/run/gamescope-12-ei");
        Assert.True(linux.SupportsHost("linux"));
        Assert.False(linux.SupportsHost("windows"));
        Assert.True(linux.RequiresTarget);
        Assert.True(linux.Linux!.RequiresGamescope);
        Assert.False(linux.Linux.RequiresSocketSelection);
        Assert.True(linux.Linux.CanUseGamescope(instance));
        var config = linux.Linux.CreateConfig(null, instance);
        Assert.Equal((ulong)LinuxScreencapMethod.PipeWire, (ulong?)config["screencap_method"]);
        Assert.Equal((ulong)LinuxInputMethod.Libei, (ulong?)config["input_method"]);
        Assert.Equal(71u, (uint?)config["pw_node_id"]);
        Assert.Equal(instance.EisSocketPath, (string?)config["eis_socket_path"]);
        Assert.Null(config["pw_socket_fd"]);
        Assert.Null(config["wlr_socket_path"]);
        var manifest = JsonConvert.SerializeObject(linux);
        Assert.DoesNotContain("pw_node_id", manifest);
        Assert.DoesNotContain("eis_socket_path", manifest);
    }

    [Fact]
    public void GamescopeRejectsMissingCaptureNodeOrInputSocket()
    {
        var linux = new MaaInterface.MaaResourceControllerLinux { ScreenCap = "PipeWire", Input = "Libei" };
        Assert.Throws<InvalidDataException>(() => linux.CreateConfig(null));
        Assert.Throws<InvalidDataException>(() => linux.CreateConfig(null, new(1, 0, "/run/gamescope-1-ei")));
        Assert.Throws<InvalidDataException>(() => linux.CreateConfig(null, new(1, 42, "")));
    }

    [Fact]
    public void PipeWireWithWlrInputAlsoNeedsAWaylandSocket()
    {
        var linux = new MaaInterface.MaaResourceControllerLinux { ScreenCap = "PipeWire" };
        var instance = new GamescopeInstanceInfo(1, 42, "");
        Assert.True(linux.RequiresSocketSelection);
        Assert.True(linux.RequiresGamescope);
        Assert.Throws<InvalidDataException>(() => linux.CreateConfig(null, instance));
        Assert.Equal("wayland-1", (string?)linux.CreateConfig("wayland-1", instance)["wlr_socket_path"]);
        linux.WlrSocketPath = "wayland-2";
        Assert.False(linux.RequiresSocketSelection);
        Assert.Equal("wayland-2", (string?)linux.CreateConfig("wayland-1", instance)["wlr_socket_path"]);
    }

    [Fact]
    public void PortalDoesNotFallBackToGamescope()
    {
        var linux = new PiDefinition { Type = "Linux", Linux = new() { ScreenCap = "PipeWire", PipeWireSource = "Portal", Input = "None" } };
        Assert.False(linux.SupportsHost("linux"));
        Assert.Throws<NotSupportedException>(() => linux.Linux.CreateConfig(null, new(1, 42, "")));
        linux.Linux.ScreenCap = "Wlr"; // pipewire_source is ignored outside PipeWire.
        Assert.True(linux.SupportsHost("linux"));
    }

    [Fact]
    public void IosManifestMapsToManagedBindingEnums()
    {
        var ios = new MaaInterface.MaaResourceControllerIOS { Connection = "WiFi", ScreenCap = "Stream | ScreenshotService" };
        Assert.Equal(IosConnectionMethod.WiFi, ios.ConnectionMethod());
        Assert.Equal(IosScreencapMethods.Stream | IosScreencapMethods.ScreenshotService, ios.CaptureMethods());
        ios.ScreenCap = null;
        Assert.Equal(IosScreencapMethods.Default, ios.CaptureMethods());
    }

    [Fact]
    public async System.Threading.Tasks.Task CancelledJobStopsEvenWhenFailuresWouldContinue()
    {
        var task = new MFAAvalonia.Helper.ValueType.MFATask
        {
            MaaAction = () => System.Threading.Tasks.Task.FromResult(MaaJobStatus.Cancelled),
            ContinueOnError = true
        };
        var result = await task.Run(TestContext.Current.CancellationToken);
        Assert.Equal(MFAAvalonia.Helper.ValueType.MFATask.MFATaskStatus.STOPPED, result.Status);
        Assert.False(result.ContinueQueue);
    }

    [Theory]
    [InlineData("PostThreadMessage")]
    [InlineData(16L)]
    public void RemovedWin32InputMapsToPostMessage(object value)
    {
        Assert.Equal(Win32InputMethod.PostMessage, Win32InputCompatibility.Parse(value, keyboard: false));
        Assert.Equal(Win32InputMethod.PostMessage, Win32InputCompatibility.Parse(value, keyboard: true));
    }

    [Theory]
    [InlineData("AnchoredTouch")]
    [InlineData(1024L)]
    public void AnchoredTouchIsMouseOnly(object value)
    {
        Assert.Equal(Win32InputMethod.AnchoredTouch, Win32InputCompatibility.Parse(value, keyboard: false));
        Assert.Null(Win32InputCompatibility.Parse(value, keyboard: true));
    }

    [Fact]
    public void DeferredWindowRejectsFilters()
    {
        var controller = new PiDefinition { Type = "Win32", Win32 = new() { DeferredBinding = true, ClassRegex = "App" } };
        Assert.False(controller.RequiresTarget);
        Assert.Throws<InvalidDataException>(() => PiControllerFactory.DeferredWindow(controller.Win32, new()));
        controller.Win32.DeferredBinding = false;
        Assert.True(controller.RequiresTarget);
    }

    [Fact]
    public void DeferredWindowCanConnectWithoutAnHwnd()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var controller = PiControllerFactory.DeferredWindow(new() { DeferredBinding = true }, new());
        Assert.IsType<MaaWin32Controller>(controller);
        Assert.False(controller.IsConnected);
        Assert.Equal(MaaJobStatus.Succeeded, controller.LinkStart().Wait());
    }
}
