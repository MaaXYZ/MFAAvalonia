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

    [Theory]
    [InlineData("Tasker.Task.Cancelled", "{}", 0)]
    [InlineData("Tasker.Task.Cancelled", "{task_id:23}", 23)]
    [InlineData("Tasker.Task.Succeeded", "{task_id:23,status:6000}", 23)]
    [InlineData("Tasker.Task.Failed", "{task_id:23,status:'MaaStatus_Cancelled'}", 23)]
    [InlineData("Tasker.Task.Failed", "{task_id:23,status:4000}", 0)]
    [InlineData("Node.Action.Cancelled", "{task_id:23}", 0)]
    [InlineData("Tasker.Task.Cancelled", "{task_id:'bad'}", 0)]
    public void CancellationIsScopedToTaskId(string message, string details, long expected)
        => Assert.Equal(expected, MaaProcessor.CancelledTaskId(message, details));

    [Fact]
    public async System.Threading.Tasks.Task CancelledJobStopsEvenWhenFailuresWouldContinue()
    {
        var task = new MFAAvalonia.Helper.ValueType.MFATask
        {
            MaaAction = () => System.Threading.Tasks.Task.FromResult((MaaJobStatus)6000),
            ContinueOnError = true
        };
        var result = await task.Run(default);
        Assert.Equal(MFAAvalonia.Helper.ValueType.MFATask.MFATaskStatus.STOPPED, result.Status);
        Assert.False(result.ContinueQueue);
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
