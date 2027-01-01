using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Linq;
using Avalonia.Threading;
using MFAAvalonia.Helper;
using MFAAvalonia.Extensions.MaaFW;
using MFAAvalonia.Helper.ValueType;
using MFAAvalonia.ViewModels.Other;
using MFAAvalonia.ViewModels.Pages;

namespace MFAAvalonia.Extensions.MfaUI;

// Subscriptions exist only for a visible local document. Rebind after instance/queue replacement.
internal sealed class PageEvents(ExtensionPage page, Action<string, object?> emit, Action stopPreview, Func<string, bool> acceptNode) : IDisposable
{
    private InstanceTabBarViewModel? _bar;
    private TaskQueueViewModel? _vm;
    private readonly List<DragItemViewModel> _rows = [];
    private INotifyCollectionChanged? _queue;
    private bool _disposed;
    private bool _progressPending;

    public void Start()
    {
        if (App.Services == null || !new[] { "task.list", "controller.current", "resource.current", "instance.current", "log.list", "option.schema", "preview.start", "node.subscribe" }.Any(page.Allows)) return;
        _bar = Instances.InstanceTabBarViewModel;
        _bar.PropertyChanged += BarChanged;
        Bind();
    }

    private void Bind()
    {
        Detach();
        _vm = _bar?.ActiveTab?.TaskQueueViewModel;
        if (_vm == null) return;
        _vm.PropertyChanged += VmChanged;
        if (page.Allows("node.subscribe")) _vm.Processor.PageNode += NodeChanged;
        if (page.Allows("option.schema")) _vm.OptionsSaved += OptionsSaved;
        if (page.Allows("log.list")) _vm.LogItemViewModels.CollectionChanged += LogChanged;
        if (page.Allows("task.list") || page.Allows("option.schema")) BindRows();
    }

    private void BindRows()
    {
        if (_queue != null) _queue.CollectionChanged -= QueueChanged;
        foreach (var row in _rows) row.PropertyChanged -= RowChanged;
        _rows.Clear();
        _queue = _vm?.TaskItemViewModels;
        if (_queue == null) return;
        _queue.CollectionChanged += QueueChanged;
        if (!page.Allows("task.list")) return;
        _rows.AddRange(_vm!.TaskItemViewModels.Where(PageTasks.IsTask));
        foreach (var row in _rows) row.PropertyChanged += RowChanged;
    }

    private void OnUi(Action action)
    {
        if (!Dispatcher.UIThread.CheckAccess()) { Dispatcher.UIThread.Post(() => OnUi(action)); return; }
        if (!_disposed) action();
    }

    private void BarChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(InstanceTabBarViewModel.ActiveTab)) return;
        OnUi(() =>
        {
            stopPreview();
            Bind();
            if (page.Allows("instance.current")) emit("instance.changed", _bar?.ActiveTab?.InstanceId);
            Invalidate();
        });
    }

    private void NodeChanged(MaaProcessor sender, string name, string message, string? text) => OnUi(() =>
    {
        if (_vm?.Processor != sender || !acceptNode(name)) return;
        var type = text != null ? "node.focus" : message switch
        {
            "Node.PipelineNode.Starting" => "node.started",
            "Node.PipelineNode.Succeeded" => "node.completed",
            _ => "node.failed"
        };
        emit(type, new { name, message, text });
    });

    private void OptionsSaved() => OnUi(() => emit("option.changed", null));

    private void Invalidate()
    {
        if (page.Allows("task.list")) emit("task.changed", null);
        if (page.Allows("option.schema")) emit("option.changed", null);
    }

    private void QueueChanged(object? sender, NotifyCollectionChangedEventArgs e) => OnUi(() =>
    {
        if (sender != _queue) return;
        BindRows();
        Invalidate();
    });

    private void VmChanged(object? sender, PropertyChangedEventArgs e) => OnUi(() =>
    {
        if (_vm == null || sender != _vm) return;
        if (e.PropertyName is nameof(TaskQueueViewModel.SelectedController) or nameof(TaskQueueViewModel.CurrentDevice)
            || (e.PropertyName == nameof(TaskQueueViewModel.IsConnected) && !_vm.IsConnected)) stopPreview();
        switch (e.PropertyName)
        {
            case nameof(TaskQueueViewModel.IsRunning) when page.Allows("task.progress"):
                emit(_vm.IsRunning ? "queue.started" : "queue.completed", PageTasks.Progress(_vm)); break;
            case nameof(TaskQueueViewModel.TaskItemViewModels) when _queue != null:
                BindRows(); Invalidate(); break;
            case nameof(TaskQueueViewModel.CurrentResource) when page.Allows("resource.current"):
                emit("resource.changed", _vm.CurrentResource); break;
            case nameof(TaskQueueViewModel.IsConnected) when page.Allows("controller.current"):
                emit(_vm.IsConnected ? "controller.connected" : "controller.disconnected", null); break;
            case nameof(TaskQueueViewModel.SelectedController) or nameof(TaskQueueViewModel.CurrentDevice)
                or nameof(TaskQueueViewModel.Devices) when page.Allows("controller.current"):
                emit("controller.changed", _vm.GetCurrentControllerName()); break;
        }
    });

    private void RowChanged(object? sender, PropertyChangedEventArgs e) => OnUi(() =>
    {
        if (_vm == null || sender is not DragItemViewModel row || !_rows.Contains(row)) return;
        if (e.PropertyName == nameof(row.IsCheckedWithNull)) emit("task.changed", PageTasks.Describe(row));
        if (e.PropertyName == nameof(row.RunState))
        {
            var type = row.RunState switch
            {
                TaskRunState.Running => "task.started", TaskRunState.Succeeded => "task.completed",
                TaskRunState.Failed => "task.failed", TaskRunState.Stopped => "task.stopped", _ => null
            };
            if (type != null) emit(type, PageTasks.Describe(row));
        }
        // Queue initialization updates every row. Publish one coherent progress snapshot per UI turn.
        if (_progressPending || e.PropertyName is not (nameof(row.RunState) or nameof(row.CompletedRunCount))) return;
        _progressPending = true;
        var owner = _vm;
        Dispatcher.UIThread.Post(() =>
        {
            _progressPending = false;
            if (!_disposed && _vm == owner) emit("task.progress", PageTasks.Progress(owner));
        });
    });

    private void LogChanged(object? sender, NotifyCollectionChangedEventArgs e) => OnUi(() =>
    {
        if (sender != _vm?.LogItemViewModels || e.NewItems == null) return;
        foreach (var log in e.NewItems.OfType<LogItemViewModel>())
            emit("log.appended", new { time = log.Time, message = log.Content });
    });

    private void Detach()
    {
        if (_vm == null) return;
        _vm.PropertyChanged -= VmChanged;
        if (page.Allows("node.subscribe")) _vm.Processor.PageNode -= NodeChanged;
        _vm.OptionsSaved -= OptionsSaved;
        _vm.LogItemViewModels.CollectionChanged -= LogChanged;
        _vm = null;
        BindRows();
    }

    public void Dispose()
    {
        _disposed = true;
        if (_bar != null) _bar.PropertyChanged -= BarChanged;
        Detach();
    }
}
