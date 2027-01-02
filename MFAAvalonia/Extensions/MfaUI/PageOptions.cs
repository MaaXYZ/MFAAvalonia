using System;
using System.Linq;
using System.Collections.Generic;
using System.Text.Json;
using MFAAvalonia.Extensions.MaaFW;
using MFAAvalonia.Helper;
using MFAAvalonia.Helper.ValueType;
using MFAAvalonia.ViewModels.Pages;
using Definition = MFAAvalonia.Extensions.MaaFW.MaaInterface.MaaInterfaceOption;
using Selection = MFAAvalonia.Extensions.MaaFW.MaaInterface.MaaInterfaceSelectOption;

namespace MFAAvalonia.Extensions.MfaUI;

// Only expose supported task options. Never serialize PI definitions or saved data wholesale.
internal static class PageOptions
{
    private static Definition? Resolve(TaskQueueViewModel vm, Selection item)
    {
        var pi = vm.TaskCatalogue;
        if (item.Name == null || pi?.Option?.TryGetValue(item.Name, out var def) != true ||
            !MaaInterfaceActivationHelper.IsOptionApplicable(pi, def, vm.GetCurrentControllerName(), vm.CurrentResource)) return null;
        return Safe(def) ? def : null;
    }

    internal static bool Safe(Definition def) => def.IsSelect || def.IsSwitch || def.IsCheckbox ||
        (def.IsInput && def.Inputs is { Count: > 0 } && def.Inputs.All(f => !f.IsPassword && f.EditorType == "text" && f.Name != null));

    internal static object? Value(Definition def, Selection item)
    {
        if (!Safe(def)) throw new PageError("unsupported_option");
        if (def.IsInput)
        {
            var fields = OptionValues.GetFieldValues(def, item);
            return def.Inputs!.ToDictionary(f => f.Name!, f => fields[f.Name!]);
        }
        if (def.IsCheckbox) return OptionValues.GetSelectedCases(def, item);
        return OptionValues.TryGetCaseIndex(def, item, out var index, out _) ? def.Cases![index].Name : null;
    }

    internal static void Set(Definition def, Selection item, JsonElement value)
    {
        if (!Safe(def)) throw new PageError("unsupported_option");
        if (value.ValueKind == JsonValueKind.Null)
        {
            item.CopySelectionFrom(new Selection());
            item.SelectedCases = null;
            item.Data = null;
        }
        else if (def.IsInput)
        {
            item.Data ??= [];
            if (value.ValueKind != JsonValueKind.Object && def.Inputs!.Count == 1)
                item.Data[def.Inputs[0].Name!] = Scalar(value);
            else
            {
                if (value.ValueKind != JsonValueKind.Object) throw new PageError("invalid_value");
                foreach (var field in value.EnumerateObject())
                {
                    if (!def.Inputs!.Any(f => f.Name == field.Name)) throw new PageError("invalid_field");
                    item.Data[field.Name] = Scalar(field.Value);
                }
            }
        }
        else if (def.IsCheckbox)
        {
            var names = value.Deserialize<string[]>() ?? throw new PageError("invalid_value");
            if (names.Distinct().Count() != names.Length || names.Any(n => n == null || def.Cases?.Any(c => c.Name == n) != true))
                throw new PageError("invalid_choice");
            item.SelectedCases = [.. names];
        }
        else
        {
            var index = value.ValueKind is JsonValueKind.True or JsonValueKind.False && def.Cases.ShouldSwitchButton(out var yes, out var no)
                ? (value.GetBoolean() ? yes : no)
                : value.ValueKind == JsonValueKind.String ? def.Cases?.FindIndex(c => c.Name == value.GetString()) ?? -1 : -1;
            if (!OptionSelection.SelectIndex(def, item, index)) throw new PageError("invalid_choice");
        }
    }

    private static string Scalar(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.String => value.GetString()!,
        JsonValueKind.Number or JsonValueKind.True or JsonValueKind.False => value.GetRawText(),
        _ => throw new PageError("invalid_value")
    };

    // SubOptions are owned by the parent selection, even when multiple cases reference one child.
    private sealed record Node(Selection Item, Definition Def, string Path, Node? Parent, bool Active)
    {
        internal List<Node> Children { get; } = [];
        // Resolve once per tree snapshot, not once per case (case validation scans all siblings).
        private readonly HashSet<string> _selected = Def.IsCheckbox
            ? new(OptionValues.GetSelectedCases(Def, Item), StringComparer.Ordinal)
            : !Def.IsInput && Value(Def, Item) is string selected ? [selected] : [];
        internal bool Selected(string? name) => name != null && _selected.Contains(name);

