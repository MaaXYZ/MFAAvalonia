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

public class TaskOptionGenerator(TaskQueueViewModel viewModel, Action saveConfigurationAction)
{
    private static readonly Thickness OptionRowMargin = new(10, 3, 10, 3);
    private static readonly Thickness NestedOptionMargin = new(14, 2, 4, 4);
    private static readonly Thickness NestedOptionPadding = new(8, 4, 6, 4);
    private readonly Func<bool> _isTaskRunActive = () => viewModel.Processor?.IsTaskRunActive == true;

    internal TaskOptionGenerator(TaskQueueViewModel viewModel, Action saveConfigurationAction,
        Func<bool> isTaskRunActive) : this(viewModel, saveConfigurationAction)
    {
        _isTaskRunActive = isTaskRunActive ?? throw new ArgumentNullException(nameof(isTaskRunActive));
    }

    private sealed class DefaultResetContext
    {
        public bool Restoring { get; set; }
        public bool Confirming { get; set; }
        public List<Action> RefreshControls { get; } = [];
        public List<Action> RefreshButtons { get; } = [];

        public void RefreshResetStates()
        {
            foreach (var refresh in RefreshButtons) refresh();
        }
    }

    private sealed class DefaultResetButtonState : AvaloniaObject
    {
        public static readonly StyledProperty<bool> CanRestoreProperty =
            AvaloniaProperty.Register<DefaultResetButtonState, bool>(nameof(CanRestore));

        public bool CanRestore
        {
            get => GetValue(CanRestoreProperty);
            set => SetValue(CanRestoreProperty, value);
        }
    }

    // The processor marks a run active before its queued UI notification updates Idle.
    private bool CanEditOptions => viewModel.Idle && Instances.RootViewModel.Idle
        && !_isTaskRunActive();
    
    public void GeneratePanelContent(StackPanel panel, DragItemViewModel dragItem)
    {
        // 检测是否为特殊任务，如果是则生成特殊任务选项面板
        var entry = dragItem.InterfaceItem?.Entry;
        if (!string.IsNullOrEmpty(entry) && AddTaskDialogViewModel.SpecialActionNames.Contains(entry))
        {
            GenerateSpecialTaskPanelContent(panel, dragItem);
            return;
        }

        AddRepeatOption(panel, dragItem);

        if (dragItem.InterfaceItem?.Option != null)
        {
            foreach (var option in dragItem.InterfaceItem.Option.ToList())
            {
                AddOption(panel, option);
            }
        }

        if (dragItem.InterfaceItem?.Advanced != null)
        {
            foreach (var option in dragItem.InterfaceItem.Advanced.ToList())
            {
               AddAdvancedOption(panel, option);
            }
        }
    }

    public void GenerateCommonPanelContent(StackPanel panel, DragItemViewModel dragItem)
    {
        // 检测是否为特殊任务，如果是则生成特殊任务选项面板
        var entry = dragItem.InterfaceItem?.Entry;
        if (!string.IsNullOrEmpty(entry) && AddTaskDialogViewModel.SpecialActionNames.Contains(entry))
        {
            GenerateSpecialTaskPanelContent(panel, dragItem);
            return;
        }

        AddRepeatOption(panel, dragItem);

        if (dragItem.InterfaceItem?.Option != null)
        {
            foreach (var option in dragItem.InterfaceItem.Option.ToList())
            {
                AddOption(panel, option);
            }
        }
    }

    public void GenerateAdvancedPanelContent(StackPanel panel, DragItemViewModel dragItem)
    {
        if (dragItem.InterfaceItem?.Advanced != null)
        {
            foreach (var option in dragItem.InterfaceItem.Advanced.ToList())
            {
                AddAdvancedOption(panel, option);
            }
        }
    }
    
    public void GenerateResourceOptionPanelContent(StackPanel panel, DragItemViewModel dragItem)
    {
        if (dragItem.ResourceItem?.SelectOptions == null)
            return;

        GenerateOptionsPanelContent(panel, dragItem.ResourceItem.SelectOptions);
    }

    public void GenerateOptionsPanelContent(StackPanel panel, IEnumerable<MaaInterface.MaaInterfaceSelectOption> selectOptions)
    {
        var optionList = selectOptions as IList<MaaInterface.MaaInterfaceSelectOption> ?? selectOptions.ToList();
        if (optionList.Count == 0)
            return;

        // 收集所有子选项名称（这些选项不应该在顶级显示）
        var subOptionNames = new HashSet<string>();
        foreach (var selectOption in optionList)
        {
            if (MaaProcessor.Interface?.Option?.TryGetValue(selectOption.Name ?? string.Empty, out var interfaceOption) == true)
            {
                if (interfaceOption.Cases != null)
                {
                    foreach (var caseOption in interfaceOption.Cases)
                    {
                        if (caseOption.Option != null)
                        {
                            foreach (var subOptionName in caseOption.Option)
                            {
                                subOptionNames.Add(subOptionName);
                            }
                        }
                    }
                }
            }
        }

        foreach (var selectOption in optionList)
        {
            if (subOptionNames.Contains(selectOption.Name ?? string.Empty))
                continue;

            AddOption(panel, selectOption);
        }
    }

    private void AddRepeatOption(Panel panel, DragItemViewModel source)
    {
        if (source.InterfaceItem is not { Repeatable: true }) return;
        
        var grid = CreateBaseGrid();

        var textBlock = CreateLabelText("RepeatOption");
        Grid.SetColumn(textBlock, 0);
        grid.Children.Add(textBlock);

        var numericUpDown = new NumericUpDown
        {
            Value = source.InterfaceItem.RepeatCount ?? 1,
            VerticalAlignment = VerticalAlignment.Center,
            MinWidth = 120,
            Margin = new Thickness(0, 2, 0, 2),
            Increment = 1,
            Minimum = -1,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            Classes = { "TaskOptionLikeCombo" },
        };
        
        BindIdleEnabled(numericUpDown);
        
        numericUpDown.ValueChanged += (_, _) =>
        {
            source.InterfaceItem.RepeatCount = Convert.ToInt32(numericUpDown.Value);
            saveConfigurationAction();
        };
        
        Grid.SetColumn(numericUpDown, 1);
        AddResponsiveBehavior(grid, textBlock, numericUpDown);
        
        grid.Children.Add(numericUpDown);
        panel.Children.Add(grid);
    }

    private void AddOption(Panel panel, MaaInterface.MaaInterfaceSelectOption option)
    {
        if (MaaProcessor.Interface?.Option?.TryGetValue(option.Name ?? string.Empty, out var interfaceOption) != true) return;

        // 过滤：根据 option.controller / option.resource 隐藏不适用项（任务 11）
        if (!IsOptionApplicable(interfaceOption)) return;

        Control control;

        if (interfaceOption.IsHotkey)
        {
            control = CreateHotkeyControl(option, interfaceOption);
        }
        else if (interfaceOption.IsInput)
        {
            control = CreateInputControl(option, interfaceOption);
        }
        else if (interfaceOption.IsCheckbox)
        {
            // checkbox 类型：多选 ToggleButton 列表（任务 8）
            control = CreateCheckboxControl(option, interfaceOption);
        }
        else if ((interfaceOption.IsSwitch && interfaceOption.Cases.ShouldSwitchButton(out var yes, out var no)) ||
                 interfaceOption.Cases.ShouldSwitchButton(out yes, out no)) // Try both conditions with/without type checking logic
        {
            control = CreateToggleControl(option, yes, no, interfaceOption);
        }
        else
        {
            control = CreateComboBoxControl(option, interfaceOption);
        }

        panel.Children.Add(control);
    }

