using Avalonia;
using Avalonia.Controls;
using Avalonia.Automation;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Data;
using Avalonia.Data.Converters;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Xaml.Interactivity;
using MFAAvalonia.Configuration;
using MFAAvalonia.Extensions;
using MFAAvalonia.Extensions.MaaFW;
using MFAAvalonia.Helper.ValueType;
using MFAAvalonia.ViewModels.Pages;
using MFAAvalonia.ViewModels.UsersControls.Settings;
using MFAAvalonia.Views.UserControls;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using SukiUI.Extensions;
using SukiUI.Dialogs;
using Action = System.Action;

namespace MFAAvalonia.Helper;

public partial class TaskOptionGenerator
{
    private Control CreateHotkeyControl(MaaInterface.MaaInterfaceSelectOption option, MaaInterface.MaaInterfaceOption interfaceOption)
    {
        var inputDefinition = new MaaInterface.MaaInterfaceOption
        {
            Name = interfaceOption.Name,
            Type = "input",
            Label = interfaceOption.Label,
            Description = interfaceOption.Description,
            Icon = interfaceOption.Icon,
            Document = interfaceOption.Document,
            Inputs = interfaceOption.Hotkeys?.Select(h => new MaaInterface.MaaInterfaceOptionInput
            {
                Name = h.Name,
                Label = h.Label,
                Description = h.Description,
                Default = h.Default,
                PipelineType = "string"
            }).ToList()
        };
        var control = CreateInputControl(option, inputDefinition, allowReset: false);
        control.AddHandler(InputElement.KeyDownEvent, (_, e) =>
        {
            if (e.Source is not TextBox box || e.Key == Key.Tab || !CanEditOptions) return;
            e.Handled = true;
            if (e.Key is Key.LeftCtrl or Key.RightCtrl or Key.LeftAlt or Key.RightAlt
                or Key.LeftShift or Key.RightShift or Key.LWin or Key.RWin) return;
            var key = e.Key is >= Key.D0 and <= Key.D9 ? (e.Key - Key.D0).ToString() : e.Key.ToString();
            var modifiers = e.KeyModifiers;
            box.Text = (modifiers.HasFlag(KeyModifiers.Control) ? "Ctrl+" : "")
                + (modifiers.HasFlag(KeyModifiers.Alt) ? "Alt+" : "")
                + (modifiers.HasFlag(KeyModifiers.Shift) ? "Shift+" : "")
                + (modifiers.HasFlag(KeyModifiers.Meta) ? "Meta+" : "") + key;
        }, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        return control;
    }

    private Control CreateStringInputControl(
        MaaInterface.MaaInterfaceOptionInput input, 
        string currentValue, 
        MaaInterface.MaaInterfaceSelectOption option, 
        MaaInterface.MaaInterfaceOption interfaceOption,
        DefaultResetContext resetContext,
        bool allowReset,
        Grid labelPanel)
    {
        var grid = CreateBaseGrid();
        // TextBox
        var displayValue = currentValue == MaaInterface.MaaInterfaceOption.ExplicitNullMarker ? "null" : currentValue;
        var textBox = new TextBox
        {
            MinWidth = 120,
            BorderThickness = new Thickness(1),
            Padding = new Thickness(10, 6),
            VerticalContentAlignment = VerticalAlignment.Center,
            PasswordChar = input.IsPassword ? '\u25cf' : '\0',
            RevealPassword = false,
            Text = displayValue,
            VerticalAlignment = VerticalAlignment.Center
        };
        textBox.Bind(TextBox.BorderBrushProperty, new DynamicResourceExtension("SukiControlBorderBrush"));
        
        if (!string.IsNullOrWhiteSpace(input.PatternMsg))
            textBox.Bind(TextBox.PlaceholderTextProperty, new ResourceBinding(input.PatternMsg));
        
        BindIdleEnabled(textBox);
        OptionInputPicker.Attach(textBox, input, () => CanEditOptions);

        // Events
        var handlingInput = false;
        // TextChanged is queued. TextChanging is synchronous, so a batch refresh cannot
        // escape the restoring guard and write resource defaults through the manual-input path.
        textBox.TextChanging += (_, _) =>
        {
            if (resetContext.Restoring || handlingInput) return;
            handlingInput = true;
            try
            {
                HandleStringInputChange(textBox, input, option, interfaceOption);
                resetContext.RefreshResetStates();
            }
            finally
            {
                handlingInput = false;
            }
        };
        
        // Initial setup
        UpdateInputValidation(textBox, input, interfaceOption);
        resetContext.RefreshControls.Add(() =>
        {
            var value = OptionValues.GetFieldValues(interfaceOption, option)[input.Name!];
            textBox.Text = value == MaaInterface.MaaInterfaceOption.ExplicitNullMarker ? "null" : value;
            UpdateInputValidation(textBox, input, interfaceOption);
        });

        Grid.SetColumn(labelPanel, 0);
        var inputControl = AddInputDefaultReset(textBox, input, option, interfaceOption, resetContext, allowReset);
        Grid.SetColumn(inputControl, 1);
        
        AddResponsiveBehavior(grid, labelPanel, inputControl);
        
        grid.Children.Add(labelPanel);
        grid.Children.Add(inputControl);

        return grid;
    }

    private Control CreateBoolInputControl(
        MaaInterface.MaaInterfaceOptionInput input,
        string currentValue,
        MaaInterface.MaaInterfaceSelectOption option,
        MaaInterface.MaaInterfaceOption interfaceOption,
        DefaultResetContext resetContext,
        bool allowReset,
        Grid labelPanel)
    {
        var grid = CreateBaseGrid();
        bool isChecked = currentValue.Equals("true", StringComparison.OrdinalIgnoreCase) || currentValue == "1";

        var toggleSwitch = new ToggleSwitch
        {
            IsChecked = isChecked,
            Classes = { "Switch" },
            MaxHeight = 60,
            MaxWidth = 100,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center
        };
        
        BindIdleEnabled(toggleSwitch);
        toggleSwitch.Bind(ToolTip.TipProperty, new ResourceBindingWithFallback(input.DisplayName, input.Name));

        var fieldName = input.Name;
        toggleSwitch.IsCheckedChanged += (_, _) =>
        {
            if (resetContext.Restoring) return;
            var boolValue = toggleSwitch.IsChecked == true;
            (option.Data ??= new Dictionary<string, string?>())[fieldName!] = boolValue.ToString().ToLower();
            UpdatePipeline(option, interfaceOption);
            saveConfigurationAction();
            resetContext.RefreshResetStates();
        };
        resetContext.RefreshControls.Add(() =>
        {
            var value = OptionValues.GetFieldValues(interfaceOption, option)[fieldName!];
            toggleSwitch.IsChecked = value.Equals("true", StringComparison.OrdinalIgnoreCase) || value == "1";
        });

        Grid.SetColumn(labelPanel, 0);
        var inputControl = AddInputDefaultReset(toggleSwitch, input, option, interfaceOption, resetContext, allowReset);
        Grid.SetColumn(inputControl, 1);
        AddResponsiveBehavior(grid, labelPanel, inputControl);
        
        grid.Children.Add(labelPanel);
        grid.Children.Add(inputControl);

        return grid;
    }
}
