using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text.Json;
using MFAAvalonia.Helper.ValueType;
using MFAAvalonia.ViewModels.Pages;

namespace MFAAvalonia.Extensions.MfaUI;

internal static class PageTasks
{
    private static readonly ConditionalWeakTable<object, string> Ids = new();
    internal static string Id(object row) => Ids.GetValue(row, _ => Guid.NewGuid().ToString("N"));
    internal static bool IsTask(DragItemViewModel t) => !t.IsResourceOptionItem && t.InterfaceItem != null;
    internal static object Describe(DragItemViewModel t) => new
    {
        id = Id(t), name = t.InterfaceItem!.Name, label = t.Name, enabled = t.IsChecked, supported = t.IsTaskSupported,
        status = t.RunState.ToString().ToLowerInvariant(), completed = t.CompletedRunCount, total = t.TotalRunCount
    };

    internal static object Progress(TaskQueueViewModel vm)
    {
        var rows = vm.TaskItemViewModels.Where(IsTask).Where(t => t.IsRunStatusVisible).ToList();
        return new { running = vm.IsRunning || vm.Processor.IsTaskRunActive, current = vm.CurrentTaskName,
            total = rows.Count, completed = rows.Count(t => !t.IsRunQueued && !t.IsRunRunning),
            succeeded = rows.Count(t => t.IsRunSucceeded), failed = rows.Count(t => t.IsRunFailed) };
    }

    internal static DragItemViewModel Find(TaskQueueViewModel vm, string? key)
    {
        if (string.IsNullOrWhiteSpace(key)) throw new PageError("invalid_task");
        var rows = vm.TaskItemViewModels.Where(IsTask);
        var byId = rows.FirstOrDefault(t => Id(t) == key);
        if (byId != null) return byId;
        var matches = rows.Where(t => t.InterfaceItem!.Name == key).Take(2).ToArray();
        return matches.Length switch
        {
            1 => matches[0], 0 => throw new PageError("unknown_task"), _ => throw new PageError("ambiguous_task")
        };
    }

    internal static List<DragItemViewModel> ResolveMany(TaskQueueViewModel vm, JsonElement request)
    {
        var keys = request.Deserialize<string[]>() ?? [];
        if (keys.Length == 0 || keys.Length > vm.TaskItemViewModels.Count) throw new PageError("invalid_tasks");
        var rows = keys.Select(k => Find(vm, k)).ToList();
        if (rows.Distinct().Count() != rows.Count) throw new PageError("duplicate_task");
        return rows;
    }

    internal static bool Check(TaskQueueViewModel vm, DragItemViewModel? selected, bool enabled)
    {
        var changes = vm.TaskItemViewModels.Where(t => IsTask(t) && t.CanToggleCheck && (selected == null || t == selected))
            .ToDictionary(t => t, t =>
            {
                var copy = t.InterfaceItem!.Clone();
                copy.Check = enabled;
                return copy;
            });
        return vm.TryUpdateDefinitions(changes);
    }

    internal static bool Reorder(TaskQueueViewModel vm, List<DragItemViewModel> rows)
    {
        if (rows.Count != vm.TaskItemViewModels.Count(IsTask)) throw new PageError("invalid_order");
        int index = 0;
        return vm.TryApplyTaskEdit(vm.TaskItemViewModels.Select(t => IsTask(t) ? rows[index++] : t));
    }
}