    /// <summary>
    /// 检查 option 是否适用于当前控制器和资源（任务 11）
    /// </summary>
    private bool IsOptionApplicable(MaaInterface.MaaInterfaceOption interfaceOption)
    {
        var currentControllerName = viewModel.GetCurrentControllerName();

        return MaaInterfaceActivationHelper.IsOptionApplicable(
            MaaProcessor.Interface,
            interfaceOption,
            currentControllerName,
            viewModel.CurrentResource);
    }

    /// <summary>
    /// 创建 checkbox 类型的多选 ToggleButton 控件（任务 8）
    /// </summary>
    private Control CreateCheckboxControl(MaaInterface.MaaInterfaceSelectOption option, MaaInterface.MaaInterfaceOption interfaceOption, DragItemViewModel? source = null)
    {
        var container = new StackPanel { Margin = new Thickness(10, 10, 10, 6), Spacing = 4 };
        var resetContext = new DefaultResetContext();
        var caseButtons = new List<(string Name, ToggleButton Button)>();

        interfaceOption.InitializeIcon();

        // Header（显示 option 名称和图标）
        var header = CreateOptionHeader(interfaceOption);
        header.Margin = new Thickness(0); // 外层 container 已提供垂直间距，去掉 header 内部多余的上下 margin
        container.Children.Add(header);

        // 没有用户值时按当前默认显示，不写回；用户点选时才保存选择（任务 9）
        // WrapPanel of ToggleButtons（等宽按钮，自然换行）
        var wrapPanel = new WrapPanel
        {
            Margin = new Thickness(0, 2, 0, 2),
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
                    Margin = new Thickness(2,2,6,6),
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
                if (caseOption.HasDescription)
                {
                    var tooltipBlock = new TooltipBlock
                    {
                        Margin = new Thickness(2, 0, 0, 0),
                        VerticalAlignment = VerticalAlignment.Center
                    };
                    tooltipBlock.Bind(TooltipBlock.TooltipTextProperty,
                        new Binding(nameof(MaaInterface.MaaInterfaceOptionCase.DisplayDescription)) { Source = caseOption });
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
        var hasOptionDescription = !string.IsNullOrWhiteSpace(GetTooltipText(interfaceOption.Description, interfaceOption.Document));
        var isSingleInput = interfaceOption.Inputs?.Count == 1;
        
        // 单输入且有 option description 时，需要显示 header，所以使用与多输入相同的 margin
        var needsHeader = !isSingleInput || hasOptionDescription;
        
        var container = new StackPanel
        {
            Margin = needsHeader ? new Thickness(10, 3, 10, 3) : new Thickness(0),
            Spacing = 4
        };

        if (interfaceOption.Inputs == null || interfaceOption.Inputs.Count == 0) return container;

        // 只登记密码字段；没有用户值的字段按当前默认显示，用户输入时才写入。
        option.MarkPasswordFields(interfaceOption);

        interfaceOption.InitializeIcon();

        // Header for multi-input options OR single input with option description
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
            container.Children.Add(header);
        }

        var currentValues = OptionValues.GetFieldValues(interfaceOption, option);
        foreach (var input in interfaceOption.Inputs)
        {
            if (string.IsNullOrEmpty(input.Name)) continue;

            var currentValue = currentValues[input.Name];

            if (input.UseBooleanSwitch)
            {
                container.Children.Add(CreateBoolInputControl(input, currentValue, option, interfaceOption, resetContext, allowReset));
            }
            else
            {
                container.Children.Add(CreateStringInputControl(input, currentValue, option, interfaceOption, resetContext, allowReset));
            }
        }

        // Rebuild the cached pipeline from loaded values before any caller can run the task.
        UpdatePipeline(option, interfaceOption);
        resetContext.RefreshResetStates();
        return container;
    }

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
        bool allowReset)
    {
        var grid = CreateBaseGrid();
        
        // Adjust margin based on whether header is shown
        var hasOptionDescription = !string.IsNullOrWhiteSpace(GetTooltipText(interfaceOption.Description, interfaceOption.Document));
        var needsHeader = interfaceOption.Inputs.Count > 1 || hasOptionDescription;
        
        if (needsHeader)
        {
            // When header is shown, container already has margin, so grid needs no extra left/right margin
            grid.Margin = new Thickness(0, 3, 0, 3);
        }
        else
        {
            // Single input without header needs its own margin
            grid.Margin = OptionRowMargin;
        }

        // TextBox
        var displayValue = currentValue == MaaInterface.MaaInterfaceOption.ExplicitNullMarker ? "null" : currentValue;
        var textBox = new TextBox
        {
            MinWidth = 120,
            Margin = new Thickness(0, 2, 0, 2),
            BorderThickness = new Thickness(1),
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

        // Label Panel
        var labelPanel = CreateLabelPanel(input.DisplayName, input.Name, input.Description);

        // Icon (Show only if single input WITHOUT header, because header already has icon)
        if (!needsHeader)
        {
            var icon = CreateIcon(interfaceOption);
            icon.Margin = new Thickness(0, 0, 6, 0);
            labelPanel.Children.Insert(0, icon);
        }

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
        bool allowReset)
    {
        // Adjust margin based on whether header is shown
        var hasOptionDescription = !string.IsNullOrWhiteSpace(GetTooltipText(interfaceOption.Description, interfaceOption.Document));
        var needsHeader = interfaceOption.Inputs.Count > 1 || hasOptionDescription;
        
        var grid = CreateBaseGrid();
        grid.Margin = needsHeader ? new Thickness(0, 3, 0, 3) : new Thickness(10, 6, 10, 6);

        bool isChecked = currentValue.Equals("true", StringComparison.OrdinalIgnoreCase) || currentValue == "1";

        var toggleSwitch = new ToggleSwitch
        {
            IsChecked = isChecked,
            Classes = { "Switch" },
            MaxHeight = 60,
            MaxWidth = 100,
            Margin = new Thickness(0, 2, 0, 2),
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

        var labelPanel = CreateLabelPanel(input.DisplayName, input.Name, input.Description);
        labelPanel.Margin = new Thickness(0, 0, 5, 0);

        Grid.SetColumn(labelPanel, 0);
        var inputControl = AddInputDefaultReset(toggleSwitch, input, option, interfaceOption, resetContext, allowReset);
        Grid.SetColumn(inputControl, 1);
        AddResponsiveBehavior(grid, labelPanel, inputControl);
        
        grid.Children.Add(labelPanel);
        grid.Children.Add(inputControl);

        return grid;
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
            ColumnDefinitions =
            {
                new ColumnDefinition { Width = GridLength.Auto },
                new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) },
                new ColumnDefinition { Width = GridLength.Auto }
            },
            Margin = OptionRowMargin
        };
        
        interfaceOption.InitializeIcon();

