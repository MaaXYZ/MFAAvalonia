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

public partial class TaskOptionGenerator(TaskQueueViewModel viewModel, Action saveConfigurationAction)
{
    private const double RowInset = 12;
    private const double RowGap = 6;
    private const double RowHeight = 36;
    private static readonly Thickness OptionRowMargin = new(RowInset, RowGap);
    private static readonly Thickness NestedOptionMargin = new(12, 2, 0, 6);
    private static readonly Thickness NestedOptionPadding = new(2, 4, 0, 4);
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
                IncrementalOptionPanel.AddRow(panel, () => AddOption(panel, option));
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
                IncrementalOptionPanel.AddRow(panel, () => AddOption(panel, option));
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

            IncrementalOptionPanel.AddRow(panel, () => AddOption(panel, selectOption));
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

    private static Border CreateOptionSurface(Control content) => new()
    {
        Child = content,
        CornerRadius = new CornerRadius(12),
        Padding = new Thickness(0, 3),
        Classes = { "OptionSurface" }
    };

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

        // Multi-field inputs already group their editors under a separate heading.
        var item = control.Classes.Contains("OptionGroup") ? control : CreateOptionSurface(control);
        item.Margin = new Thickness(0, 4);
        panel.Children.Add(item);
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

    private void AddAdvancedOption(Panel panel, MaaInterface.MaaInterfaceSelectAdvanced option)
    {
        if (MaaProcessor.Interface?.Advanced?.TryGetValue(option.Name, out var interfaceOption) != true) return;

        // Iterate fields
        for (int i = 0; interfaceOption.Field != null && i < interfaceOption.Field.Count; i++)
        {
            var index = i;
            IncrementalOptionPanel.AddRow(panel, () => AddAdvancedField(index));
        }

        void AddAdvancedField(int i)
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
            CornerRadius = new CornerRadius(0, 8, 8, 0),
            Margin = NestedOptionMargin,
            Padding = NestedOptionPadding,
            Child = content
        };
        border.Bind(Border.BorderBrushProperty, new DynamicResourceExtension("SukiPrimaryColor25"));
        border.Classes.Add("OptionBranch");
        border.Bind(Visual.IsVisibleProperty, new Binding("Children.Count")
        {
            Source = content,
            Converter = new FuncValueConverter<int, bool>(count => count > 0)
        });
        return border;
    }

    private Grid CreateLabelPanel(string displayName, string? name, string? description, List<string>? document = null, bool isResourceBinding = false, bool useI18n = false, bool isHeader = false)
    {
        var label = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto,Auto"),
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Left
        };
        var textBlock = CreateOptionTitle();
        if (isHeader)
        {
            textBlock.FontSize = 16;
            textBlock.FontWeight = FontWeight.SemiBold;
        }
        Grid.SetColumn(textBlock, 1);
        if (useI18n)
            textBlock.Bind(TextBlock.TextProperty, LanguageHelper.CreateI18nBinding(displayName));
        else if (isResourceBinding)
            textBlock.Bind(TextBlock.TextProperty, new ResourceBinding(displayName));
        else
            textBlock.Bind(TextBlock.TextProperty, new ResourceBindingWithFallback(displayName, name));

        label.Children.Add(textBlock);

        var tooltipText = GetTooltipText(description, document);
        if (!string.IsNullOrWhiteSpace(tooltipText))
        {
            label.RowDefinitions = new RowDefinitions("Auto,Auto");
            label.HorizontalAlignment = HorizontalAlignment.Stretch;
            var details = new OptionDescription();
            details.Bind(OptionDescription.DescriptionProperty, new ResourceBinding(tooltipText));
            Grid.SetRow(details, 1);
            Grid.SetColumn(details, 1);
            Grid.SetColumnSpan(details, 3);
            label.Children.Add(details);
            Grid.SetColumn(details.Help, 2);
            label.Children.Add(details.Help);
        }

        return label;
    }

    private static TextBlock CreateOptionTitle()
    {
        var title = new TextBlock
        {
            FontSize = 14,
            FontWeight = FontWeight.Normal,
            LineHeight = 20,
            TextWrapping = TextWrapping.Wrap,
            VerticalAlignment = VerticalAlignment.Center
        };
        title.Bind(TextBlock.ForegroundProperty, new DynamicResourceExtension("SukiText"));
        return title;
    }

    private static TextBlock CreateLabelText(string key)
    {
        var title = CreateOptionTitle();
        title.Bind(TextBlock.TextProperty, LanguageHelper.CreateI18nBinding(key));
        return title;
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

    private Grid CreateOptionHeader(MaaInterface.MaaInterfaceOption interfaceOption)
    {
        var header = CreateLabelPanel(interfaceOption.DisplayName, interfaceOption.Name,
            interfaceOption.Description, interfaceOption.Document, isHeader: true);
        header.Margin = new Thickness(RowInset, RowGap, RowInset, 0);
        header.MinHeight = RowHeight;
        header.HorizontalAlignment = HorizontalAlignment.Stretch;
        header.Children.Insert(0, CreateIcon(interfaceOption));
        return header;
    }

    private void BindIdleEnabled(Control control)
    {
        control.Bind(Control.IsEnabledProperty, new Binding("Idle") { Source = Instances.RootViewModel });
    }

    // Keep the editor and its bindings alive across width changes. Grid bounds
    // already exclude margins; reserve space for the editor including reset.
    private static void AddResponsiveBehavior(Grid grid, Control label, Control input)
    {
        var lastColumn = grid.ColumnDefinitions.Count - 1;
        var compact = lastColumn == 2 || input is ToggleSwitch;
        var threshold = compact ? 280 : Math.Max(336, input.MinWidth * 11 / 6 + 12);
        grid.MinHeight = RowHeight;
        input.VerticalAlignment = VerticalAlignment.Center;
        input.MinHeight = Math.Max(input.MinHeight, RowHeight);
        grid.ColumnSpacing = compact ? 6 : 12;
        // Keep the editor centered on the title, independent of description height.
        // Group headers have no editor and keep their own inline description.
        var title = label as Grid;
        var details = title?.Children.OfType<OptionDescription>().SingleOrDefault();
        if (details != null)
        {
            title!.Children.Remove(details);
            title.RowDefinitions.Clear();
            Grid.SetColumn(details, 0);
            Grid.SetColumnSpan(details, lastColumn + 1);
            Grid.SetRow(details, 1);
            grid.RowDefinitions = new RowDefinitions("Auto,Auto");
            grid.Children.Add(details);
        }
        else grid.RowSpacing = RowGap;

        grid.SizeChanged += (_, e) =>
        {
            var stacked = e.NewSize.Width < threshold;
            if (stacked == (Grid.GetRow(input) == 1)) return;
            if (details != null)
            {
                grid.RowDefinitions = new RowDefinitions(stacked ? "Auto,Auto,Auto" : "Auto,Auto");
                Grid.SetRow(details, stacked ? 2 : 1);
                input.Margin = stacked ? new Thickness(0, RowGap, 0, 0) : default;
            }
            else if (stacked)
                grid.RowDefinitions = new RowDefinitions("Auto,Auto");
            else
                grid.RowDefinitions.Clear();
            Grid.SetColumnSpan(label, stacked ? lastColumn + 1 : 1);
            Grid.SetColumnSpan(input, stacked ? lastColumn + 1 : 1);
            Grid.SetColumn(input, stacked ? 0 : lastColumn);
            Grid.SetRow(input, stacked ? 1 : 0);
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

}
