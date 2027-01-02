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
    /// <summary>
    /// 创建 checkbox 类型的多选 ToggleButton 控件（任务 8）
    /// </summary>
    private Control CreateCheckboxControl(MaaInterface.MaaInterfaceSelectOption option, MaaInterface.MaaInterfaceOption interfaceOption, DragItemViewModel? source = null)
    {
        var container = new StackPanel();
        var resetContext = new DefaultResetContext();
        var caseButtons = new List<(string Name, ToggleButton Button)>();

        interfaceOption.InitializeIcon();

        // Header（显示 option 名称和图标）
        var header = CreateOptionHeader(interfaceOption);
        container.Children.Add(header);

        // 没有用户值时按当前默认显示，不写回；用户点选时才保存选择（任务 9）
        // WrapPanel of ToggleButtons（等宽按钮，自然换行）
        var wrapPanel = new WrapPanel
        {
            Margin = new Thickness(RowInset, 0, RowInset - RowGap, 0),
            HorizontalAlignment = HorizontalAlignment.Left
        };

        // Sub-options container（显示所有被勾选 case 的子选项）
        var subOptionsContainer = new StackPanel();

        // Sub-option update logic for checkbox（与 select/switch 不同，需要显示所有已勾选 case 的子选项）
        void UpdateSubOptions()
        {
            subOptionsContainer.Children.Clear();
            if (interfaceOption.Cases == null) return;

            option.SubOptions ??= new List<MaaInterface.MaaInterfaceSelectOption>();
            var selectedCases = OptionValues.GetSelectedCases(interfaceOption, option);

            foreach (var caseItem in interfaceOption.Cases)
            {
                if (caseItem.Name == null || !selectedCases.Contains(caseItem.Name)) continue;
                if (caseItem.Option == null || caseItem.Option.Count == 0) continue;

                foreach (var subOptionName in caseItem.Option)
                {
                    var existing = option.SubOptions.FirstOrDefault(o => o.Name == subOptionName);
                    if (existing == null)
                    {
                        existing = CreateDefaultSelectOption(subOptionName);
                        option.SubOptions.Add(existing);
                    }
                    AddSubOption(subOptionsContainer, existing);
                }
            }
        }

        if (interfaceOption.Cases != null)
        {
            foreach (var caseOption in interfaceOption.Cases)
            {
                caseOption.InitializeDisplayName();
                var caseName = caseOption.Name ?? string.Empty;
                var isChecked = OptionValues.GetSelectedCases(interfaceOption, option).Contains(caseName);

                var toggleBtn = new ToggleButton
                {
                    IsChecked = isChecked,
                    Margin = new Thickness(0, 0, RowGap, RowGap),
                    Padding = new Thickness(6, 4, 6, 4),
                    HorizontalAlignment = HorizontalAlignment.Stretch,
                    HorizontalContentAlignment = HorizontalAlignment.Center,
                };

                // 按钮内容：图标 + 滚动文字（用 Grid 让 MarqueeTextBlock 自适应剩余宽度）
                var btnContent = new Grid
                {
                    ColumnDefinitions =
                    {
                        new ColumnDefinition { Width = GridLength.Auto },
                        new ColumnDefinition { Width = GridLength.Star },
                        new ColumnDefinition { Width = GridLength.Auto },
                    }
                };

                var iconDisplay = new DisplayIcon
                {
                    IconSize = 16,
                    Margin = new Thickness(0, 0, 4, 0),
                    VerticalAlignment = VerticalAlignment.Center
                };
                iconDisplay.Bind(DisplayIcon.IconSourceProperty, new Binding(nameof(MaaInterface.MaaInterfaceOptionCase.ResolvedIcon)) { Source = caseOption });
                iconDisplay.Bind(Visual.IsVisibleProperty, new Binding(nameof(MaaInterface.MaaInterfaceOptionCase.HasIcon)) { Source = caseOption });
                Grid.SetColumn(iconDisplay, 0);

                var marqueeText = new MarqueeTextBlock
                {
                    VerticalContentAlignment = VerticalAlignment.Center,
                    HorizontalAlignment = HorizontalAlignment.Stretch,
                };
                marqueeText.Bind(MarqueeTextBlock.TextProperty, new ResourceBindingWithFallback(caseOption.DisplayName, caseOption.Name));
                Grid.SetColumn(marqueeText, 1);

                btnContent.Children.Add(iconDisplay);
                btnContent.Children.Add(marqueeText);
                toggleBtn.Content = btnContent;

                BindIdleEnabled(toggleBtn);

                var capturedCaseName = caseName;
                toggleBtn.IsCheckedChanged += (_, _) =>
                {
                    if (resetContext.Restoring) return;
                    // 第一次改动前，用户值从当前有效选择开始。
                    option.SelectedCases ??= new List<string>(OptionValues.GetSelectedCases(interfaceOption, option));
                    if (toggleBtn.IsChecked == true)
                    {
                        if (!option.SelectedCases.Contains(capturedCaseName))
                            option.SelectedCases.Add(capturedCaseName);
                    }
                    else
                    {
                        option.SelectedCases.Remove(capturedCaseName);
                    }
                    UpdateSubOptions();
                    saveConfigurationAction();
                    resetContext.RefreshResetStates();
                };
                caseButtons.Add((caseName, toggleBtn));

                // TooltipBlock 放在 ToggleButton 内部（btnContent 末尾），
                // TooltipBlock 会自动检测父级 Button 并通过 PointerMoved 坐标追踪来显示 Flyout，
                // 绕过 SukiUI 按钮模板 ContentPresenter 的 IsHitTestVisible="False" 限制。
                if (DescriptionContent.IsDeclared(caseOption.Description))
                {
                    var tooltipBlock = new TooltipBlock
                    {
                        Margin = new Thickness(2, 0, 0, 0),
                        VerticalAlignment = VerticalAlignment.Center
                    };
                    tooltipBlock.Bind(TooltipBlock.TooltipTextProperty,
                        new Binding(nameof(MaaInterface.MaaInterfaceOptionCase.DisplayDescription)) { Source = caseOption });
                    tooltipBlock.Bind(Visual.IsVisibleProperty,
                        new Binding(nameof(MaaInterface.MaaInterfaceOptionCase.HasDescription)) { Source = caseOption });
                    Grid.SetColumn(tooltipBlock, 2);
                    btnContent.Children.Add(tooltipBlock);
                }

                wrapPanel.Children.Add(toggleBtn);
            }
        }

        // 首次布局后测量所有按钮自然宽度，取最大值统一设置 MinWidth（等宽效果）
        if (wrapPanel.Children.Count > 0)
        {
            wrapPanel.LayoutUpdated += EqualizeOnce;
            void EqualizeOnce(object? s, EventArgs ev)
            {
                wrapPanel.LayoutUpdated -= EqualizeOnce;
                double maxWidth = 0;
                foreach (var child in wrapPanel.Children)
                {
                    if (child is ToggleButton btn)
                    {
                        btn.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                        if (btn.DesiredSize.Width > maxWidth)
                            maxWidth = btn.DesiredSize.Width;
                    }
                }
                if (maxWidth > 0)
                {
                    // 限制最大宽度不超过容器宽度减去按钮 Margin
                    var containerWidth = container.Bounds.Width;
                    if (containerWidth > 0)
                    {
                        var btnMarginH = 2 + 6; // Margin Left + Right
                        maxWidth = Math.Min(maxWidth, containerWidth - btnMarginH);
                    }
                    foreach (var child in wrapPanel.Children)
                    {
                        if (child is ToggleButton btn)
                            btn.MinWidth = maxWidth;
                    }
                }
            }
        }

        container.Children.Add(wrapPanel);

        // Initialize sub-options for default checked cases
        UpdateSubOptions();

        if (interfaceOption.Cases is { Count: > 0 })
        {
            var resetButton = CreateDefaultResetButton(
                LangKeys.RestoreGroupResourceDefaults,
                $"RestoreResourceDefaults:{option.Name}",
                LanguageHelper.GetLocalizedDisplayName(interfaceOption.DisplayName, interfaceOption.Name), resetContext,
                () => OptionDefaultReset.CanRestoreCheckbox(option, interfaceOption),
                () => ConfirmDefaultReset(interfaceOption,
                    OptionDefaultReset.CountChangedCheckboxCases(option, interfaceOption), resetContext, () =>
                    {
                        var changed = OptionDefaultReset.CountChangedCheckboxCases(option, interfaceOption);
                        if (changed == 0) return;
                        var previousCases = option.SelectedCases?.ToList();
                        var previousPipeline = option.PipelineOverride;
                        resetContext.Restoring = true;
                        resetContext.RefreshResetStates();
                        try
                        {
                            OptionDefaultReset.RestoreCheckbox(option, interfaceOption);
                            foreach (var (name, button) in caseButtons)
                                button.IsChecked = OptionValues.GetSelectedCases(interfaceOption, option).Contains(name);
                            UpdateSubOptions();
                            saveConfigurationAction();
                            LogDefaultReset(option, "checkbox-group", changed);
                        }
                        catch
                        {
                            option.SelectedCases = previousCases;
                            option.PipelineOverride = previousPipeline;
                            foreach (var (name, button) in caseButtons)
                                button.IsChecked = OptionValues.GetSelectedCases(interfaceOption, option).Contains(name);
                            UpdateSubOptions();
                            throw;
                        }
                        finally
                        {
                            resetContext.Restoring = false;
                            resetContext.RefreshResetStates();
                        }
                    }));
            AddHeaderAction(header, resetButton);
        }

        // Enhanced Sub-option visualization
        container.Children.Add(CreateNestedOptionsBorder(subOptionsContainer));
        return container;
    }

    internal Control CreateInputControl(MaaInterface.MaaInterfaceSelectOption option, MaaInterface.MaaInterfaceOption interfaceOption, bool allowReset = true)
    {
        var resetContext = new DefaultResetContext();
        var hasOptionDescription = DescriptionContent.IsDeclared(interfaceOption.Description, interfaceOption.Document);
        var isSingleInput = interfaceOption.Inputs?.Count == 1;

        // 单输入且有 option description 时，需要显示 header，所以使用与多输入相同的 margin
        var needsHeader = !isSingleInput || hasOptionDescription;

        var container = new StackPanel();

        if (interfaceOption.Inputs == null || interfaceOption.Inputs.Count == 0) return container;

        // 只登记密码字段；没有用户值的字段按当前默认显示，用户输入时才写入。
        option.MarkPasswordFields(interfaceOption);

        interfaceOption.InitializeIcon();

        var fields = container;
        if (needsHeader)
        {
            var header = CreateOptionHeader(interfaceOption);
            if (allowReset && OptionDefaultReset.CountRestorableInputs(interfaceOption) >= 2)
            {
                AddHeaderAction(header, CreateDefaultResetButton(
                    LangKeys.RestoreGroupResourceDefaults,
                    $"RestoreResourceDefaults:{option.Name}",
                    LanguageHelper.GetLocalizedDisplayName(interfaceOption.DisplayName, interfaceOption.Name), resetContext,
                    () => OptionDefaultReset.CountChangedInputs(option, interfaceOption) > 0,
                    () => ConfirmDefaultReset(interfaceOption,
                        OptionDefaultReset.CountChangedInputs(option, interfaceOption), resetContext,
                        () => RestoreInputDefaults(option, interfaceOption, resetContext))));
            }
            header.Margin = new Thickness(RowInset, 0, RowInset, 10);
            container.Classes.Add("OptionGroup");
            container.Children.Add(header);
            fields = new StackPanel();
            container.Children.Add(CreateOptionSurface(fields));
        }

        var currentValues = OptionValues.GetFieldValues(interfaceOption, option);
        foreach (var input in interfaceOption.Inputs)
        {
            if (string.IsNullOrEmpty(input.Name)) continue;

            if (fields.Children.Count > 0)
            {
                fields.Children.Add(new Border
                {
                    Classes = { "OptionDivider" },
                    Margin = new Thickness(RowInset, 0),
                    Height = 1,
                    IsHitTestVisible = false
                });
            }
            var currentValue = currentValues[input.Name];

            var label = CreateLabelPanel(input.DisplayName, input.Name, input.Description);
            if (!needsHeader) label.Children.Insert(0, CreateIcon(interfaceOption));
            fields.Children.Add(input.UseBooleanSwitch
                ? CreateBoolInputControl(input, currentValue, option, interfaceOption, resetContext, allowReset, label)
                : CreateStringInputControl(input, currentValue, option, interfaceOption, resetContext, allowReset, label));
        }

        // Rebuild the cached pipeline from loaded values before any caller can run the task.
        UpdatePipeline(option, interfaceOption);
        resetContext.RefreshResetStates();
        return container;
    }

    private Control CreateToggleControl(
        MaaInterface.MaaInterfaceSelectOption option,
        int yesValue,
        int noValue,
        MaaInterface.MaaInterfaceOption interfaceOption,
        DragItemViewModel? source = null)
    {
        var wrapper = new StackPanel();
        var resetContext = new DefaultResetContext();
        // 只算当前取值用于显示，不写回；用户切换时才保存选择。
        var selectionValid = OptionSelection.Evaluate(interfaceOption, option, out var selectedIndex);
        var selectionStatus = CreateSelectionStatus(option);

        var grid = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("*,0,Auto"),
            Margin = OptionRowMargin
        };

        interfaceOption.InitializeIcon();

        var toggleSwitch = new ToggleSwitch
        {
            IsChecked = selectionValid ? selectedIndex == yesValue : null,
            Classes = { "Switch" },
            MaxHeight = 60,
            MaxWidth = 100,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center,
            Tag = option.Name
        };

        BindIdleEnabled(toggleSwitch);
        toggleSwitch.Bind(ToolTip.TipProperty, new ResourceBindingWithFallback(interfaceOption.DisplayName, option.Name));

        // Sub-options container
        var subOptionsContainer = new StackPanel();

        // Sub-option update logic
        void UpdateSubOptions(int index)
        {
            subOptionsContainer.Children.Clear();
            if (interfaceOption.Cases == null || index < 0 || index >= interfaceOption.Cases.Count) return;

            var selectedCase = interfaceOption.Cases[index];
            if (selectedCase.Option == null || selectedCase.Option.Count == 0) return;

            option.SubOptions ??= new List<MaaInterface.MaaInterfaceSelectOption>();

            foreach (var subOptionName in selectedCase.Option)
            {
                var existing = option.SubOptions.FirstOrDefault(o => o.Name == subOptionName);
                if (existing == null)
                {
                    existing = CreateDefaultSelectOption(subOptionName);
                    option.SubOptions.Add(existing);
                }
                AddSubOption(subOptionsContainer, existing);
            }
        }

        toggleSwitch.IsCheckedChanged += (_, _) =>
        {
            if (resetContext.Restoring) return;
            if (!CanEditOptions || !OptionSelection.SelectIndex(interfaceOption, option,
                    toggleSwitch.IsChecked == true ? yesValue : noValue)) return;
            selectionStatus.IsVisible = false;
            UpdateSubOptions(option.Index ?? -1);
            saveConfigurationAction();
            resetContext.RefreshResetStates();
        };

        // Initialize sub-options
        UpdateSubOptions(selectionValid ? selectedIndex : -1);

        // Label with Icon
        var labelPanel = CreateLabelPanel(interfaceOption.DisplayName, option.Name, interfaceOption.Description, interfaceOption.Document);
        var icon = CreateIcon(interfaceOption);
        icon.Margin = new Thickness(0, 0, 6, 0);
        labelPanel.Children.Insert(0, icon);

        var resetButton = CreateDefaultResetButton(LangKeys.RestoreInputResourceDefault,
            $"RestoreResourceDefault:{option.Name}",
            LanguageHelper.GetLocalizedDisplayName(interfaceOption.DisplayName, interfaceOption.Name), resetContext,
            () => OptionDefaultReset.CanRestoreSelection(option, interfaceOption),
            () => RestoreSelectionDefault(option, interfaceOption, resetContext, selectionStatus, index =>
            {
                toggleSwitch.IsChecked = index < 0 ? null : index == yesValue;
                UpdateSubOptions(index);
            }), toggleSwitch);
        var valueGroup = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center,
            Children = { toggleSwitch, resetButton }
        };

        Grid.SetColumn(labelPanel, 0);
        Grid.SetColumn(valueGroup, 2);
        AddResponsiveBehavior(grid, labelPanel, valueGroup);

        grid.Children.Add(labelPanel);
        grid.Children.Add(valueGroup);
        wrapper.Children.Add(grid);
        wrapper.Children.Add(selectionStatus);

        // Enhanced Sub-option visualization
        wrapper.Children.Add(CreateNestedOptionsBorder(subOptionsContainer));

        return wrapper;
    }

    private Control CreateComboBoxControl(
        MaaInterface.MaaInterfaceSelectOption option,
        MaaInterface.MaaInterfaceOption interfaceOption,
        DragItemViewModel? source = null)
    {
        var wrapper = new StackPanel();
        var resetContext = new DefaultResetContext();
        // 只算当前取值用于显示，不写回；用户选择时才保存。
        var selectionValid = OptionSelection.Evaluate(interfaceOption, option, out var selectedIndex);
        var selectionStatus = CreateSelectionStatus(option);
        var grid = CreateBaseGrid();

        interfaceOption.Cases?.ForEach(c => c.InitializeDisplayName());
        interfaceOption.InitializeIcon();

        var comboBox = new ComboBox
        {
            MinWidth = 120,
            Classes = { "LimitWidth", "OptionEditor" },
            ItemsSource = interfaceOption.Cases,
            SelectedIndex = selectionValid ? selectedIndex : -1,
            HorizontalAlignment = HorizontalAlignment.Stretch
        };

        BindIdleEnabled(comboBox);
        SetupComboBoxTemplate(comboBox);

        // Sub-options container
        var subOptionsContainer = new StackPanel();

        void UpdateSubOptions(int index)
        {
            subOptionsContainer.Children.Clear();
            if (interfaceOption.Cases == null || index < 0 || index >= interfaceOption.Cases.Count) return;

            var selectedCase = interfaceOption.Cases[index];
            if (selectedCase.Option == null || selectedCase.Option.Count == 0) return;

            option.SubOptions ??= new List<MaaInterface.MaaInterfaceSelectOption>();

            foreach (var subOptionName in selectedCase.Option)
            {
                var existing = option.SubOptions.FirstOrDefault(o => o.Name == subOptionName);
                if (existing == null)
                {
                    existing = CreateDefaultSelectOption(subOptionName);
                    option.SubOptions.Add(existing);
                }
                AddSubOption(subOptionsContainer, existing);
            }
        }

        comboBox.SelectionChanged += (_, _) =>
        {
            if (resetContext.Restoring) return;
            var selectedCase = comboBox.SelectedItem as MaaInterface.MaaInterfaceOptionCase;
            var resolvedIndex = selectedCase != null && interfaceOption.Cases != null
                ? interfaceOption.Cases.FindIndex(c => c.Name == selectedCase.Name)
                : comboBox.SelectedIndex;

            if (!CanEditOptions || !OptionSelection.SelectIndex(interfaceOption, option, resolvedIndex)) return;
            selectionStatus.IsVisible = false;
            UpdateSubOptions(resolvedIndex);
            saveConfigurationAction();
            resetContext.RefreshResetStates();
        };

        UpdateSubOptions(selectionValid ? selectedIndex : -1);
        ComboBoxExtensions.SetDisableNavigationOnLostFocus(comboBox, true);
        ComboBoxExtensions.SetCanSearch(comboBox, true);
        ComboBoxExtensions.SetSearchMemberPath(comboBox, "DisplayName");
        comboBox.Bind(ComboBoxExtensions.SearchWatermarkProperty, LanguageHelper.CreateI18nBinding(LangKeys.Search));
        // Header
        var labelPanel = CreateLabelPanel(interfaceOption.DisplayName, option.Name, interfaceOption.Description, interfaceOption.Document);
        var icon = CreateIcon(interfaceOption);
        icon.Margin = new Thickness(0, 0, 6, 0);
        labelPanel.Children.Insert(0, icon);

        var resetButton = CreateDefaultResetButton(LangKeys.RestoreInputResourceDefault,
            $"RestoreResourceDefault:{option.Name}",
            LanguageHelper.GetLocalizedDisplayName(interfaceOption.DisplayName, interfaceOption.Name), resetContext,
            () => OptionDefaultReset.CanRestoreSelection(option, interfaceOption),
            () => RestoreSelectionDefault(option, interfaceOption, resetContext, selectionStatus, index =>
            {
                comboBox.SelectedIndex = index;
                UpdateSubOptions(index);
            }), comboBox);
        var valueGroup = WrapWithResetButton(comboBox, resetButton);

        Grid.SetColumn(labelPanel, 0);
        Grid.SetColumn(valueGroup, 1);

        AddResponsiveBehavior(grid, labelPanel, valueGroup);

        grid.Children.Add(labelPanel);
        grid.Children.Add(valueGroup);

        wrapper.Children.Add(grid);
        wrapper.Children.Add(selectionStatus);

        // Sub-options border
        wrapper.Children.Add(CreateNestedOptionsBorder(subOptionsContainer));

        return wrapper;
    }

    private static TextBlock CreateSelectionStatus(MaaInterface.MaaInterfaceSelectOption option)
    {
        var status = new TextBlock
        {
            IsVisible = option.SelectionError != null,
            Foreground = Brushes.OrangeRed,
            TextWrapping = TextWrapping.Wrap,
            Margin = OptionRowMargin
        };
        if (option.SelectionError != null)
            status.Bind(TextBlock.TextProperty, LanguageHelper.CreateI18nBinding(option.SelectionError));
        return status;
    }

    // ... Methods for Advanced Options, Helper methods below ...
}
