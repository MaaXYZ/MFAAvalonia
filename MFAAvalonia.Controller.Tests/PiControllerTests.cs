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
        Assert.Throws<InvalidDataException>(() => PiNativeController.DeferredWindow(controller.Win32, new()));
        controller.Win32.DeferredBinding = false;
        Assert.True(controller.RequiresTarget);
    }

    [Fact]
    public void DeferredWindowCanConnectWithoutAnHwnd()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var controller = PiNativeController.DeferredWindow(new() { DeferredBinding = true }, new());
        Assert.Equal(MaaJobStatus.Succeeded, controller.LinkStart().Wait());
    }
}
