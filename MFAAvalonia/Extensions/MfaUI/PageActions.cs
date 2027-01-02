using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Avalonia.Media.Imaging;
using Avalonia.Controls;
using Avalonia.Media;
using System.Collections.Generic;
using MFAAvalonia.Extensions.MaaFW;
using MFAAvalonia.Helper;
using SukiUI.Controls;
using SukiUI.MessageBox;

namespace MFAAvalonia.Extensions.MfaUI;

internal sealed class PageActions(ExtensionPage page, Func<bool> active, ExtensionMenu? menu)
{
    private static bool Chinese => LanguageHelper.CurrentLanguage.StartsWith("zh");
    private HashSet<string>? _nodeNames = [];
    internal bool AcceptNode(string name) => _nodeNames == null || _nodeNames.Contains(name);
    private long _lastToast;
    private object? _previewTasker;
    private long _lastFrame;
    public void StopPreview() => _previewTasker = null;

    private static async Task ObservePipeline(Task<object> job)
    {
        try { await job; }
        catch (Exception ex) { LoggerHelper.Warning($"MFA pipeline: {ex.Message}"); }
    }

    private async Task<object> ShowUi(string method, JsonElement args)
    {
        var title = args.TryGetProperty("title", out var field) ? field.GetString() : "";
        var message = args.GetProperty("message").GetString();
        if (title?.Length > 100 || message is not { Length: > 0 and <= 1000 }) throw new PageError("invalid_arguments");
        var heading = $"[{page.Name}] {title}";
        if (method == "ui.toast")
        {
            if (_lastToast != 0 && Environment.TickCount64 - _lastToast < 500) throw new PageError("rate_limited");
            _lastToast = Environment.TickCount64;
            var duration = args.TryGetProperty("duration", out var ms) ? Math.Clamp(ms.GetInt32() / 1000, 1, 10) : 3;
            switch (args.TryGetProperty("type", out var type) ? type.GetString() : "info")
            {
                case "success": ToastHelper.Success(heading, message, duration); break;
                case "warning": ToastHelper.Warn(heading, message, duration); break;
                case "error": ToastHelper.Error(heading, message, duration); break;
                default: ToastHelper.Info(heading, message, duration); break;
            }
            return true;
        }
        var result = await SukiMessageBox.ShowDialog(new SukiMessageBoxHost
        {
            Content = message,
            ActionButtonsPreset = method == "ui.alert" ? SukiMessageBoxButtons.OK : SukiMessageBoxButtons.YesNo
        }, new SukiMessageBoxOptions { Title = heading });
        return method == "ui.alert" || result is SukiMessageBoxResult.Yes;
    }

