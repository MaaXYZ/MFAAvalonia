using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Avalonia.Media.Imaging;
using MFAAvalonia.Helper;
using MFAAvalonia.Helper.ValueType;
using SukiUI.Controls;
using SukiUI.MessageBox;

namespace MFAAvalonia.Extensions.MfaUI;

// One bridge per local document, never shared with remote pages or subsequent navigations.
internal sealed class PageBridge(ExtensionPage page, Func<bool> active, Func<string, string?, Task<object>> execute)
{
    public string Token { get; } = Guid.NewGuid().ToString("N");
    private bool _busy;

    public async Task<string?> ReceiveAsync(string? body)
    {
        if (body is not { Length: > 0 and <= 8192 }) return null;
        try
        {
            using var request = JsonDocument.Parse(body, new JsonDocumentOptions { MaxDepth = 4 });
            var message = request.RootElement;
            if (message.ValueKind != JsonValueKind.Object || !message.TryGetProperty("token", out var token)
                || token.GetString() != Token) return null;
            int id = message.GetProperty("id").GetInt32();
            var method = message.GetProperty("method").GetString() ?? "";
            object? result = null;
            string? error = null;
            if (!active()) error = "inactive_page";
            else if (!page.Allows(method)) error = "permission_denied";
            else if (_busy) error = "busy";
            else
            {
                _busy = true;
                try
                {
                    var name = message.TryGetProperty("name", out var value) ? value.GetString() : null;
                    result = await execute(method, name);
                }
                catch (Exception ex)
                {
                    LoggerHelper.Warning($"MFA Pages {page.Name} {method}: {ex.Message}");
                    error = "operation_failed";
                }
                finally { _busy = false; }
            }
            if (!active()) { result = null; error = "inactive_page"; }
            return JsonSerializer.Serialize(new { id, result, error, document = Token[..12] });
        }
        catch (Exception ex)
        {
            LoggerHelper.Warning($"MFA Pages {page.Name}: {ex.Message}");
            return null;
        }
    }
}

internal sealed class PageActions(ExtensionPage page, Func<bool> active)
{
    public async Task<object> ExecuteAsync(string method, string? name)
    {
        var tab = Instances.InstanceTabBarViewModel.ActiveTab;
        var vm = tab?.TaskQueueViewModel ?? throw new InvalidOperationException("No active instance");
        var processor = vm.Processor;
        bool Current() => active() && Instances.InstanceTabBarViewModel.ActiveTab?.TaskQueueViewModel == vm;
        var tasks = vm.TaskItemViewModels.Where(t => !t.IsResourceOptionItem && t.InterfaceItem != null);
        if (method == "status") return new
        {
            instance = tab.Name, resource = vm.CurrentResource, controller = vm.GetCurrentControllerName(),
            connected = processor.IsMainControllerConnected(), running = vm.IsRunning || processor.IsTaskRunActive
        };
        if (method == "task.list") return tasks.Select(t => new
        {
            name = t.InterfaceItem!.Name, label = t.Name, enabled = t.IsChecked, supported = t.IsTaskSupported
        }).ToArray();

        DragItemViewModel? selected = null;
        if (method == "task.run")
        {
            if (string.IsNullOrWhiteSpace(name)) throw new ArgumentException("Missing task name");
            selected = tasks.Single(t => t.InterfaceItem!.Name == name);
            if (!selected.IsTaskSupported) return false;
        }
        var chinese = LanguageHelper.CurrentLanguage.StartsWith("zh");
        var action = method switch
        {
            "task.run" => (chinese ? "运行任务：" : "Run task: ") + selected!.Name,
            "task.start" => chinese ? "启动已勾选的任务队列" : "Start checked tasks",
            "task.stop" => chinese ? "停止当前任务" : "Stop current tasks",
            "screenshot" => chinese ? "将当前控制器截图发送给此页面（页面可能联网）" : "Share the controller screenshot with this page (it may access the network)",
            _ => throw new InvalidOperationException(method)
        };
        var answer = await SukiMessageBox.ShowDialog(new SukiMessageBoxHost
        {
            Content = $"{page.Name} · {tab.Name}\n{action}",
            ActionButtonsPreset = SukiMessageBoxButtons.YesNo,
            IconPreset = SukiMessageBoxIcons.Warning
        }, new SukiMessageBoxOptions { Title = chinese ? "允许页面执行此操作？" : "Allow this page action?" });
        if (answer is not SukiMessageBoxResult.Yes || !Current()) return false;
        switch (method)
        {
            case "task.run":
                if (!vm.TaskItemViewModels.Contains(selected!) || !selected!.IsTaskSupported || selected.InterfaceItem?.Name != name) return false;
                return vm.StartTaskCore(false, selected);
            case "task.start":
                return vm.StartTaskCore(true);
            case "task.stop":
                if (!vm.IsRunning && !processor.IsTaskRunActive) return false;
                vm.StopTask();
                return true;
            case "screenshot":
                if (!processor.IsMainControllerConnected()) return false;
                var data = await Task.Run(() =>
                {
                    using var bitmap = processor.GetBitmapImage(false);
                    if (bitmap == null) return null;
                    using var stream = new MemoryStream();
                    bitmap.Save(stream, new PngBitmapEncoderOptions());
                    return "data:image/png;base64," + Convert.ToBase64String(stream.GetBuffer(), 0, (int)stream.Length);
                });
                if (!Current() || data == null) return false;
                return data;
            default: throw new InvalidOperationException(method);
        }
    }
}
