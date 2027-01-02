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
    private const double ResetSize = 32;
    private const double ResetGap = 4;

    /// <param name="targetName">Field or group name, so screen readers can tell the buttons apart.</param>
    /// <param name="focusTarget">Receives focus after a restore disables the button.</param>
    private Button CreateDefaultResetButton(string tooltipKey, string automationId, string targetName,
        DefaultResetContext context, Func<bool> canRestore, Action restore, Control? focusTarget = null)
    {
        var state = new DefaultResetButtonState();
        var arrow = new Avalonia.Controls.Shapes.Path
        {
            Width = 20, Height = 20,
            // Keep the idle arrow subtle. The button theme adds its disabled opacity.
            Opacity = 0.55,
            Data = Geometry.Parse("M 3,3 V 8 H 8 M 3,8 A 7,7 0 1 1 4,14"),
            StrokeThickness = 1.75,
            StrokeLineCap = PenLineCap.Round,
            StrokeJoin = PenLineJoin.Round
        };
        var button = new Button
        {
            Width = ResetSize,
            Height = ResetSize,
            MinHeight = ResetSize,
            MinWidth = ResetSize,
            Padding = new Thickness(6),
            Margin = new Thickness(ResetGap, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center,
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            Content = arrow
        };
        arrow.Bind(Avalonia.Controls.Shapes.Shape.StrokeProperty,
            new Binding(nameof(Button.Foreground)) { Source = button });
        AutomationProperties.SetAutomationId(button, automationId);
        AutomationProperties.SetName(button, $"{tooltipKey.ToLocalization()}: {targetName}");
        button.Bind(ToolTip.TipProperty, LanguageHelper.CreateI18nBinding(tooltipKey));
        button.Bind(Control.IsEnabledProperty, new MultiBinding
        {
            Converter = BoolConverters.And,
            Bindings =
            {
                new Binding("Idle") { Source = Instances.RootViewModel },
                new Binding(nameof(TaskQueueViewModel.Idle)) { Source = viewModel },
                new Binding(nameof(DefaultResetButtonState.CanRestore)) { Source = state }
            }
        });

        void Refresh() => state.CanRestore = !context.Restoring && !context.Confirming && canRestore();
        context.RefreshButtons.Add(Refresh);
        Refresh();
        button.Click += (_, _) =>
        {
            if (!CanEditOptions || context.Restoring || context.Confirming || !canRestore()) return;
            restore();
            if (!canRestore()) focusTarget?.Focus();
        };
        return button;
    }

    /// <summary>The responsive row keeps exactly two children: the label and this value group.</summary>
    private static Grid WrapWithResetButton(Control valueControl, Button? button)
    {
        valueControl.MinHeight = Math.Max(valueControl.MinHeight, RowHeight);
        var wrapper = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions { new(GridLength.Star), new(new GridLength(ResetSize + ResetGap)) },
            MinWidth = Math.Max(valueControl.MinWidth, 100) + ResetSize + ResetGap,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Center
        };
        Grid.SetColumn(valueControl, 0);
        wrapper.Children.Add(valueControl);
        if (button != null)
        {
            Grid.SetColumn(button, 1);
            wrapper.Children.Add(button);
        }
        return wrapper;
    }

    /// <summary>
    /// Restores a select/switch: clears the saved choice so it follows the current default again.
    /// <paramref name="showSelection"/> displays a case index, or -1 for an invalid selection.
    /// </summary>
    private void RestoreSelectionDefault(MaaInterface.MaaInterfaceSelectOption option,
        MaaInterface.MaaInterfaceOption interfaceOption, DefaultResetContext context,
        TextBlock selectionStatus, Action<int> showSelection)
    {
        if (!CanEditOptions || context.Restoring) return;
        var previous = new MaaInterface.MaaInterfaceSelectOption();
        previous.CopySelectionFrom(option);
        context.Restoring = true;
        context.RefreshResetStates();
        try
        {
            if (!OptionDefaultReset.RestoreSelection(option, interfaceOption)) return;
            OptionSelection.Evaluate(interfaceOption, option, out var index);
            selectionStatus.IsVisible = false;
            showSelection(index);
            saveConfigurationAction();
            LogDefaultReset(option, "selection", 1);
        }
        catch
        {
            option.CopySelectionFrom(previous);
            showSelection(OptionSelection.Evaluate(interfaceOption, option, out var index) ? index : -1);
            throw;
        }
        finally
        {
            context.Restoring = false;
            context.RefreshResetStates();
        }
    }

    // A switch row keeps its label / value columns; once both no longer fit side by side,
    // the value group moves to a second row instead of overflowing.
    private static void AddHeaderAction(Grid header, Button button)
    {
        Grid.SetColumn(button, 3);
        header.Children.Add(button);
    }

    private Control AddInputDefaultReset(Control inputControl,
        MaaInterface.MaaInterfaceOptionInput input, MaaInterface.MaaInterfaceSelectOption option,
        MaaInterface.MaaInterfaceOption interfaceOption, DefaultResetContext context, bool allowReset)
    {
        if (!allowReset) return inputControl;
        if (!OptionDefaultReset.SupportsRestore(input))
            return OptionDefaultReset.CountRestorableInputs(interfaceOption) > 0
                ? WrapWithResetButton(inputControl, null) : inputControl;
        var button = CreateDefaultResetButton(LangKeys.RestoreInputResourceDefault,
            $"RestoreResourceDefault:{input.Name}", LanguageHelper.GetLocalizedDisplayName(input.DisplayName, input.Name), context,
            () => OptionDefaultReset.CanRestoreInput(option, interfaceOption, input),
            () => RestoreInputDefaults(option, interfaceOption, context, input), inputControl);
        return WrapWithResetButton(inputControl, button);
    }

    private void RestoreInputDefaults(MaaInterface.MaaInterfaceSelectOption option,
        MaaInterface.MaaInterfaceOption interfaceOption, DefaultResetContext context,
        MaaInterface.MaaInterfaceOptionInput? input = null)
    {
        if (!CanEditOptions || context.Restoring) return;
        var previousData = option.Data?.ToDictionary(pair => pair.Key, pair => pair.Value);
        var previousPipeline = option.PipelineOverride;
        context.Restoring = true;
        context.RefreshResetStates();
        try
        {
            var changed = input == null
                ? OptionDefaultReset.RestoreInputs(option, interfaceOption)
                : OptionDefaultReset.RestoreInput(option, interfaceOption, input) ? 1 : 0;
            if (changed == 0) return;
            foreach (var refresh in context.RefreshControls) refresh();
            UpdatePipeline(option, interfaceOption);
            saveConfigurationAction();
            LogDefaultReset(option, input == null ? "input-group" : "input-field", changed);
        }
        catch
        {
            option.Data = previousData;
            option.PipelineOverride = previousPipeline;
            foreach (var refresh in context.RefreshControls) refresh();
            throw;
        }
        finally
        {
            context.Restoring = false;
            context.RefreshResetStates();
        }
    }

    private void ConfirmDefaultReset(MaaInterface.MaaInterfaceOption interfaceOption, int changed,
        DefaultResetContext context, Action restore)
    {
        if (!CanEditOptions || context.Restoring || context.Confirming || changed == 0) return;
        context.Confirming = true;
        context.RefreshResetStates();
        void ReleaseConfirmation()
        {
            context.Confirming = false;
            context.RefreshResetStates();
        }

        var name = LanguageHelper.GetLocalizedDisplayName(interfaceOption.DisplayName, interfaceOption.Name);
        var shown = Instances.DialogManager.CreateDialog()
            .WithTitle(LangKeys.RestoreGroupResourceDefaults.ToLocalization())
            .WithContent(string.Format(LangKeys.RestoreResourceDefaultsConfirmation.ToLocalization(), name, changed))
            .WithActionButton(LangKeys.ButtonCancel.ToLocalization(), _ => { }, true, "Outline")
            .WithActionButton(LangKeys.RestoreResourceDefaultsConfirm.ToLocalization(), _ =>
            {
                if (!CanEditOptions || context.Restoring) return;
                restore();
            }, true)
            .OnDismissed(_ => ReleaseConfirmation())
            .TryShow();
        if (!shown) ReleaseConfirmation();
    }

    private static void LogDefaultReset(MaaInterface.MaaInterfaceSelectOption option, string scope, int changed)
        => LoggerHelper.UserAction("恢复默认值（改为跟随）", $"option={option.Name}, scope={scope}, changed={changed}",
            source: nameof(TaskOptionGenerator), operation: "RestoreResourceDefaults");
}