        var toggleSwitch = new ToggleSwitch
        {
            IsChecked = selectionValid ? selectedIndex == yesValue : null,
            Classes = { "Switch" },
            MaxHeight = 60,
            MaxWidth = 100,
            Margin = new Thickness(0, 4, 0, 4),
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
        AddToggleResponsiveBehavior(grid, labelPanel, valueGroup);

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
            Classes = { "LimitWidth" },
            Margin = new Thickness(0, 2, 0, 2),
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

    private void AddAdvancedOption(Panel panel, MaaInterface.MaaInterfaceSelectAdvanced option)
    {
        if (MaaProcessor.Interface?.Advanced?.TryGetValue(option.Name, out var interfaceOption) != true) return;

        // Iterate fields
        for (int i = 0; interfaceOption.Field != null && i < interfaceOption.Field.Count; i++)
        {
            var field = interfaceOption.Field[i];
            var type = i < (interfaceOption.Type?.Count ?? 0) ? (interfaceOption.Type?[i] ?? "string") : (interfaceOption.Type?.Count > 0 ? interfaceOption.Type[0] : "string");

            // Resolve default value
            string defaultValue = string.Empty;
            if (option.Data.TryGetValue(field, out var value))
            {
                defaultValue = value;
            }
            else if (interfaceOption.Default != null && interfaceOption.Default.Count > i)
            {
                var defaultToken = interfaceOption.Default[i];
                defaultValue = defaultToken is JArray arr ? (arr.Count > 0 ? arr[0].ToString() : "") : defaultToken.ToString();
            }

            var grid = CreateBaseGrid();

            // AutoCompleteBox
            var autoCompleteBox = new AutoCompleteBox
            {
                MinWidth = 120,
                Margin = new Thickness(0, 2, 0, 2),
                Text = defaultValue,
                IsTextCompletionEnabled = true,
                FilterMode = AutoCompleteFilterMode.Custom,
                ItemFilter = (search, item) => 
                {
                    if (string.IsNullOrEmpty(search)) return true;
                    return item?.ToString()?.Contains(search, StringComparison.InvariantCultureIgnoreCase) ?? false;
                }
            };
            
            BindIdleEnabled(autoCompleteBox);
            
            // Completion Items
            if (interfaceOption.Default != null && interfaceOption.Default.Count > i)
            {
                var defaultToken = interfaceOption.Default[i];
                if (defaultToken is JArray arr)
                    autoCompleteBox.ItemsSource = arr.Select(item => item.ToString()).ToList();
                else
                    autoCompleteBox.ItemsSource = new List<string> { defaultToken.ToString(), string.Empty };
                
                if (autoCompleteBox.ItemsSource is System.Collections.IEnumerable items && items.Cast<object>().Any())
                      Interaction.GetBehaviors(autoCompleteBox).Add(new AutoCompleteBehavior());
            }

            // Events
            autoCompleteBox.TextChanged += (_, _) => HandleAdvancedInputChange(autoCompleteBox, option, field, type, interfaceOption);
            autoCompleteBox.SelectionChanged += (_, _) => 
            {
                if (autoCompleteBox.SelectedItem is string selectedText)
                {
                    autoCompleteBox.Text = selectedText;
                    // Change event will be fired by setting Text
                }
            };

            // Initial manual trigger if needed? No, Text is set.

            // Label
            var labelPanel = CreateLabelPanel(field, null, interfaceOption.Description, interfaceOption.Document, isResourceBinding: true);
            Grid.SetColumn(labelPanel, 0);
            Grid.SetColumn(autoCompleteBox, 1);
            
            AddResponsiveBehavior(grid, labelPanel, autoCompleteBox);
            
            grid.Children.Add(labelPanel);
            grid.Children.Add(autoCompleteBox);
            panel.Children.Add(grid);
        }
    }

    private void AddSubOption(StackPanel container, MaaInterface.MaaInterfaceSelectOption subOption)
    {
         if (MaaProcessor.Interface?.Option?.TryGetValue(subOption.Name ?? string.Empty, out var subInterfaceOption) != true) return;
         
         Control control;
         if (subInterfaceOption.IsHotkey)
            control = CreateHotkeyControl(subOption, subInterfaceOption);
         else if (subInterfaceOption.IsInput)
            control = CreateInputControl(subOption, subInterfaceOption);
         else if (subInterfaceOption.IsCheckbox)
            control = CreateCheckboxControl(subOption, subInterfaceOption);
         else if ((subInterfaceOption.IsSwitch && subInterfaceOption.Cases.ShouldSwitchButton(out var yes, out var no)) ||
                  subInterfaceOption.Cases.ShouldSwitchButton(out yes, out no))
            control = CreateToggleControl(subOption, yes, no, subInterfaceOption);
         else
            control = CreateComboBoxControl(subOption, subInterfaceOption);

         container.Children.Add(control);
    }

    // Helper Creation Methods

    /// <param name="targetName">Field or group name, so screen readers can tell the buttons apart.</param>
    /// <param name="focusTarget">Receives focus after a restore disables the button.</param>
    private Button CreateDefaultResetButton(string tooltipKey, string automationId, string targetName,
        DefaultResetContext context, Func<bool> canRestore, Action restore, Control? focusTarget = null)
    {
        var state = new DefaultResetButtonState();
        var button = new Button
        {
            Width = 32,
            Height = 32,
            MinWidth = 32,
            Padding = new Thickness(6),
            Margin = new Thickness(4, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center,
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            Content = new FluentIcons.Avalonia.Fluent.FluentIcon
            {
                Icon = FluentIcons.Common.Icon.ArrowReset,
                IconSize = FluentIcons.Common.IconSize.Size20,
                IconVariant = FluentIcons.Common.IconVariant.Regular
            }
        };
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
        button.Bind(Visual.OpacityProperty, new Binding(nameof(DefaultResetButtonState.CanRestore))
        {
            Source = state,
            Converter = new FuncValueConverter<bool, double>(value => value ? 0.8 : 0.22)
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
    private static Grid WrapWithResetButton(Control valueControl, Button button)
    {
        var wrapper = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("*,Auto"),
            MinWidth = Math.Max(valueControl.MinWidth, 100) + button.MinWidth + button.Margin.Left,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Center
        };
        Grid.SetColumn(valueControl, 0);
        Grid.SetColumn(button, 1);
        wrapper.Children.Add(valueControl);
        wrapper.Children.Add(button);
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
    private static void AddToggleResponsiveBehavior(Grid grid, Control label, Control value)
    {
        grid.SizeChanged += (_, _) =>
        {
            label.Measure(Size.Infinity);
            value.Measure(Size.Infinity);
            var narrow = label.DesiredSize.Width + value.DesiredSize.Width > grid.Bounds.Width;
            if (narrow == (Grid.GetRow(value) == 1)) return;
            grid.RowDefinitions.Clear();
            if (narrow)
            {
                grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            }
            Grid.SetRow(value, narrow ? 1 : 0);
            Grid.SetColumn(value, narrow ? 0 : 2);
            Grid.SetColumnSpan(value, narrow ? 3 : 1);
        };
    }

    private static void AddHeaderAction(Control header, Button button)
    {
        if (header is StackPanel headerPanel)
            headerPanel.Children.Add(button);
    }

    private Control AddInputDefaultReset(Control inputControl,
        MaaInterface.MaaInterfaceOptionInput input, MaaInterface.MaaInterfaceSelectOption option,
        MaaInterface.MaaInterfaceOption interfaceOption, DefaultResetContext context, bool allowReset)
    {
        if (!allowReset || !OptionDefaultReset.SupportsRestore(input)) return inputControl;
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

    private Grid CreateBaseGrid()
    {
        var grid = new Grid
        {
            ColumnDefinitions =
            {
                new ColumnDefinition { Width = new GridLength(5, GridUnitType.Star) },
                new ColumnDefinition { Width = new GridLength(6, GridUnitType.Star) }
            },
            Margin = OptionRowMargin
        };
        return grid;
    }

    private Grid CreateSpecialTaskGrid(bool isFirstRow = false) => CreateBaseGrid();

    private Border CreateNestedOptionsBorder(StackPanel content)
    {
        var border = new Border
        {
            BorderThickness = new Thickness(2, 0, 0, 0),
            CornerRadius = new CornerRadius(0, 4, 4, 0),
            Margin = NestedOptionMargin,
            Padding = NestedOptionPadding,
            Child = content
        };
        border.Bind(Border.BorderBrushProperty, new DynamicResourceExtension("SukiPrimaryColor"));
        border.Bind(Border.BackgroundProperty, new DynamicResourceExtension("SukiPrimaryColor5"));
        border.Bind(Visual.IsVisibleProperty, new Binding("Children.Count")
        {
            Source = content,
            Converter = new FuncValueConverter<int, bool>(count => count > 0)
        });
        return border;
    }

    private StackPanel CreateLabelPanel(string displayName, string? name, string? description, List<string>? document = null, bool isResourceBinding = false, bool useI18n = false)
    {
        var stackPanel = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            MinWidth = 180,
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Left
        };
        
        var textBlock = new TextBlock
        {
            FontSize = 14,
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Left,
            TextWrapping = TextWrapping.NoWrap,
            TextTrimming = TextTrimming.CharacterEllipsis
        };
        
        if (useI18n)
            textBlock.Bind(TextBlock.TextProperty, LanguageHelper.CreateI18nBinding(displayName));
        else if (isResourceBinding)
            textBlock.Bind(TextBlock.TextProperty, new ResourceBinding(displayName));
        else
            textBlock.Bind(TextBlock.TextProperty, new ResourceBindingWithFallback(displayName, name));

        textBlock.Bind(TextBlock.ForegroundProperty, new DynamicResourceExtension("SukiLowText"));
        stackPanel.Children.Add(textBlock);
        
        var tooltipText = GetTooltipText(description, document);
        if (!string.IsNullOrWhiteSpace(tooltipText))
        {
            var docBlock = new TooltipBlock();
            docBlock.Bind(TooltipBlock.TooltipTextProperty, new ResourceBinding(tooltipText));
            docBlock.Margin = new Thickness(4, 0, 0, 0); // Spacing
            stackPanel.Children.Add(docBlock);
        }
        
        return stackPanel;
    }

    private static TextBlock CreateLabelText(string key)
    {
        var textBlock = new TextBlock
        {
            FontSize = 14,
            MinWidth = 180,
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Left
        };
        textBlock.Bind(TextBlock.TextProperty, LanguageHelper.CreateI18nBinding(key));
        textBlock.Bind(TextBlock.ForegroundProperty, new DynamicResourceExtension("SukiLowText"));
        return textBlock;
    }

    private DisplayIcon CreateIcon(MaaInterface.MaaInterfaceOption interfaceOption)
    {
        var iconDisplay = new DisplayIcon
        {
            IconSize = 20,
            Margin = new Thickness(0, 0, 6, 0),
            VerticalAlignment = VerticalAlignment.Center
        };
        iconDisplay.Bind(DisplayIcon.IconSourceProperty, new Binding(nameof(MaaInterface.MaaInterfaceOption.ResolvedIcon)) { Source = interfaceOption });
        iconDisplay.Bind(Visual.IsVisibleProperty, new Binding(nameof(MaaInterface.MaaInterfaceOption.HasIcon)) { Source = interfaceOption });
        return iconDisplay;
    }

    private Control CreateOptionHeader(MaaInterface.MaaInterfaceOption interfaceOption)
    {
        var headerPanel = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 4, 0, 4)
        };

        var icon = CreateIcon(interfaceOption);
        icon.Margin = new Thickness(0, 0, 6, 0);
        headerPanel.Children.Add(icon);

        var headerText = new TextBlock
        {
            FontSize = 14,
        };
        headerText.Bind(TextBlock.TextProperty, new ResourceBindingWithFallback(interfaceOption.DisplayName, interfaceOption.Name));
        headerText.Bind(TextBlock.ForegroundProperty, new DynamicResourceExtension("SukiLowText"));
        headerPanel.Children.Add(headerText);

        // 添加 TooltipBlock 显示 Option 级别的 Description
        var tooltipText = GetTooltipText(interfaceOption.Description, interfaceOption.Document);
        if (!string.IsNullOrWhiteSpace(tooltipText))
        {
            var docBlock = new TooltipBlock();
            docBlock.Bind(TooltipBlock.TooltipTextProperty, new ResourceBinding(tooltipText));
            docBlock.Margin = new Thickness(4, 0, 0, 0);
            headerPanel.Children.Add(docBlock);
        }

        return headerPanel;
    }

    private void BindIdleEnabled(Control control)
    {
        control.Bind(Control.IsEnabledProperty, new Binding("Idle") { Source = Instances.RootViewModel });
    }

    private void AddResponsiveBehavior(Grid grid, Control label, Control input)
    {
        grid.SizeChanged += (sender, e) =>
        {
            if (sender is not Grid currentGrid) return;
            double totalMinWidth = currentGrid.Children.Sum(c => c is Control ctrl ? ctrl.MinWidth : 0);
            double availableWidth = currentGrid.Bounds.Width - currentGrid.Margin.Left - currentGrid.Margin.Right;

             // Responsive Switch
            if (availableWidth < totalMinWidth * 0.8)
            {
                currentGrid.ColumnDefinitions.Clear();
                currentGrid.RowDefinitions.Clear();
                currentGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                currentGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

                Grid.SetRow(label, 0);
                Grid.SetRow(input, 1);
                Grid.SetColumn(label, 0);
                Grid.SetColumn(input, 0);
            }
            else
            {
                currentGrid.RowDefinitions.Clear();
                currentGrid.ColumnDefinitions.Clear();
                currentGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(5, GridUnitType.Star) });
                currentGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(6, GridUnitType.Star) });

                Grid.SetRow(label, 0);
                Grid.SetRow(input, 0);
                Grid.SetColumn(label, 0);
                Grid.SetColumn(input, 1);
            }
        };
    }

    // Logic Helpers

    private void HandleStringInputChange(TextBox textBox, MaaInterface.MaaInterfaceOptionInput input, MaaInterface.MaaInterfaceSelectOption option, MaaInterface.MaaInterfaceOption interfaceOption)
    {
        var text = textBox.Text ?? string.Empty;
        var pipelineType = input.PipelineType?.ToLower() ?? "string";

        if (pipelineType == "int" && input.InputType == null && input.Type == null && !input.IsPassword
            && !IsValidIntegerInput(text))
        {
            var oldIdx = textBox.CaretIndex;
            textBox.Text = FilterToInteger(text);
            if (oldIdx <= textBox.Text.Length) textBox.CaretIndex = oldIdx;
            text = textBox.Text;
        }

        UpdateInputValidation(textBox, input, interfaceOption);
        (option.Data ??= new Dictionary<string, string?>())[input.Name!] =
            text == "null" ? MaaInterface.MaaInterfaceOption.ExplicitNullMarker : text;
        UpdatePipeline(option, interfaceOption);
        saveConfigurationAction();
    }

    private static void UpdateInputValidation(TextBox textBox, MaaInterface.MaaInterfaceOptionInput input, MaaInterface.MaaInterfaceOption interfaceOption)
    {
        var validation = interfaceOption.ValidateInput(input.Name ?? string.Empty, textBox.Text ?? string.Empty);
        if (validation.IsValid)
            textBox.Bind(TextBox.BorderBrushProperty, new DynamicResourceExtension("SukiControlBorderBrush"));
        else
            textBox.BorderBrush = Brushes.Red;

    }
    
    private void HandleAdvancedInputChange(AutoCompleteBox box, MaaInterface.MaaInterfaceSelectAdvanced option, string field, string type, MaaInterfaceAdvancedOption interfaceOption)
    {
        if (type.ToLower() == "int" && !IsValidIntegerInput(box.Text))
                box.Text = FilterToInteger(box.Text);

        option.Data[field] = box.Text;
        option.PipelineOverride = interfaceOption.GenerateProcessedPipeline(option.Data);
        saveConfigurationAction();
    }
    
    private void UpdatePipeline(MaaInterface.MaaInterfaceSelectOption option, MaaInterface.MaaInterfaceOption interfaceOption)
    {
        if (interfaceOption.PipelineOverride != null)
        {
             option.PipelineOverride = interfaceOption.GenerateProcessedPipeline(
                 OptionValues.GetFieldValues(interfaceOption, option));
        }
    }

    /// <summary>新展开的子选项只带名字，取值跟随当前默认，用户编辑时才写入。</summary>
    private static MaaInterface.MaaInterfaceSelectOption CreateDefaultSelectOption(string optionName)
        => new() { Name = optionName };

    private static string? GetTooltipText(string? description, List<string>? document)
    {
         if (!string.IsNullOrWhiteSpace(description))
         {
             var result = description.ResolveContentAsync(transform: false).GetAwaiter().GetResult();
             // 如果结果与输入相同（未被解析），尝试通过 resx i18n 系统解析（支持特殊任务描述等）
             if (result == description)
             {
                 var localized = description.ToLocalization();
                 if (localized != description)
                     return localized;
             }
             return result;
         }
             
         if (document is { Count: > 0 })
         {
             try { return LanguageHelper.GetLocalizedString(Regex.Unescape(string.Join("\\n", document))); }
             catch { return string.Join("\n", document); }
         }
         return null;
    }
    
    // Utils
    private bool IsValidIntegerInput(string text)
    {
        if (string.IsNullOrEmpty(text) || text == "-") return true;
        if (text.StartsWith("-") && (text.Length == 1 || (!char.IsDigit(text[1])))) return false;
        return text.All(c => c == '-' || char.IsDigit(c)) && text.Count(c => c == '-') <= 1 && text.LastIndexOf('-') <= 0;
    }
    private string FilterToInteger(string text)
    {
         var filtered = new string(text.Where(c => c == '-' || char.IsDigit(c)).ToArray());
         if (filtered.Contains('-') && (filtered[0] != '-' || filtered.Count(c => c == '-') > 1))
             filtered = filtered.Replace("-", "");
         if (string.IsNullOrEmpty(filtered) || filtered == "-") return filtered;
         return filtered.Length > 1 && filtered[0] == '0' ? filtered.TrimStart('0') : filtered; 
    }
    
    private void SetupComboBoxTemplate(ComboBox comboBox)
    {
        // ... Copy ItemTemplate and SelectionBoxItemTemplate from original ...
        // Simplification for brevity in this step, but fully implemented in real code
        
        // IMPORTANT: Copying the complex DataTemplates for ComboBox items (Icons + MarqueeText/TextBlock + Tooltip)
        // I will implement a helper to create the DataTemplate to avoid duplicating code between ItemTemplate and SelectionBoxItemTemplate
        comboBox.ItemTemplate = new FuncDataTemplate<MaaInterface.MaaInterfaceOptionCase>((caseOption, _) => CreateComboBoxItemContent(caseOption, true));
        comboBox.SelectionBoxItemTemplate = new FuncDataTemplate<MaaInterface.MaaInterfaceOptionCase>((caseOption, _) => CreateComboBoxItemContent(caseOption, false));
    }
    
    private Control CreateComboBoxItemContent(MaaInterface.MaaInterfaceOptionCase? caseOption, bool isMarquee)
    {
         var grid = new Grid
         {
             ColumnDefinitions =
             {
                 new ColumnDefinition { Width = GridLength.Auto },
                 new ColumnDefinition { Width = GridLength.Star },
                 new ColumnDefinition { Width = GridLength.Auto }
             },
             HorizontalAlignment = HorizontalAlignment.Stretch
         };
         
         var iconDisplay = new DisplayIcon { IconSize = 20, Margin = new Thickness(0,0,6,0), VerticalAlignment = VerticalAlignment.Center };
         iconDisplay.Bind(DisplayIcon.IconSourceProperty, new Binding(nameof(MaaInterface.MaaInterfaceOptionCase.ResolvedIcon)) { Source = caseOption });
         iconDisplay.Bind(Visual.IsVisibleProperty, new Binding(nameof(MaaInterface.MaaInterfaceOptionCase.HasIcon)) { Source = caseOption });
         Grid.SetColumn(iconDisplay, 0);

         Control textControl;
         if (isMarquee)
         {
             var marquee = new MarqueeTextBlock { VerticalContentAlignment = VerticalAlignment.Center };
             marquee.Bind(MarqueeTextBlock.ForegroundProperty, new DynamicResourceExtension("SukiText"));
             marquee.Bind(MarqueeTextBlock.TextProperty, new Binding(nameof(MaaInterface.MaaInterfaceOptionCase.DisplayName)) { Source = caseOption });
             marquee.Bind(ToolTip.TipProperty, new Binding(nameof(MaaInterface.MaaInterfaceOptionCase.DisplayName)) { Source = caseOption });
             ToolTip.SetShowDelay(marquee, 100);
             textControl = marquee;
         }
         else
         {
             var tb = new TextBlock { TextTrimming = TextTrimming.WordEllipsis, TextWrapping = TextWrapping.NoWrap, VerticalAlignment = VerticalAlignment.Center };
             tb.Bind(TextBlock.ForegroundProperty, new DynamicResourceExtension("SukiText"));
             tb.Bind(TextBlock.TextProperty, new Binding(nameof(MaaInterface.MaaInterfaceOptionCase.DisplayName)) { Source = caseOption });
             tb.Bind(ToolTip.TipProperty, new Binding(nameof(MaaInterface.MaaInterfaceOptionCase.DisplayName)) { Source = caseOption });
             textControl = tb;
         }
         Grid.SetColumn(textControl, 1);
         
         // 始终创建 TooltipBlock，由绑定控制可见性，避免模板回收阶段 caseOption 为空时空引用
         var tooltipBlock = new TooltipBlock { Margin = new Thickness(4, 0, 0, 0) };
         tooltipBlock.Bind(TooltipBlock.TooltipTextProperty, new Binding(nameof(MaaInterface.MaaInterfaceOptionCase.DisplayDescription)) { Source = caseOption });
         tooltipBlock.Bind(Visual.IsVisibleProperty, new Binding(nameof(MaaInterface.MaaInterfaceOptionCase.HasDescription)) { Source = caseOption });
         Grid.SetColumn(tooltipBlock, 2);
         grid.Children.Add(tooltipBlock);
         
         grid.Children.Add(iconDisplay);
         grid.Children.Add(textControl);
         
         return grid;
    }

    #region 特殊任务选项面板

    /// <summary>
    /// 获取特殊任务当前的 custom_action_param JObject
    /// </summary>
    private static JObject GetActionParam(DragItemViewModel dragItem)
    {
        var entry = dragItem.InterfaceItem?.Entry;
        if (string.IsNullOrEmpty(entry) || dragItem.InterfaceItem?.PipelineOverride == null)
            return new JObject();

        if (dragItem.InterfaceItem.PipelineOverride.TryGetValue(entry, out var node) && node is JObject obj)
        {
            var paramToken = obj["custom_action_param"];
            if (paramToken is JObject paramObj)
                return paramObj;
            // 兼容旧版序列化为字符串的情况
            if (paramToken is JValue { Type: JTokenType.String } strVal)
            {
                try { return JObject.Parse((string)strVal!); }
                catch { return new JObject(); }
            }
        }
        return AddTaskDialogViewModel.GetDefaultActionParam(entry);
    }

    /// <summary>
    /// 更新特殊任务的 custom_action_param
    /// </summary>
    private void UpdateActionParam(DragItemViewModel dragItem, JObject param)
    {
        var entry = dragItem.InterfaceItem?.Entry;
        if (string.IsNullOrEmpty(entry) || dragItem.InterfaceItem?.PipelineOverride == null) return;

        if (dragItem.InterfaceItem.PipelineOverride.TryGetValue(entry, out var node) && node is JObject obj)
        {
            obj["custom_action_param"] = param;
        }
        saveConfigurationAction();
    }

    /// <summary>
    /// 根据 Entry 分发到对应的特殊任务选项面板生成方法
    /// </summary>
    private void GenerateSpecialTaskPanelContent(StackPanel panel, DragItemViewModel dragItem)
    {
        var entry = dragItem.InterfaceItem?.Entry;
        if (string.IsNullOrEmpty(entry)) return;

        switch (entry)
        {
            case "CountdownAction":
                AddCountdownOptions(panel, dragItem);
                break;
            case "TimedWaitAction":
                AddTimedWaitOptions(panel, dragItem);
                break;
            case "SystemNotificationAction":
                AddSystemNotificationOptions(panel, dragItem);
                break;
            case "CustomProgramAction":
                AddCustomProgramOptions(panel, dragItem);
                break;
            case "KillProcessAction":
                AddKillProcessOptions(panel, dragItem);
                break;
            case "ComputerOperationAction":
                AddComputerOperationOptions(panel, dragItem);
                break;
            case "WebhookAction":
                AddWebhookOptions(panel, dragItem);
                break;
            case "SwitchInstanceAction":
                AddSwitchInstanceOptions(panel, dragItem);
                break;
        }
    }

    /// <summary>
    /// 倒计时 - seconds (NumericUpDown)
    /// </summary>
    private void AddCountdownOptions(StackPanel panel, DragItemViewModel dragItem)
    {
        var param = GetActionParam(dragItem);
        var grid = CreateSpecialTaskGrid(isFirstRow: true);

        var label = CreateLabelPanel(LangKeys.SpecialTask_CountdownSeconds, null, null, useI18n: true);
        Grid.SetColumn(label, 0);
        grid.Children.Add(label);

        var numericUpDown = new NumericUpDown
        {
            Value = (int?)param["seconds"] ?? 60,
            Minimum = 1,
            Maximum = 86400,
            Increment = 1,
            MinWidth = 120,
            Margin = new Thickness(0, 2, 0, 2),
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            Classes = { "TaskOptionLikeCombo" },
        };
        BindIdleEnabled(numericUpDown);
        numericUpDown.ValueChanged += (_, _) =>
        {
            param["seconds"] = Convert.ToInt32(numericUpDown.Value);
            UpdateActionParam(dragItem, param);
        };

        Grid.SetColumn(numericUpDown, 1);
        AddResponsiveBehavior(grid, label, numericUpDown);
        grid.Children.Add(numericUpDown);
        panel.Children.Add(grid);
    }

    /// <summary>
    /// 切换实例 - 目标实例下拉选择（含自己，用于单实例循环）
    /// </summary>
    private void AddSwitchInstanceOptions(StackPanel panel, DragItemViewModel dragItem)
    {
        var param = GetActionParam(dragItem);
        var grid = CreateSpecialTaskGrid(isFirstRow: true);

        var label = CreateLabelPanel(LangKeys.SpecialTask_SwitchInstanceTarget, null, null, useI18n: true);
        Grid.SetColumn(label, 0);
        grid.Children.Add(label);

        var instances = MaaProcessorManager.Instance.GetAllInstanceIdsAndNames();
        var names = instances.Select(i => i.Name).ToList();

        var comboBox = new ComboBox
        {
            MinWidth = 120,
            Margin = new Thickness(0, 2, 0, 2),
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            Classes = { "TaskOptionLikeCombo" },
            ItemsSource = names,
        };
        BindIdleEnabled(comboBox);

        var current = (string?)param["target_instance"];
        var currentIndex = string.IsNullOrWhiteSpace(current)
            ? -1
            : instances.FindIndex(i => i.Name == current || i.Id == current);
        if (currentIndex >= 0)
            comboBox.SelectedIndex = currentIndex;

        comboBox.SelectionChanged += (_, _) =>
        {
            if (comboBox.SelectedIndex < 0 || comboBox.SelectedIndex >= names.Count) return;
            param["target_instance"] = names[comboBox.SelectedIndex];
            UpdateActionParam(dragItem, param);
        };

        Grid.SetColumn(comboBox, 1);
        AddResponsiveBehavior(grid, label, comboBox);
        grid.Children.Add(comboBox);
        panel.Children.Add(grid);
    }

    /// <summary>
    /// 定时等待 - 等待到指定时间 (hour:minute)，使用 TimePicker 控件
    /// </summary>
    private void AddTimedWaitOptions(StackPanel panel, DragItemViewModel dragItem)
    {
        var param = GetActionParam(dragItem);
        var grid = CreateSpecialTaskGrid(isFirstRow: true);

        var label = CreateLabelPanel(LangKeys.SpecialTask_WaitUntilTime, null, null, useI18n: true);
        Grid.SetColumn(label, 0);
        grid.Children.Add(label);

        var hour = (int?)param["hour"] ?? 0;
        var minute = (int?)param["minute"] ?? 0;

        var timePicker = new TimePicker
        {
            ClockIdentifier = "24HourClock",
            SelectedTime = new TimeSpan(hour, minute, 0),
            MinWidth = 120,
            Margin = new Thickness(0, 2, 0, 2),
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            Classes = { "TaskOptionLikeCombo" },
        };
        BindIdleEnabled(timePicker);

        timePicker.SelectedTimeChanged += (_, _) =>
        {
            var time = timePicker.SelectedTime ?? TimeSpan.Zero;
            param["hour"] = time.Hours;
            param["minute"] = time.Minutes;
            UpdateActionParam(dragItem, param);
        };

        Grid.SetColumn(timePicker, 1);
        AddResponsiveBehavior(grid, label, timePicker);
        grid.Children.Add(timePicker);
        panel.Children.Add(grid);
    }

    /// <summary>
    /// 系统通知 - title + message (TextBox)
    /// </summary>
    private void AddSystemNotificationOptions(StackPanel panel, DragItemViewModel dragItem)
    {
        var param = GetActionParam(dragItem);

        // 标题
        var grid1 = CreateSpecialTaskGrid(isFirstRow: true);
        var label1 = CreateLabelPanel(LangKeys.SpecialTask_NotificationTitle, null, null, useI18n: true);
        Grid.SetColumn(label1, 0);
        grid1.Children.Add(label1);

        var titleBox = new TextBox
        {
            Text = (string?)param["title"] ?? "MFAAvalonia",
            MinWidth = 120,
            Margin = new Thickness(0, 2, 0, 2),
            VerticalAlignment = VerticalAlignment.Center,
        };
        BindIdleEnabled(titleBox);
        titleBox.TextChanged += (_, _) =>
        {
            param["title"] = titleBox.Text ?? "";
            UpdateActionParam(dragItem, param);
        };
        Grid.SetColumn(titleBox, 1);
        AddResponsiveBehavior(grid1, label1, titleBox);
        grid1.Children.Add(titleBox);
        panel.Children.Add(grid1);

        // 内容
        var grid2 = CreateSpecialTaskGrid();
        var label2 = CreateLabelPanel(LangKeys.SpecialTask_NotificationContent, null, null, useI18n: true);
        Grid.SetColumn(label2, 0);
        grid2.Children.Add(label2);

        var messageBox = new TextBox
        {
            Text = (string?)param["message"] ?? "",
            MinWidth = 120,
            Margin = new Thickness(0, 2, 0, 2),
            VerticalAlignment = VerticalAlignment.Center,
            AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap,
            MaxHeight = 100,
        };
        BindIdleEnabled(messageBox);
        messageBox.TextChanged += (_, _) =>
        {
            param["message"] = messageBox.Text ?? "";
            UpdateActionParam(dragItem, param);
        };
        Grid.SetColumn(messageBox, 1);
        AddResponsiveBehavior(grid2, label2, messageBox);
        grid2.Children.Add(messageBox);
        panel.Children.Add(grid2);
    }

    /// <summary>
    /// 自定义程序 - program (TextBox+拖拽+文件选择), arguments (TextBox), wait_for_exit (ToggleSwitch)
    /// </summary>
    private void AddCustomProgramOptions(StackPanel panel, DragItemViewModel dragItem)
    {
        var param = GetActionParam(dragItem);

        // 程序路径
        var grid1 = CreateSpecialTaskGrid(isFirstRow: true);
        var label1 = CreateLabelPanel(LangKeys.SpecialTask_ProgramPath, null, null, useI18n: true);
        Grid.SetColumn(label1, 0);
        grid1.Children.Add(label1);

        var programBox = new TextBox
        {
            Text = (string?)param["program"] ?? "",
            Margin = new Thickness(0, 2, 0, 2),
            MinWidth = 120,
            VerticalAlignment = VerticalAlignment.Center,
        };
        BindIdleEnabled(programBox);

        // InnerRightContent: 文件选择按钮（参考 StartSettings 游戏路径样式）
        var browseBtn = new Button
        {
            BorderBrush = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            Height = 20,
            Width = 30,
            Padding = new Thickness(-4, 0, 0, 0),
            Content = new FluentIcons.Avalonia.Fluent.FluentIcon()
            {
                Icon = FluentIcons.Common.Icon.FolderArrowLeft,
                IconSize = FluentIcons.Common.IconSize.Size16,
            },
        };
        browseBtn.Click += async (_, _) =>
        {
            var topLevel = TopLevel.GetTopLevel(panel);
            if (topLevel?.StorageProvider == null) return;
            var result = await topLevel.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = LangKeys.SpecialTask_SelectProgram.ToLocalization(),
                AllowMultiple = false,
            });
            if (result.Count > 0)
            {
                programBox.Text = result[0].Path.LocalPath;
            }
        };
        programBox.InnerRightContent = browseBtn;

        // 支持拖拽
        DragDrop.SetAllowDrop(programBox, true);
        programBox.AddHandler(DragDrop.DropEvent, (_, e) =>
        {
#pragma warning disable CS0618
            if (e.DataTransfer.TryGetFiles() is { } files)
#pragma warning restore CS0618
            {
                var file = files.FirstOrDefault();
                if (file != null)
                {
                    programBox.Text = file.Path.LocalPath;
                }
            }
        });
        programBox.AddHandler(DragDrop.DragOverEvent, (_, e) =>
        {
            e.DragEffects = DragDropEffects.Copy;
        });

        programBox.TextChanged += (_, _) =>
        {
            param["program"] = programBox.Text ?? "";
            UpdateActionParam(dragItem, param);
        };

        Grid.SetColumn(programBox, 1);
        AddResponsiveBehavior(grid1, label1, programBox);
        grid1.Children.Add(programBox);
        panel.Children.Add(grid1);

        // 附加参数
        var grid2 = CreateSpecialTaskGrid();
        var label2 = CreateLabelPanel(LangKeys.SpecialTask_Arguments, null, null, useI18n: true);
        Grid.SetColumn(label2, 0);
        grid2.Children.Add(label2);

        var argsBox = new TextBox
        {
            Text = (string?)param["arguments"] ?? "",
            MinWidth = 120,
            Margin = new Thickness(0, 2, 0, 2),
            VerticalAlignment = VerticalAlignment.Center,
        };
        BindIdleEnabled(argsBox);
        argsBox.TextChanged += (_, _) =>
        {
            param["arguments"] = argsBox.Text ?? "";
            UpdateActionParam(dragItem, param);
        };
        Grid.SetColumn(argsBox, 1);
        AddResponsiveBehavior(grid2, label2, argsBox);
        grid2.Children.Add(argsBox);
        panel.Children.Add(grid2);

        // 等待退出
        var grid3 = new Grid
        {
            ColumnDefinitions =
            {
                new ColumnDefinition { Width = GridLength.Auto },
                new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) },
                new ColumnDefinition { Width = GridLength.Auto },
            },
            Margin = OptionRowMargin,
        };
        var label3 = CreateLabelPanel(LangKeys.SpecialTask_WaitForExit, null, null, useI18n: true);
        label3.Margin = new Thickness(0, 0, 5, 0);
        Grid.SetColumn(label3, 0);
        grid3.Children.Add(label3);

        var waitToggle = new ToggleSwitch
        {
            IsChecked = (bool?)param["wait_for_exit"] ?? false,
            Classes = { "Switch" },
            MaxHeight = 60,
            MaxWidth = 100,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center,
        };
        BindIdleEnabled(waitToggle);
        waitToggle.IsCheckedChanged += (_, _) =>
        {
            param["wait_for_exit"] = waitToggle.IsChecked == true;
            UpdateActionParam(dragItem, param);
        };
        Grid.SetColumn(waitToggle, 2);
        grid3.Children.Add(waitToggle);
        panel.Children.Add(grid3);
    }

    /// <summary>
    /// 结束进程 - kill_self_process (ToggleSwitch), process_name (TextBox)
    /// </summary>
    private void AddKillProcessOptions(StackPanel panel, DragItemViewModel dragItem)
    {
        var param = GetActionParam(dragItem);
        var processName = (string?)param["process_name"] ?? string.Empty;
        var killSelfProcess = (bool?)param["kill_self_process"] ?? string.IsNullOrWhiteSpace(processName);

        var wrapper = new StackPanel();
        var grid = CreateSpecialTaskGrid(isFirstRow: true);

        var labelPanel = CreateLabelPanel(LangKeys.SpecialTask_KillSelfProcess, null, LangKeys.SpecialTask_KillSelfProcessDesc, useI18n: true);
        Grid.SetColumn(labelPanel, 0);
        grid.Children.Add(labelPanel);

        var toggleSwitch = new ToggleSwitch
        {
            IsChecked = killSelfProcess,
            Classes = { "Switch" },
            MaxHeight = 60,
            MaxWidth = 100,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center,
        };
        BindIdleEnabled(toggleSwitch);
        Grid.SetColumn(toggleSwitch, 2);
        grid.Children.Add(toggleSwitch);
        wrapper.Children.Add(grid);

        var subOptionsContainer = new StackPanel();

        void UpdateSubOptions(bool isKillSelf)
        {
            subOptionsContainer.Children.Clear();
            if (isKillSelf)
                return;

            var processGrid = CreateSpecialTaskGrid();
            processGrid.Margin = new Thickness(0, 0, 0, 0);

            var processLabel = CreateLabelPanel(LangKeys.SpecialTask_ProcessName, null, null, useI18n: true);
            Grid.SetColumn(processLabel, 0);
            processGrid.Children.Add(processLabel);

            var textBox = new TextBox
            {
                Text = (string?)param["process_name"] ?? string.Empty,
                MinWidth = 120,
                Margin = new Thickness(0, 2, 0, 2),
                VerticalAlignment = VerticalAlignment.Center,
                PlaceholderText = LangKeys.SpecialTask_ProcessNamePlaceholder.ToLocalization(),
            };
            BindIdleEnabled(textBox);
            textBox.TextChanged += (_, _) =>
            {
                param["process_name"] = textBox.Text ?? string.Empty;
                UpdateActionParam(dragItem, param);
            };

            Grid.SetColumn(textBox, 1);
            AddResponsiveBehavior(processGrid, processLabel, textBox);
            processGrid.Children.Add(textBox);
            subOptionsContainer.Children.Add(processGrid);
        }

        toggleSwitch.IsCheckedChanged += (_, _) =>
        {
            var isKillSelf = toggleSwitch.IsChecked == true;
            param["kill_self_process"] = isKillSelf;
            UpdateActionParam(dragItem, param);
            UpdateSubOptions(isKillSelf);
        };

        UpdateSubOptions(killSelfProcess);

        wrapper.Children.Add(CreateNestedOptionsBorder(subOptionsContainer));
        panel.Children.Add(wrapper);
    }

    /// <summary>
    /// 电脑操作 - operation (ComboBox: shutdown/restart/sleep/hibernate)
    /// </summary>
    private void AddComputerOperationOptions(StackPanel panel, DragItemViewModel dragItem)
    {
        var param = GetActionParam(dragItem);
        var grid = CreateSpecialTaskGrid(isFirstRow: true);

        var label = CreateLabelPanel(LangKeys.SpecialTask_OperationType, null, null, useI18n: true);
        Grid.SetColumn(label, 0);
        grid.Children.Add(label);

        var operations = new List<string> { "shutdown", "restart", "sleep", "hibernate" };
        var displayNames = new List<string>
        {
            LangKeys.SpecialTask_Shutdown.ToLocalization(),
            LangKeys.SpecialTask_Restart.ToLocalization(),
            LangKeys.SpecialTask_Sleep.ToLocalization(),
            LangKeys.SpecialTask_Hibernate.ToLocalization(),
        };

        var comboBox = new ComboBox
        {
            MinWidth = 120,
            Margin = new Thickness(0, 2, 0, 2),
            ItemsSource = displayNames,
            SelectedIndex = Math.Max(0, operations.IndexOf((string?)param["operation"] ?? "shutdown")),
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        BindIdleEnabled(comboBox);
        comboBox.SelectionChanged += (_, _) =>
        {
            if (comboBox.SelectedIndex >= 0 && comboBox.SelectedIndex < operations.Count)
            {
                param["operation"] = operations[comboBox.SelectedIndex];
                UpdateActionParam(dragItem, param);
            }
        };

        Grid.SetColumn(comboBox, 1);
        AddResponsiveBehavior(grid, label, comboBox);
        grid.Children.Add(comboBox);
        panel.Children.Add(grid);
    }

    /// <summary>
    /// Webhook - url, method (GET/POST), body, content_type
    /// </summary>
    private void AddWebhookOptions(StackPanel panel, DragItemViewModel dragItem)
    {
        var param = GetActionParam(dragItem);

        // URL
        var grid1 = CreateSpecialTaskGrid(isFirstRow: true);
        var label1 = CreateLabelPanel("URL", null, null);
        Grid.SetColumn(label1, 0);
        grid1.Children.Add(label1);

        var urlBox = new TextBox
        {
            Text = (string?)param["url"] ?? "",
            MinWidth = 120,
            Margin = new Thickness(0, 2, 0, 2),
            VerticalAlignment = VerticalAlignment.Center,
            PlaceholderText = "https://example.com/webhook",
        };
        BindIdleEnabled(urlBox);
        urlBox.TextChanged += (_, _) =>
        {
            param["url"] = urlBox.Text ?? "";
            UpdateActionParam(dragItem, param);
        };
        Grid.SetColumn(urlBox, 1);
        AddResponsiveBehavior(grid1, label1, urlBox);
        grid1.Children.Add(urlBox);
        panel.Children.Add(grid1);

        // Method
        var grid2 = CreateSpecialTaskGrid();
        var label2 = CreateLabelPanel(LangKeys.SpecialTask_RequestMethod, null, null, useI18n: true);
        Grid.SetColumn(label2, 0);
        grid2.Children.Add(label2);

        var methods = new List<string> { "GET", "POST" };
        var methodCombo = new ComboBox
        {
            MinWidth = 120,
            Margin = new Thickness(0, 2, 0, 2),
            ItemsSource = methods,
            SelectedIndex = Math.Max(0, methods.IndexOf((string?)param["method"] ?? "GET")),
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        BindIdleEnabled(methodCombo);
        methodCombo.SelectionChanged += (_, _) =>
        {
            if (methodCombo.SelectedIndex >= 0)
            {
                param["method"] = methods[methodCombo.SelectedIndex];
                UpdateActionParam(dragItem, param);
            }
        };
        Grid.SetColumn(methodCombo, 1);
        AddResponsiveBehavior(grid2, label2, methodCombo);
        grid2.Children.Add(methodCombo);
        panel.Children.Add(grid2);

        // Body
        var grid3 = CreateSpecialTaskGrid();
        var label3 = CreateLabelPanel(LangKeys.SpecialTask_RequestBody, null, null, useI18n: true);
        Grid.SetColumn(label3, 0);
        grid3.Children.Add(label3);

        var bodyBox = new TextBox
        {
            Text = (string?)param["body"] ?? "",
            MinWidth = 120,
            Margin = new Thickness(0, 2, 0, 2),
            VerticalAlignment = VerticalAlignment.Center,
            AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap,
            MaxHeight = 100,
        };
        BindIdleEnabled(bodyBox);
        bodyBox.TextChanged += (_, _) =>
        {
            param["body"] = bodyBox.Text ?? "";
            UpdateActionParam(dragItem, param);
        };
        Grid.SetColumn(bodyBox, 1);
        AddResponsiveBehavior(grid3, label3, bodyBox);
        grid3.Children.Add(bodyBox);
        panel.Children.Add(grid3);

        // Content-Type
        var grid4 = CreateSpecialTaskGrid();
        var label4 = CreateLabelPanel("Content-Type", null, null);
        Grid.SetColumn(label4, 0);
        grid4.Children.Add(label4);

        var ctBox = new TextBox
        {
            Text = (string?)param["content_type"] ?? "application/json",
            MinWidth = 120,
            Margin = new Thickness(0, 2, 0, 2),
            VerticalAlignment = VerticalAlignment.Center,
        };
        BindIdleEnabled(ctBox);
        ctBox.TextChanged += (_, _) =>
        {
            param["content_type"] = ctBox.Text ?? "";
            UpdateActionParam(dragItem, param);
        };
        Grid.SetColumn(ctBox, 1);
        AddResponsiveBehavior(grid4, label4, ctBox);
        grid4.Children.Add(ctBox);
        panel.Children.Add(grid4);
    }

    #endregion
}