    public async Task<object> ExecuteAsync(string method, string? name)
    {
        if (method == "node.subscribe")
        {
            _nodeNames = JsonSerializer.Deserialize<HashSet<string>>(name ?? "null");
            return true;
        }
        if (method == "tabs.list") return menu?.ListTabs() ?? Array.Empty<object>();
        if (method == "tabs.current") return menu?.CurrentTab!;
        if (method is "tabs.open" or "tabs.home") return (object?)menu?.PrepareNavigation(method == "tabs.home" ? menu.HomeTab : name) ?? false;
        if (method == "preview.start") StopPreview();
        if (method == "preview.stop") { StopPreview(); return true; }
        if (method == "tabs.setBadge") return menu?.SetBadge(page, JsonSerializer.Deserialize<int>(name!)) ?? false;
        if (method == "tabs.send")
        {
            var message = JsonSerializer.Deserialize<JsonElement>(name!);
            return menu?.Send(page, message.GetProperty("id").GetString(), message.GetProperty("data")) ?? false;
        }
        if (method is "recognition.run" or "pipeline.run" && !page.CanInvoke(method, name)) throw new PageError("node_not_allowed");
        if (method.StartsWith("data."))
        {
            var request = JsonSerializer.Deserialize<JsonElement>(name!);
            var output = await Task.Run(() => PageData.Read(AppPaths.DataRoot, page, method, request));
            if (!active()) throw new PageError("inactive_page");
            if (method != "data.openReport") return output;
            if (output is PageData.HtmlReport report)
            {
                if (Instances.TopLevel is not Window owner) throw new PageError("report_unavailable");
                var confirmation = await SukiMessageBox.ShowDialog(new SukiMessageBoxHost
                {
                    Content = (Chinese ? "在独立窗口打开 HTML 报告？报告可运行脚本并访问网络。" :
                        "Open this HTML report in a separate window? It can run scripts and access the network.")
                        + "\n" + report.Source.LocalPath,
                    ActionButtonsPreset = SukiMessageBoxButtons.YesNo, IconPreset = SukiMessageBoxIcons.Warning
                }, new SukiMessageBoxOptions { Title = page.Name });
                if (confirmation is not SukiMessageBoxResult.Yes || !active()) return false;
                var verified = await Task.Run(() => PageData.Read(AppPaths.DataRoot, page, method, request));
                if (!active() || !report.Equals(verified)) return false;
                PageHost.OpenReport(owner, report);
                return true;
            }
            await SukiMessageBox.ShowDialog(new SukiMessageBoxHost
            {
                Content = new ScrollViewer { MaxHeight = 480, MaxWidth = 760,
                    Content = new SelectableTextBlock { Text = (string)output, TextWrapping = TextWrapping.Wrap } },
                ActionButtonsPreset = SukiMessageBoxButtons.OK
            }, new SukiMessageBoxOptions { Title = $"[{page.Name}] {request.GetProperty("path").GetString()}" });
            return true;
        }
        var args = method.StartsWith("ui.") || method.StartsWith("storage.") || method.StartsWith("option.") ||
                   method is "tabs.openTask" or "task.check" or "task.checkAll" or "task.runMany" or "task.reorder"
            ? JsonSerializer.Deserialize<JsonElement>(name ?? "null") : default;
        if (method.StartsWith("storage.")) return PageStorage.Execute(AppPaths.ConfigDirectory, page.Name, method, args);
        if (method.StartsWith("ui.")) return await ShowUi(method, args);

        var bar = Instances.InstanceTabBarViewModel;
        var tab = bar.ActiveTab ?? throw new PageError("no_instance");
        if (method == "instance.list") return bar.Tabs.Select(t => new { id = t.InstanceId, name = t.Name, active = t == tab, running = t.IsRunning || t.Processor.IsTaskRunActive }).ToArray();
        if (method == "instance.current") return new { id = tab.InstanceId, name = tab.Name, running = tab.IsRunning || tab.Processor.IsTaskRunActive };
        var vm = tab.TaskQueueViewModel ?? throw new PageError("no_instance");
        var processor = vm.Processor;
        var tasker = processor.MaaTasker;
        bool Current() => active() && bar.ActiveTab == tab && tab.TaskQueueViewModel == vm;
        var tasks = vm.TaskItemViewModels.Where(PageTasks.IsTask);
        if (method == "tabs.openTask")
        {
            if (!page.Allows("task.list")) throw new PageError("permission_denied");
            var targetRow = PageTasks.Find(vm, args.GetProperty("task").GetString());
            var key = args.TryGetProperty("option", out var field) ? field.GetString() : null;
            if (key != null && !page.Allows("option.schema")) throw new PageError("permission_denied");
            var option = key == null ? null : PageOptions.ActivePath(vm, targetRow, key);
            return (object?)menu?.PrepareTask(vm, targetRow, option) ?? false;
        }
        MaaInterface.MaaInterfacePreset? preset = null;
        if (method.StartsWith("preset."))
        {
            var presets = (vm.TaskCatalogue?.Preset ?? []).Where(p => p.Task != null && !string.IsNullOrEmpty(p.Name)
                && p.IsApplicableTo(vm.GetCurrentControllerName(), vm.CurrentResource)).ToArray();
            static object Describe(MaaInterface.MaaInterfacePreset p) => new { name = p.Name,
                label = LanguageHelper.GetLocalizedDisplayName(p.Label, p.Name!), count = p.Task!.Count };
            if (method == "preset.list") return presets.Select(Describe).ToArray();
            preset = presets.SingleOrDefault(p => p.Name == name) ?? throw new PageError("unknown_preset");
            if (method == "preset.get") return new { name = preset.Name,
                label = LanguageHelper.GetLocalizedDisplayName(preset.Label, preset.Name!),
                tasks = preset.Task!.Select(t => new { name = t.Name, enabled = t.Enabled }).ToArray() };
        }
        switch (method)
        {
            case "tasker.current":
                var snapshot = await Task.Run(processor.PageTaskerSnapshot);
                return Current() && processor.MaaTasker == tasker ? snapshot! : null!;
            case "history.list": case "history.stats":
                var history = await PageHistory.Read(PageHistory.FileFor(tab.InstanceId));
                if (!Current()) throw new PageError("inactive_instance");
                return method == "history.stats" ? PageHistory.Stats(history) : history;
            case "controller.isConnected": case "controller.current": case "status":
                var connected = await Task.Run(processor.IsMainControllerConnected);
                if (!Current() || tasker != processor.MaaTasker) throw new PageError("inactive_instance");
                if (method == "controller.isConnected") return connected;
                if (method == "controller.current") return PageDevices.Current(vm, connected);
                return new { instance = tab.Name, resource = vm.CurrentResource, controller = vm.GetCurrentControllerName(),
                    connected, running = vm.IsRunning || processor.IsTaskRunActive };
            case "task.list": return tasks.Select(PageTasks.Describe).ToArray();
            case "task.current": return tasks.Where(t => t.IsRunRunning).Select(PageTasks.Describe).FirstOrDefault()!;
            case "task.progress": return PageTasks.Progress(vm);
            case "task.get": return PageTasks.Describe(PageTasks.Find(vm, name));
            case "log.list": return vm.LogItemViewModels.TakeLast(100).Select(l => new { time = l.Time, message = l.Content }).ToArray();
        }
        if (PageDevices.Read(vm, method) is { } data) return data;
        var target = method.StartsWith("option.") || method == "task.check" ? args.GetProperty("task").GetString() : name;
        var row = method.StartsWith("option.") || method is "task.check" or "task.run" ? PageTasks.Find(vm, target) : null;
        if (method is "option.get" or "option.schema" or "option.validate") return PageOptions.Execute(vm, row!, method, args);
        var rows = method is "task.runMany" or "task.reorder" ? PageTasks.ResolveMany(vm, args) : null;
        if (method == "task.run") rows = [row!];
        var queue = vm.TaskItemViewModels;
        var resource = vm.CurrentResource;
        var controller = vm.SelectedController;
        var device = vm.CurrentDevice;
        var instanceTarget = method is "instance.switch" or "instance.close"
            ? bar.Tabs.SingleOrDefault(t => t.InstanceId == name) ?? throw new PageError("no_instance") : null;
        bool CanExecute() => Current() && queue == vm.TaskItemViewModels && resource == vm.CurrentResource &&
            controller == vm.SelectedController && ReferenceEquals(device, vm.CurrentDevice) &&
            (instanceTarget == null || bar.Tabs.Contains(instanceTarget)) &&
            (method is not ("preview.start" or "preview.frame" or "screenshot" or "recognition.run" or "pipeline.run") || tasker == processor.MaaTasker) &&
            (method is "task.stop" or "screenshot" or "preview.start" or "preview.frame" or "instance.switch" or "instance.create" or "instance.close" || (!vm.IsRunning && !processor.IsTaskRunActive));
        if (!CanExecute()) throw new PageError("busy");
        if (method is "preview.frame" or "preview.start" or "recognition.run" or "pipeline.run" &&
            (tasker == null || !processor.IsMainControllerConnected())) throw new PageError("disconnected");
        if (method == "preview.frame")
        {
            if (_previewTasker != tasker) throw new PageError("preview_inactive");
            if (Environment.TickCount64 - _lastFrame < 240) throw new PageError("rate_limited");
            _lastFrame = Environment.TickCount64;
            return await Capture(true);
        }
        async Task<object> Capture(bool live)
        {
            if (!processor.IsMainControllerConnected()) return false;
            var image = await Task.Run(() =>
            {
                using var bitmap = live ? processor.GetLiveView(false) : processor.GetBitmapImage(false);
                if (bitmap == null) return null;
                using var stream = new MemoryStream();
                bitmap.Save(stream, new PngBitmapEncoderOptions());
                return "data:image/png;base64," + Convert.ToBase64String(stream.GetBuffer(), 0, (int)stream.Length);
            });
            if (!CanExecute() || image == null || (live && _previewTasker != tasker)) return false;
            return image;
        }
        var detail = method switch
        {
            "task.run" or "task.runMany" => (Chinese ? "运行任务：" : "Run: ") + string.Join(", ", rows!.Select(t => t.Name)),
            "recognition.run" => (Chinese ? "截图并分享识别结果：" : "Capture and share recognition result: ") + name,
            "preset.apply" => (Chinese ? "应用预设并替换当前任务列表：" : "Apply preset and replace the task list: ") + preset!.Name,
            "pipeline.run" => (Chinese ? "运行自动化入口：" : "Run automation entry: ") + name,
            "preview.start" => Chinese ? "持续分享设备画面，直到停止或离开页面（页面可能联网）" : "Share live device screen until stopped or hidden (page may access network)",
            "instance.create" => Chinese ? "新建实例" : "Create instance",
            "instance.close" => (Chinese ? "关闭实例：" : "Close instance: ") + instanceTarget!.Name,
            "task.start" => Chinese ? "启动已勾选任务" : "Start checked tasks",
            "task.stop" => Chinese ? "停止当前任务" : "Stop tasks",
            "screenshot" => Chinese ? "分享当前控制器截图（页面可能联网）" : "Share the controller screenshot (this page may access the network)",
            "task.check" or "task.checkAll" => (args.GetProperty("enabled").GetBoolean()
                ? (Chinese ? "勾选：" : "Check: ") : (Chinese ? "取消勾选：" : "Uncheck: ")) + (row?.Name ?? (Chinese ? "所有任务" : "All tasks")),
            "task.reorder" => (Chinese ? "更改任务顺序：" : "Reorder tasks: ") + string.Join(", ", rows!.Select(t => t.Name)),
            "option.setMany" or "option.reset" => (Chinese ? "修改任务参数：" : "Edit options: ") + row!.Name + " · " +
                string.Join(", ", args.GetProperty("values").EnumerateObject().Select(v => v.Name)),
            "resource.select" => (Chinese ? "切换资源：" : "Switch resource: ") + name,
            "instance.switch" => (Chinese ? "切换实例：" : "Switch instance: ") + instanceTarget!.Name,
            "controller.select" => (Chinese ? "切换控制器：" : "Select controller: ") + name,
            "controller.selectDevice" => (Chinese ? "切换设备：" : "Select device: ") + PageDevices.DeviceName(vm.Devices.Single(d => PageTasks.Id(d) == name)),
            "controller.refresh" => Chinese ? "刷新设备列表" : "Refresh devices",
            "controller.connect" or "controller.reconnect" => (Chinese ? "连接设备：" : "Connect: ") + vm.CurrentDeviceTooltipText,
            "controller.disconnect" => Chinese ? "断开设备连接" : "Disconnect controller",
            _ => throw new PageError("unknown_method")
        };
        var answer = await SukiMessageBox.ShowDialog(new SukiMessageBoxHost
        {
            Content = $"{page.Name} · {tab.Name}\n{detail}", ActionButtonsPreset = SukiMessageBoxButtons.YesNo,
            IconPreset = SukiMessageBoxIcons.Warning
        }, new SukiMessageBoxOptions { Title = Chinese ? "允许页面执行此操作？" : "Allow this page action?" });
        if (answer is not SukiMessageBoxResult.Yes || !CanExecute()) return false;
        if ((row != null && !queue.Contains(row)) || rows?.Any(t => !queue.Contains(t)) == true) return false;
        switch (method)
        {
            case "task.run": case "task.runMany": return rows!.All(t => t.IsTaskSupported) && vm.StartTaskCore(false, rows);
            case "task.start": return vm.StartTaskCore(true);
            case "task.stop":
                if (!vm.IsRunning && !processor.IsTaskRunActive) return false;
                vm.StopTask();
                return true;
            case "task.check": case "task.checkAll": return PageTasks.Check(vm, row, args.GetProperty("enabled").GetBoolean());
            case "task.reorder": return PageTasks.Reorder(vm, rows!);
            case "option.setMany": case "option.reset": return PageOptions.Execute(vm, row!, method, args);
            case "instance.switch":
                StopPreview();
                bar.SwitchToInstanceById(name!);
                return bar.ActiveTab?.InstanceId == name;
            case "instance.create":
                var before = bar.Tabs.Count;
                await bar.AddInstanceCoreAsync(null);
                return bar.Tabs.Count > before;
            case "instance.close":
                if (bar.Tabs.Count <= 1 || instanceTarget!.IsRunning || instanceTarget.Processor.IsTaskRunActive) return false;
                await bar.CloseInstance(instanceTarget);
                return !bar.Tabs.Contains(instanceTarget);
            case "preview.start": _previewTasker = tasker; _lastFrame = 0; return true;
            case "screenshot": return await Capture(false);
            case "recognition.run":
                var result = await processor.RunPageNode(tasker!, name!, true);
                return Current() && processor.MaaTasker == tasker ? result : false;
            case "preset.apply": return vm.TaskCatalogue?.Preset?.Contains(preset!) == true && vm.TryApplyPreset(preset!);
            case "pipeline.run":
                _ = ObservePipeline(processor.RunPageNode(tasker!, name!, false));
                return true;
            default: return await PageDevices.Change(vm, method, name, Current);
        }
    }
}