        internal object Describe() => new
        {
            name = Item.Name, path = Path, active = Active, label = LanguageHelper.GetLocalizedString(Def.DisplayName),
            type = Def.OptionType, value = Value(Def, Item), @default = Value(Def, new Selection()),
            choices = Def.Cases?.Select(c => new { name = c.Name, label = LanguageHelper.GetLocalizedDisplayName(c.Label, c.Name),
                selected = Selected(c.Name), options = Children.Where(n => c.Option?.Contains(n.Item.Name!) == true).Select(n => n.Path) }),
            fields = Def.Inputs?.Select(f => new { name = f.Name, type = f.PipelineType, label = LanguageHelper.GetLocalizedString(f.DisplayName) }),
            children = Children.Select(n => n.Describe())
        };

        internal void Attach()
        {
            if (Parent == null) return;
            Parent.Attach();
            var list = Parent.Item.SubOptions ??= [];
            if (!list.Contains(Item)) list.Add(Item);
        }
    }

    private static List<Node> Tree(TaskQueueViewModel vm, IEnumerable<Selection> options)
    {
        var nodes = new List<Node>();
        var ancestors = new HashSet<string>();
        void Visit(Selection item, Node? parent, bool active)
        {
            if (item.Name is not { } name || Resolve(vm, item) is not { } def || !ancestors.Add(name)) return;
            // Count expanded option paths, not cases. A parent's cases share one child per name.
            if (nodes.Count >= 2048 || ancestors.Count > 28) throw new PageError("option_tree_too_large");
            var path = (parent?.Path ?? "") + "/" + name.Replace("~", "~0").Replace("/", "~1");
            var node = new Node(item, def, path, parent, active);
            nodes.Add(node);
            parent?.Children.Add(node);
            var branches = (def.Cases ?? []).SelectMany(c => (c.Option ?? []).Select(child => (child, c.Name)));
            foreach (var group in branches.GroupBy(b => b.child))
            {
                var child = item.SubOptions?.FirstOrDefault(o => o.Name == group.Key) ?? new Selection { Name = group.Key };
                Visit(child, node, active && group.Any(b => node.Selected(b.Name)));
            }
            ancestors.Remove(name);
        }
        foreach (var root in options) Visit(root, null, true);
        return nodes;
    }

    private static Node Find(List<Node> nodes, string? key)
    {
        var found = nodes.Where(n => n.Path == key || n.Item.Name == key).Take(2).ToArray();
        return found.Length switch
        {
            1 => found[0], 0 => throw new PageError("unknown_option"), _ => throw new PageError("ambiguous_option")
        };
    }

    internal static string ActivePath(TaskQueueViewModel vm, DragItemViewModel task, string key)
    {
        var node = Find(Tree(vm, task.InterfaceItem!.Option ?? []), key);
        return node.Active ? node.Path : throw new PageError("inactive_option");
    }

    internal static object Execute(TaskQueueViewModel vm, DragItemViewModel task, string method, JsonElement request)
    {
        var options = task.InterfaceItem!.Option ?? [];
        if (method == "option.validate") return vm.ValidateOptionsRecursive(options) == null;
        if (method == "option.schema") return Tree(vm, options).Where(n => n.Parent == null).Select(n => n.Describe()).ToArray();
        if (method == "option.get")
        {
            var node = Find(Tree(vm, options), request.GetProperty("key").GetString());
            return Value(node.Def, node.Item)!;
        }
        if (method is not ("option.setMany" or "option.reset")) throw new PageError("unknown_method");
        var clone = task.InterfaceItem.Clone();
        var nodes = Tree(vm, clone.Option ?? []);
        var changed = new HashSet<string>();
        foreach (var change in request.GetProperty("values").EnumerateObject())
        {
            var node = Find(nodes, change.Name);
            if (!changed.Add(node.Path)) throw new PageError("duplicate_option");
            if (method == "option.reset" && change.Value.ValueKind != JsonValueKind.Null) throw new PageError("invalid_value");
            node.Attach();
            Set(node.Def, node.Item, change.Value);
            TaskLoader.PrepareOption(vm.TaskCatalogue, node.Item);
        }
        if (Tree(vm, clone.Option ?? []).Any(n => changed.Contains(n.Path) && !n.Active)) throw new PageError("inactive_option");
        if (vm.ValidateOptionsRecursive(clone.Option ?? []) != null) throw new PageError("validation_failed");
        return vm.TryUpdateDefinitions(new() { [task] = clone });
    }
}
