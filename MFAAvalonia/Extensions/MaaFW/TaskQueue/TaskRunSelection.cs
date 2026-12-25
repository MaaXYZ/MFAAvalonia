using MFAAvalonia.Helper.ValueType;
using System;
using System.Collections.Generic;
using System.Linq;

namespace MFAAvalonia.Extensions.MaaFW;

internal static class TaskRunSelection
{
    // Reload replaces rows. Pair the nth occurrence of each name, then replay the
    // user's order (including repeated requests for the very same row).
    internal static List<DragItemViewModel> Rebind(IEnumerable<DragItemViewModel> previous,
        IEnumerable<DragItemViewModel> current, IReadOnlyList<DragItemViewModel> requested)
    {
        if (requested.Count == 0) return [];
        var fresh = current.Where(row => !row.IsResourceOptionItem).ToLookup(row => row.InterfaceItem?.Name);
        var replacements = new Dictionary<DragItemViewModel, DragItemViewModel>(ReferenceEqualityComparer.Instance);
        foreach (var group in previous.Where(row => !row.IsResourceOptionItem).GroupBy(row => row.InterfaceItem?.Name))
        {
            foreach (var (oldRow, newRow) in group.Zip(fresh[group.Key]))
                replacements.TryAdd(oldRow, newRow);
        }

        var result = new List<DragItemViewModel>(requested.Count);
        foreach (var row in requested)
            if (replacements.TryGetValue(row, out var replacement)) result.Add(replacement);
        return result;
    }

    // A fully completed queue starts a new cycle. Only a mixed queue resumes.
    internal static (List<DragItemViewModel> Pending, IReadOnlyList<DragItemViewModel> Completed)
        Resume(List<DragItemViewModel> tasks, DateTimeOffset now)
    {
        var cutoff = now.AddHours(-12);
        List<DragItemViewModel>? completed = null;
        List<DragItemViewModel>? pending = null;
        foreach (var task in tasks)
        {
            if (task.RunState == TaskRunState.Succeeded && task.RunCompletedAt >= cutoff)
                (completed ??= []).Add(task);
            else
                (pending ??= []).Add(task);
        }
        if (completed == null || pending == null) return (tasks, []);
        return (pending, completed);
    }
}
