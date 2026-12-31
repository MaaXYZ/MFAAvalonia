using System;
using System.Linq;
using System.Text.Json;
using MFAAvalonia.Extensions.MaaFW;
using MFAAvalonia.Helper;
using MFAAvalonia.Helper.ValueType;
using MFAAvalonia.ViewModels.Pages;
using Definition = MFAAvalonia.Extensions.MaaFW.MaaInterface.MaaInterfaceOption;
using Selection = MFAAvalonia.Extensions.MaaFW.MaaInterface.MaaInterfaceSelectOption;

namespace MFAAvalonia.Extensions.MfaUI;

// Only expose supported top-level task options. Never serialize PI definitions or saved data wholesale.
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

    internal static object Execute(TaskQueueViewModel vm, DragItemViewModel task, string method, JsonElement request)
    {
        var options = task.InterfaceItem!.Option ?? [];
        if (method == "option.validate") return vm.ValidateOptionsRecursive(options) == null;
        if (method == "option.schema") return options.Select(item => (item, def: Resolve(vm, item)))
            .Where(pair => pair.def != null).Select(pair =>
            {
                var def = pair.def!;
                return new { name = pair.item.Name, label = LanguageHelper.GetLocalizedString(def.DisplayName),
                    type = def.OptionType, value = Value(def, pair.item), @default = Value(def, new Selection()),
                    choices = def.Cases?.Select(c => new { name = c.Name, label = LanguageHelper.GetLocalizedDisplayName(c.Label, c.Name) }),
                    fields = def.Inputs?.Select(f => new { name = f.Name, type = f.PipelineType, label = LanguageHelper.GetLocalizedString(f.DisplayName) }) };
            }).ToArray();
        if (method == "option.get")
        {
            var key = request.GetProperty("key").GetString();
            var item = options.SingleOrDefault(o => o.Name == key) ?? throw new PageError("unknown_option");
            return Value(Resolve(vm, item) ?? throw new PageError("unsupported_option"), item)!;
        }
        if (method is not ("option.setMany" or "option.reset")) throw new PageError("unknown_method");
        var clone = task.InterfaceItem.Clone();
        foreach (var change in request.GetProperty("values").EnumerateObject())
        {
            var item = clone.Option?.SingleOrDefault(o => o.Name == change.Name) ?? throw new PageError("unknown_option");
            if (method == "option.reset" && change.Value.ValueKind != JsonValueKind.Null) throw new PageError("invalid_value");
            Set(Resolve(vm, item) ?? throw new PageError("unsupported_option"), item, change.Value);
            TaskLoader.PrepareOption(vm.TaskCatalogue, item);
        }
        if (vm.ValidateOptionsRecursive(clone.Option ?? []) != null) throw new PageError("validation_failed");
        return vm.TryUpdateDefinitions(new() { [task] = clone });
    }
}
