using System;
using System.ComponentModel;
using System.Globalization;
using System.Threading.Tasks;
using System.Linq;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Chrome;
using Avalonia.Input;
using Avalonia.Controls.Primitives;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using SukiUI;
using SukiUI.Controls;
using SukiUI.Dialogs;
using SukiUI.Enums;
using SukiUI.Extensions;
using SukiUI.Models;
using SukiUI.MessageBox;
using SukiUI.Controls.Touch;
using SukiUI.Controls.Touch.MobileNumberPicker;
using SukiUI.Theme;
using SukiUI.Toasts;
using Xunit;

namespace MFAAvalonia.Background.Tests;

[CollectionDefinition(nameof(SukiCompatibilityTests), DisableParallelization = true)]
public sealed class SukiCompatibilityCollection;

[Collection(nameof(SukiCompatibilityTests))]
public class SukiCompatibilityTests
{
    [AvaloniaFact]
    public void WindowHasOneCaptionEvenWhenAvaloniaDrawsOuterDecorations() => WithSuki((_, window) =>
    {
        window.WindowChromeMode = SukiWindow.WindowChromeStyle.Windows;
        window.Title = "System title";
        window.ShowTitle = false;
        var update = new Button { Content = "Update" };
        var pin = new ToggleButton();
        window.NonClientAreaContent = update;
        window.NonClientAreaContentIsHitTestVisible = true;
        window.RightWindowTitleBarControls.Add(pin);
        window.Show();
        window.UpdateLayout();

        // Avalonia draws its own title and buttons alongside Window, not below it.
        var root = window.GetVisualAncestors().LastOrDefault() ?? window;
        var controls = root.GetVisualDescendants().OfType<Control>().ToList();
        Assert.NotNull(window.WindowDecorationsTheme);
        foreach (var name in new[] { "PART_CloseButton", "PART_MinimizeButton", "PART_MaximizeButton" })
            Assert.Single(controls, c => c.Name == name && c.IsEffectivelyVisible);
        Assert.DoesNotContain(controls.OfType<TextBlock>(), t => t.Text == window.Title && t.IsEffectivelyVisible);
        Assert.True(update.IsEffectivelyVisible && pin.IsEffectivelyVisible);
        Assert.Same(window, TopLevel.GetTopLevel(update));
        Assert.Same(window, TopLevel.GetTopLevel(pin));
        Assert.Contains(update.GetVisualAncestors(), v => WindowDecorationProperties.GetElementRole(v) == WindowDecorationsElementRole.User);
        window.ShowTitle = true;
        Assert.Single(controls.OfType<TextBlock>(), t => t.Text == window.Title && t.IsEffectivelyVisible);
        window.CanMaximize = false;
        window.CanMinimize = false;
        Assert.DoesNotContain(controls, c => c.IsEffectivelyVisible && c.Name is "PART_MaximizeButton" or "PART_MinimizeButton");
    });

    [AvaloniaFact]
    public void MainHostScalesBackgroundContentAndOverlayTogether() => WithSuki((_, window) =>
    {
        var background = new Border();
        var content = new Border();
        var overlay = new Border();
        window.BackgroundContent = background;
        window.Content = content;
        window.Hosts.Add(overlay);
        window.RenderScaleX = 1.25;
        window.RenderScaleY = 1.5;
        window.Show();
        window.UpdateLayout();
        foreach (var layer in new[] { background, content, overlay })
        {
            var transform = layer.TransformToVisual(window)!.Value;
            Assert.Equal(1.25, transform.M11, 3);
            Assert.Equal(1.5, transform.M22, 3);
        }
        var presenter = background.GetVisualParent() as Control;
        Assert.Equal("PART_BackgroundContent", presenter?.Name);
        Assert.False(presenter!.IsHitTestVisible);
        window.RenderScaleX = double.NaN;
        Assert.Equal(1, window.RenderScaleX);
    });

    [AvaloniaFact]
    public void WindowRestoresTitleBarAfterFullScreenAndSupportsHiddenNotifications() => WithSuki((_, window) =>
    {
        window.TitleBarAnimationEnabled = false;
        window.TitleBarVisibilityOnFullScreen = SukiWindow.TitleBarVisibilityMode.Hidden;
        window.Show();
        var title = window.GetVisualDescendants().OfType<LayoutTransformControl>().Single(c => c.Name == "PART_TitleBar");
        window.WindowState = WindowState.FullScreen;
        Assert.False(title.IsVisible);
        window.WindowState = WindowState.Normal;
        Assert.True(title.IsVisible);
        window.IsTitleBarVisible = false;
        window.WindowState = WindowState.FullScreen;
        window.WindowState = WindowState.Normal;
        Assert.False(title.IsVisible);
    });

    [AvaloniaFact]
    public void SwitchingChromePreservesCustomActionsAndCaptionButtons() => WithSuki((_, window) =>
    {
        var pin = new ToggleButton();
        window.RightWindowTitleBarControls.Add(pin);
        window.Show();
        Button ButtonPart(string name) => window.GetVisualDescendants().OfType<Button>().Single(b => b.Name == name);
        window.WindowChromeMode = SukiWindow.WindowChromeStyle.MacOS;
        window.UpdateLayout();
        Assert.Same(window, TopLevel.GetTopLevel(pin));
        Assert.False(ButtonPart("PART_MaximizeButton").IsVisible);
        Assert.Contains("MacOSClose", ButtonPart("PART_CloseButton").Classes);
        Assert.True(ButtonPart("PART_FullScreenButton").IsVisible);
        Assert.Equal(0, ((PathIcon)ButtonPart("PART_CloseButton").Content!).Opacity);
        window.WindowChromeMode = SukiWindow.WindowChromeStyle.Windows;
        window.UpdateLayout();
        Assert.Same(window, TopLevel.GetTopLevel(pin));
        Assert.True(ButtonPart("PART_MaximizeButton").IsVisible);
        Assert.Equal(1, ((PathIcon)ButtonPart("PART_CloseButton").Content!).Opacity);
        Assert.False(ButtonPart("PART_FullScreenButton").IsVisible);
    });

    [AvaloniaFact]
    public void SukiThemeKeepsCustomColorsAndMfaLocalesAcrossDensityChanges() => WithSuki((theme, window) =>
    {
        var custom = new SukiColorTheme("MFA", Colors.Coral, Colors.Teal);
        theme.AddColorTheme(custom);
        theme.ChangeColorTheme(custom);
        theme.ChangeBaseTheme(ThemeVariant.Dark);
        var button = new Button { Content = "Test" };
        var card = new GlassCard { Content = button, Classes = { "LiquidBorder" } };
        window.Content = card;
        window.Show();
        var border = card.GetVisualDescendants().OfType<GlassCardBorder>().Single();
        Assert.True(border.UseDarkBorder);
        theme.ChangeBaseTheme(ThemeVariant.Light);
        Assert.False(border.UseDarkBorder);
        Assert.Equal(new Thickness(20, 4), button.Padding);
        theme.ChangeCompactness(SukiCompactness.SuperCompact);
        Assert.NotEqual(new Thickness(20, 4), button.Padding);
        theme.ChangeCompactness(SukiCompactness.Normal);
        Assert.Equal(new Thickness(20, 4), button.Padding);
        Assert.Same(custom, theme.ActiveColorTheme);
        Assert.Equal(Colors.Coral, Application.Current!.Resources["SukiPrimaryColor"]);
        foreach (var name in new[] { "zh-CN", "zh-Hant", "ko-KR", "ja-JP", "en-US" })
        {
            theme.Locale = CultureInfo.GetCultureInfo(name);
            Assert.Equal(name, theme.Locale.Name);
            Assert.IsType<string>(theme.Resources["STRING_IMAGE_VIEWER"]);
            Assert.IsType<string>(theme.Resources["STRING_BUTTON_RESET_TO"]);
        }
        theme.ChangeColorTheme(SukiColor.Blue);
        theme.RemoveColorTheme(custom);
        Assert.DoesNotContain(custom, theme.ColorThemes);
        Assert.Same(SukiTheme.DefaultColorThemes[SukiColor.Blue], theme.ActiveColorTheme);
    });

    [AvaloniaFact]
    public void TextBoxUsesAvalonia12PlaceholderAndCaretBindings() => WithSuki((_, window) =>
    {
        var input = new TextBox
        {
            PlaceholderText = "Task name", PlaceholderForeground = Brushes.Coral, CaretBrush = Brushes.Teal
        };
        window.Content = input;
        window.Show();
        window.UpdateLayout();
        var parts = input.GetVisualDescendants().OfType<TextBlock>().ToArray();
        var inline = parts.Single(t => t.Name == "PART_Placeholder");
        var floating = parts.Single(t => t.Name == "PART_FloatingPlaceholder");
        Assert.Equal("Task name", inline.Text);
        Assert.Same(Brushes.Coral, inline.Foreground);
        Assert.True(inline.IsVisible);
        Assert.False(floating.IsVisible);
        var presenter = input.GetVisualDescendants().OfType<Avalonia.Controls.Presenters.TextPresenter>().Single();
        Assert.Same(Brushes.Teal, presenter.CaretBrush);
        input.Text = "Task";
        Assert.False(inline.IsVisible);
        input.UseFloatingPlaceholder = true;
        input.PlaceholderText = "Rename";
        Assert.True(floating.IsVisible);
        Assert.Equal("Rename", floating.Text);
        input.PlaceholderText = null;
        Assert.False(floating.IsVisible);
    });

    [AvaloniaFact]
    public void CompositeInputsForwardPlaceholderChangesAndKeepLegacyAliases() => WithSuki((_, window) =>
    {
        var password = new PasswordBox { Watermark = "Optional" };
        var number = new NumericUpDown { PlaceholderText = "Delay" };
        NumericUpDownExtensions.SetUseFloatingWatermark(number, true);
        var suggest = new AutoCompleteBox
        {
            PlaceholderText = "Search", PlaceholderForeground = Brushes.Coral, MaxLength = 20, InnerLeftContent = "#"
        };
        window.Content = new StackPanel { Children = { password, number, suggest } };
        window.Show();
        window.UpdateLayout();
        static TextBox Editor(Control control) => control.GetVisualDescendants().OfType<TextBox>()
            .Single(t => t.Name == "PART_TextBox");

        var passwordEditor = Editor(password);
        Assert.Equal("Optional", passwordEditor.PlaceholderText);
        password.PlaceholderText = "Token";
        Assert.Equal("Token", password.Watermark);
        Assert.Equal("Token", passwordEditor.PlaceholderText);
        password.SetValue(PasswordBox.WatermarkProperty, "New token");
        Assert.Equal("New token", passwordEditor.PlaceholderText);
        var numberEditor = Editor(number);
        Assert.Equal("Delay", numberEditor.PlaceholderText);
        Assert.True(numberEditor.UseFloatingPlaceholder);
        NumericUpDownExtensions.SetUseFloatingPlaceholder(number, false);
        Assert.False(numberEditor.UseFloatingPlaceholder);
        var searchEditor = Editor(suggest);
        Assert.Equal("Search", searchEditor.PlaceholderText);
        Assert.Same(Brushes.Coral, searchEditor.PlaceholderForeground);
        Assert.Equal(20, searchEditor.MaxLength);
        Assert.Equal("#", searchEditor.InnerLeftContent);
    });

    [AvaloniaFact]
    public void SukiTemplatesSupportResetAndSearchInTheSameWindow() => WithSuki((_, window) =>
    {
        var input = new TextBox { Text = "changed" };
        TextBoxExtensions.SetResetText(input, "original");
        TextBoxExtensions.SetUnit(input, "ms");
        var number = new NumericUpDown { Value = 12 };
        NumericUpDownExtensions.SetPrefix(number, "N:");
        NumericUpDownExtensions.SetResetText(number, "5");
        var combo = new ComboBox { ItemsSource = new[] { "Alpha", "Beta" } };
        ComboBoxExtensions.SetCanSearch(combo, true);
        ComboBoxExtensions.SetSearchWatermark(combo, "Filter tasks");
        var steps = new VerticalStepper { Steps = new[] { new VerticalStepItem("One"), new VerticalStepItem("Two") } };
        window.Content = new StackPanel { Children = { input, combo, number, new CheckBox(), new ToggleSwitch(), steps } };
        window.Show();
        window.UpdateLayout();
        var reset = Assert.Single(input.GetVisualDescendants().OfType<TextResetButton>());
        reset.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "PART_Button")
            .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.Equal("original", input.Text);
        var editor = number.GetVisualDescendants().OfType<TextBox>().Single(t => t.Name == "PART_TextBox");
        Assert.Equal("N:", TextBoxExtensions.GetPrefix(editor));
        var numberReset = number.GetVisualDescendants().OfType<TextResetButton>().Single(b => b.IsVisible);
        numberReset.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "PART_Button")
            .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.Equal("5", number.Text);
        Assert.NotEmpty(steps.GetVisualDescendants().OfType<VerticalStepperItem>());
        combo.IsDropDownOpen = true;
        Dispatcher.UIThread.RunJobs();
        var popup = combo.GetVisualDescendants().OfType<Popup>().Single(p => p.Name == "PART_SukiPopup");
        var search = popup.Child!.GetVisualDescendants().OfType<TextBox>().Single(t => t.Name == "PART_SearchBox");
        Assert.Equal("Filter tasks", search.PlaceholderText);
        search.Text = "Beta";
        Dispatcher.UIThread.RunJobs();
        Assert.False(combo.ContainerFromIndex(0)!.IsVisible);
        Assert.True(combo.ContainerFromIndex(1)!.IsVisible);
        combo.IsDropDownOpen = false;
        ComboBoxExtensions.SetCanSearch(combo, false);
    });

    [AvaloniaFact]
    public void MotionComboSearchSelectsOffscreenItemsAndResetsOnReopen() => WithSuki((_, window) =>
    {
        var items = Enumerable.Range(0, 75).Select(i => new { LabelText = $"Task {i}" }).ToArray();
        var combo = new ComboBox
        {
            Width = 200, ItemsSource = items, SelectedIndex = 0, MaxDropDownHeight = 210, Classes = { "LimitWidth" }
        };
        ComboBoxExtensions.SetDisableNavigationOnLostFocus(combo, true);
        ComboBoxExtensions.SetSearchMemberPath(combo, "LabelText");
        ComboBoxExtensions.SetCanSearch(combo, true);
        window.Content = new StackPanel { Children = { combo } };
        window.Show();
        window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();
        static Point Center(Control target, Window owner) =>
            target.TranslatePoint(new Point(target.Bounds.Width / 2, target.Bounds.Height / 2), owner)!.Value;
        void Click(Control target)
        {
            var point = Center(target, window);
            window.MouseDown(point, MouseButton.Left);
            window.MouseUp(point, MouseButton.Left);
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
        }

        Assert.True(combo.Focus());
        window.MouseWheel(Center(combo, window), new Vector(0, -1), RawInputModifiers.None);
        window.KeyPressQwerty(PhysicalKey.ArrowDown, RawInputModifiers.None);
        window.KeyReleaseQwerty(PhysicalKey.ArrowDown, RawInputModifiers.None);
        Assert.Equal(0, combo.SelectedIndex);
        Click(combo);
        var popup = combo.GetVisualDescendants().OfType<Popup>().Single(p => p.Name == "PART_SukiPopup");
        Assert.True(popup.IsOpen);
        Assert.Equal(240, popup.MinWidth);
        Assert.Equal(240, popup.MaxWidth);
        var scroll = popup.Child!.GetVisualDescendants().OfType<ScrollViewer>().Single(v => v.TemplatedParent == combo);
        Assert.True(scroll.Viewport.Height > 0 && scroll.Extent.Height > scroll.Viewport.Height);
        var search = popup.Child!.GetVisualDescendants().OfType<TextBox>().Single(t => t.Name == "PART_SearchBox");
        Assert.True(search.IsFocused);
        window.KeyTextInput("tAsK 74");
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
        Assert.Equal("tAsK 74", search.Text);
        Assert.False(combo.ContainerFromIndex(0)!.IsVisible);
        var result = Assert.IsType<ComboBoxItem>(combo.ContainerFromIndex(74));
        Assert.True(result.IsVisible);
        WaitForMotion(() => result.Opacity > 0.95 && result.Bounds.Height > 0);
        Click(result);
        Assert.Equal(74, combo.SelectedIndex);
        Assert.False(combo.IsDropDownOpen);
        WaitForMotion(() => !popup.IsOpen);
        Click(combo);
        Assert.True(popup.IsOpen);
        Assert.True(search.IsFocused);
        Assert.True(string.IsNullOrEmpty(search.Text));
        Assert.True(combo.ContainerFromIndex(0)!.IsVisible);
        Assert.True(result.GetVisualDescendants().OfType<Border>().Single(b => b.Name == "CheckSelected").IsVisible);
        window.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
        window.KeyReleaseQwerty(PhysicalKey.Escape, RawInputModifiers.None);
        Assert.False(combo.IsDropDownOpen);
        Assert.Equal(74, combo.SelectedIndex);
    });

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void OverlayDropDownsFollowScaleExactlyOnce(bool scaleContent) => WithSuki((_, window) =>
    {
        var items = new[] { "Alpha", "Beta" };
        var combo = new ComboBox { Width = 200, ItemsSource = items };
        var suggest = new AutoCompleteBox { Width = 200, ItemsSource = items, MinimumPopulateDelay = TimeSpan.Zero };
        var content = new StackPanel { Children = { combo, suggest } };
        // MFA applies FontService.ScaleTransform inside the window instead of scaling SukiMainHost.
        if (scaleContent)
            window.Content = new LayoutTransformControl { LayoutTransform = new ScaleTransform(1.25, 1.25), Child = content };
        else
        {
            window.RenderScaleX = window.RenderScaleY = 1.25;
            window.Content = content;
        }
        window.Show();
        window.UpdateLayout();

        void CheckScale(Control owner, string part)
        {
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            var popup = owner.GetVisualDescendants().OfType<Popup>().Single(p => p.Name == part);
            Assert.True(popup.IsOpen);
            Assert.Equal(1.25, owner.TransformToVisual(window)!.Value.M11, 3);
            // The overlay lives outside the scaled SukiMainHost. Wait for the opening spring to settle.
            WaitForMotion(() => popup.Child!.TransformToVisual(window) is { } transform &&
                Math.Abs(transform.M11 - 1.25) < 0.001 && Math.Abs(transform.M22 - 1.25) < 0.001);
        }

        combo.IsDropDownOpen = true;
        CheckScale(combo, "PART_SukiPopup");
        var outside = new Point(20, 450);
        window.MouseDown(outside, MouseButton.Left);
        window.MouseUp(outside, MouseButton.Left);
        Assert.False(combo.IsDropDownOpen);
        var editor = suggest.GetVisualDescendants().OfType<TextBox>().Single(t => t.Name == "PART_TextBox");
        Assert.True(editor.Focus());
        window.KeyTextInput("Al");
        CheckScale(suggest, "PART_Popup");
    });

    [AvaloniaFact]
    public void EditableComboAndAutoCompleteUseTheirNativeEditors() => WithSuki((_, window) =>
    {
        var combo = new ComboBox { IsEditable = true, PlaceholderText = "Enter task" };
        var suggest = new AutoCompleteBox
        {
            ItemsSource = new[] { "Alpha", "Beta" }, MinimumPrefixLength = 1, MinimumPopulateDelay = TimeSpan.Zero
        };
        window.Content = new StackPanel { Children = { combo, suggest } };
        window.Show();
        window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();
        var editor = combo.GetVisualDescendants().OfType<TextBox>().Single(t => t.Name == "PART_EditableTextBox");
        Assert.True(editor.IsVisible);
        Assert.Equal("Enter task", editor.PlaceholderText);
        Assert.True(editor.Focus());
        window.KeyTextInput("Custom");
        Dispatcher.UIThread.RunJobs();
        Assert.Equal("Custom", combo.Text);
        var input = suggest.GetVisualDescendants().OfType<TextBox>().Single(t => t.Name == "PART_TextBox");
        Assert.True(TextBoxExtensions.GetAddDeleteButton(input));
        Assert.True(input.Focus());
        window.KeyTextInput("Al");
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
        var popup = suggest.GetVisualDescendants().OfType<Popup>().Single(p => p.Name == "PART_Popup");
        Assert.True(popup.IsOpen);
        var list = popup.Child!.GetVisualDescendants().OfType<ListBox>().Single();
        Assert.Equal("Alpha", Assert.Single(list.Items));
        Assert.Contains(popup.Child!.GetVisualDescendants().OfType<GlassCard>(), card => card.BlurBackground);
    });

    [AvaloniaFact]
    public void SukiDialogDoesNotInterceptInputAfterDismissal() => WithSuki((_, window) =>
    {
        var manager = new SukiDialogManager();
        var host = new SukiDialogHost { Manager = manager };
        window.Hosts.Add(host);
        window.Show();
        window.UpdateLayout();
        var root = host.GetVisualDescendants().OfType<Panel>().Single(p => p.Name == "PART_Root");
        Assert.False(root.IsHitTestVisible);
        var dialog = new SukiDialog { Content = "Test" };
        Assert.Equal(SukiDialogBackgroundStyle.Flat, dialog.BackgroundStyle);
        Assert.True(manager.TryShowDialog(dialog));
        Dispatcher.UIThread.RunJobs();
        Assert.True(root.IsHitTestVisible);
        var flat = dialog.GetVisualDescendants().OfType<Border>().Single(b => b.Name == "PART_FlatBackground");
        var glass = dialog.GetVisualDescendants().OfType<GlassCard>().Single(c => c.Name == "PART_DialogGlass");
        Assert.True(flat.IsVisible);
        Assert.False(glass.IsVisible);
        dialog.BackgroundStyle = SukiDialogBackgroundStyle.Blur;
        Assert.False(flat.IsVisible);
        Assert.True(glass.IsVisible);
        Assert.True(manager.TryDismissDialog(dialog));
        Assert.False(root.IsHitTestVisible);
        Assert.True(manager.TryShowDialog(dialog));
        Assert.True(root.IsHitTestVisible);
        manager.DismissDialog();
        Assert.False(root.IsHitTestVisible);
    });

    [AvaloniaFact]
    public void AnimatedTemplatesAreOptIn() => WithSuki((_, window) =>
    {
        var animated = new CheckBox { Classes = { "Animated" }, IsChecked = true };
        var ordinary = new CheckBox { IsChecked = true };
        var tabs = new TabControl { Classes = { "Animated" } };
        tabs.Items.Add(new TabItem { Header = "One" });
        tabs.Items.Add(new TabItem { Header = "Two" });
        window.Content = new StackPanel { Children = { animated, ordinary, tabs } };
        window.Show();
        window.UpdateLayout();
        Assert.Single(animated.GetVisualDescendants().OfType<CheckStroke>());
        Assert.Empty(ordinary.GetVisualDescendants().OfType<CheckStroke>());
        Assert.Contains(tabs.GetVisualDescendants(), v => v is Panel { Name: "PART_Indicator" });
        Assert.Contains(tabs.GetVisualDescendants(), v => v is Border { Name: "PART_IndicatorAnchor" });
        tabs.SelectedIndex = 1;
        Dispatcher.UIThread.RunJobs();
    });

    private sealed class OptionsModel : SukiUI.Helpers.SukiObservableObject
    {
        public string Unlisted { get; set; } = "hidden";
        public string[] Modes { get; } = ["A", "B"];

        [Category("Settings"), PropertyGridOptions(nameof(Modes))]
        public string Mode { get; set; } = "A";

        [Category("Settings"), PropertyGridIgnore]
        public string Ignored { get; set; } = "ignored";
    }

    [AvaloniaFact]
    public void PropertyGridFiltersUncategorizedPropertiesButResolvesOptionSources()
    {
        var model = new OptionsModel();
        using var instance = new InstanceViewModel(model);
        var category = Assert.Single(instance.Categories);
        var editor = Assert.IsType<ComboViewModel>(Assert.Single(category.Properties));
        Assert.Same(model.Modes, editor.Items);
        Assert.NotNull(new PropertyGridTemplateSelector().Build(editor));
    }

    [AvaloniaFact]
    public async Task MessageBoxUsesTheSuppliedOwnerAndReturnsTheSelectedPreset()
    {
        var owner = new SukiWindow { BackgroundForceSoftwareRendering = true };
        owner.Show();
        try
        {
            var host = new SukiMessageBoxHost { Content = "Test", ActionButtonsPreset = SukiMessageBoxButtons.YesNo };
            var result = SukiMessageBox.ShowDialogResult(owner, host);
            var yes = host.ActionButtonsSource![0];
            var tag = Assert.IsType<SukiMessageBoxButtonTag>(yes.Tag);
            Assert.Same(owner, tag.Owner!.Owner);
            yes.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal(SukiMessageBoxResult.Yes, await result.WaitAsync(TimeSpan.FromSeconds(5)));
        }
        finally
        {
            owner.Close();
        }
    }

    [AvaloniaFact]
    public void TouchControlsKeepTheirVisualTreeWhenContentIsSet() => WithSuki((_, window) =>
    {
        var picker = new MobileNumberPicker { DisplayContent = "Value", Minimum = 1, Maximum = 5, Value = 3 };
        var stack = new TouchNavigationStack { Title = "Test", InitialContent = picker };
        window.Content = stack;
        window.Show();
        window.UpdateLayout();
        Assert.NotNull(stack.FindControl<DockPanel>("DP"));
        Assert.Same(picker, stack.InitialContent);
        Assert.Equal("Value", picker.DisplayContent);
    });

    [AvaloniaTheory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(false, true)]
    public void SideMenuClicksNavigateBetweenMainPagesAndFooter(bool expanded, bool touch) => WithSuki((_, window) =>
    {
        var menu = new SukiSideMenu { IsMenuExpanded = expanded, OpenPaneLength = 150 };
        var home = new SukiSideMenuItem { Header = "Home", PageContent = new Border() };
        var monitor = new SukiSideMenuItem { Header = "Monitor", PageContent = new Border() };
        var capture = new SukiSideMenuItem { Header = "Capture", PageContent = new Border() };
        var settings = new SukiSideMenuItem { Header = "Settings", PageContent = new Border() };
        menu.Items.Add(home);
        menu.Items.Add(monitor);
        menu.Items.Add(capture);
        menu.FooterMenuItems.Add(settings);
        window.Content = menu;
        window.Show();
        window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();
        var presenter = menu.GetVisualDescendants().OfType<SukiTransitioningContentControl>().Single();
        Assert.Same(home.PageContent, presenter.Content);
        foreach (var item in new[] { monitor, capture, capture, home, settings, home, monitor })
        {
            // The animated pane clips full-width rows. Hit the visible rail, not the hidden title.
            var pane = menu.GetVisualDescendants().OfType<Panel>().Single(p => p.Name == "PART_Pane");
            Assert.Equal(expanded ? 150 : 48, pane.Bounds.Width);
            var center = item.TranslatePoint(new Point(pane.Bounds.Width / 2, item.Bounds.Height / 2), window)!.Value;
            if (touch)
            {
                using var contact = window.TouchBegin(center, RawInputModifiers.None);
                window.TouchEnd(contact, center, RawInputModifiers.None);
            }
            else
            {
                window.MouseDown(center, MouseButton.Left);
                window.MouseUp(center, MouseButton.Left);
            }
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            Assert.True(item.IsSelected, item.Header?.ToString());
            Assert.Same(item, menu.SelectedItem);
            Assert.Same(item.PageContent, presenter.Content);
            Assert.Same(window, TopLevel.GetTopLevel((Control)item.PageContent));
            Assert.Single(new[] { home, monitor, capture, settings }, i => i.IsSelected);
        }
    });

    [AvaloniaFact]
    public void SideMenuKeyboardSelectionAndToggleUseTreeViewState() => WithSuki((_, window) =>
    {
        var menu = new SukiSideMenu();
        var home = new SukiSideMenuItem { Header = "Home", PageContent = new Border() };
        var monitor = new SukiSideMenuItem { Header = "Monitor", PageContent = new Border() };
        menu.Items.Add(home);
        menu.Items.Add(monitor);
        window.Content = menu;
        window.Show();
        window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();
        var toggle = menu.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "PART_SidebarToggleButton");
        Assert.Equal(Avalonia.Layout.HorizontalAlignment.Right, toggle.HorizontalAlignment);
        menu.TogglePaneButtonPosition = SideMenuTogglePaneButtonPositionOptions.Left;
        Assert.Equal(Avalonia.Layout.HorizontalAlignment.Left, toggle.HorizontalAlignment);
        toggle.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.False(home.IsTopMenuExpanded);
        var pane = menu.GetVisualDescendants().OfType<Panel>().Single(p => p.Name == "PART_Pane");
        WaitForMotion(() => pane.Width == menu.ClosePaneLength);
        Assert.True(home.Focus());
        window.KeyPressQwerty(PhysicalKey.ArrowDown, RawInputModifiers.None);
        window.KeyReleaseQwerty(PhysicalKey.ArrowDown, RawInputModifiers.None);
        Dispatcher.UIThread.RunJobs();
        Assert.Same(monitor, menu.SelectedItem);
        var presenter = menu.GetVisualDescendants().OfType<SukiTransitioningContentControl>().Single();
        Assert.Same(monitor.PageContent, presenter.Content);
    });

    [AvaloniaFact]
    public void SideMenuSearchAndExpansionFollowCurrentMainAndFooterItems() => WithSuki((_, window) =>
    {
        var menu = new SukiSideMenu { IsSearchEnabled = true };
        var home = new SukiSideMenuItem { Header = "Home", PageContent = new Border(), IsContentMovable = false };
        menu.Items.Add(home);
        window.Content = menu;
        window.Show();
        window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();
        var search = menu.GetVisualDescendants().OfType<TextBox>().Single(t => t.PlaceholderText == "Search");
        search.Text = "  home ";
        menu.IsMenuExpanded = false;
        var capture = new SukiSideMenuItem { Header = "Capture", PageContent = new Border() };
        var settings = new SukiSideMenuItem { Header = "Settings", PageContent = new Border() };
        menu.Items.Add(capture);
        menu.FooterMenuItemsSource = new[] { settings };
        window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();
        static Border ItemBorder(SukiSideMenuItem item) => item.GetVisualDescendants().OfType<Border>()
            .Single(b => b.Name == "PART_Border");
        foreach (var item in new[] { home, capture, settings })
        {
            Assert.False(item.IsTopMenuExpanded);
        }
        Assert.True(ItemBorder(home).MaxHeight > 0);
        Assert.Equal(0, ItemBorder(capture).MaxHeight);
        Assert.Equal(0, ItemBorder(settings).MaxHeight);
        menu.IsMenuExpanded = true;
        search.Text = "  SeTTings ";
        Assert.True(settings.IsTopMenuExpanded);
        Assert.True(capture.IsTopMenuExpanded);
        Assert.False(home.IsContentMovable);
        WaitForMotion(() => ItemBorder(home).MaxHeight == 0 && ItemBorder(settings).MaxHeight > 0);
        Assert.Equal(0, ItemBorder(home).MaxHeight);
        Assert.True(ItemBorder(settings).MaxHeight > 0);
        search.Text = " ";
        WaitForMotion(() => ItemBorder(capture).MaxHeight > 0);
        Assert.True(ItemBorder(capture).MaxHeight > 0);
        Assert.Same(home, menu.SelectedItem);
        menu.SelectedItem = settings;
        menu.FooterMenuItemsSource = null;
        Assert.False(settings.IsSelected);
        Assert.Same(home, menu.SelectedItem);
    });

    [AvaloniaFact]
    public void MfaSideMenuKeepsFooterSelectionAndCollapsedWidth() => WithSuki((_, window) =>
    {
        var settings = new SettingsLayout { MinWidthWhetherStackSummaryShow = 1000 };
        settings.Items.Add(new SettingsLayoutItem { Header = "Appearance", Content = new TextBlock { Text = "Theme" } });
        var first = new SukiSideMenuItem { Header = "Tasks", PageContent = new TextBlock { Text = "Queue" } };
        var footer = new SukiSideMenuItem { Header = "Settings", PageContent = settings };
        var action = new Button { Content = "Help" };
        var menu = new SukiSideMenu { ClosePaneLength = 64, IsMenuExpanded = false, FooterActionsContent = action };
        menu.Items.Add(first);
        menu.FooterMenuItems.Add(footer);
        window.Content = menu;
        window.Show();
        window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();
        Assert.Same(first, menu.SelectedItem);
        Assert.Contains(action, menu.GetVisualDescendants());
        var pane = menu.GetVisualDescendants().OfType<Panel>().Single(p => p.Name == "PART_Pane");
        Assert.Equal(64, pane.Bounds.Width);
        var arrow = menu.GetVisualDescendants().OfType<PathIcon>().Single(p => p.Name == "PART_ExpandIcon");
        Assert.Equal(-1, arrow.TransformToVisual(pane)!.Value.M11, 3);
        menu.ClosePaneLength = 72;
        window.UpdateLayout();
        Assert.Equal(72, pane.Bounds.Width);
        var icon = footer.GetVisualDescendants().OfType<ContentControl>().Single(c => c.Name == "PART_Icon");
        Assert.Equal(36, icon.TranslatePoint(new Point(icon.Bounds.Width / 2, 0), pane)!.Value.X, 1);
        Assert.True(menu.UpdateSelectionFromPointerEvent(footer));
        Assert.True(footer.IsSelected);
        Assert.False(first.IsSelected);
        var presenter = menu.GetVisualDescendants().OfType<SukiTransitioningContentControl>().Single();
        Assert.Same(settings, presenter.Content);
        menu.Content = new TextBlock { Text = "Custom" };
        menu.UseCustomContent = true;
        Assert.True(menu.UpdateSelectionFromPointerEvent(first));
        Assert.Same(menu.Content, presenter.Content);
        menu.UseCustomContent = false;
        Assert.Same(first.PageContent, presenter.Content);
        var item = first.GetVisualDescendants().OfType<Border>().Single(b => b.Name == "PART_Border");
        menu.SearchText = "settings";
        WaitForMotion(() => item.MaxHeight == 0);
        Assert.Equal(0, item.MaxHeight);
        menu.SearchText = null;
        WaitForMotion(() => item.MaxHeight > 0);
        Assert.True(item.MaxHeight > 0);
        Assert.Empty(new SukiSideMenu().FooterMenuItems);
    });

    [AvaloniaFact]
    public void NarrowSettingsLayoutShowsTopNavigation() => WithSuki((_, window) =>
    {
        var settings = new SettingsLayout { MinWidthWhetherStackSummaryShow = 1000 };
        settings.Items.Add(new SettingsLayoutItem { Header = "Appearance", Content = new TextBlock { Text = "Theme" } });
        window.Content = settings;
        window.Show();
        window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();
        var navigation = settings.GetVisualDescendants().OfType<StackPanel>().Single(p => p.Name == "StackSummaryTop");
        Assert.True(navigation.IsEffectivelyVisible);
        Assert.Single(navigation.Children);
    });

    [AvaloniaFact]
    public async Task ToastHostRemovesDismissedItemsAfterMotionCompletes()
    {
        using var manager = new SukiToastManager();
        var host = new SukiToastHost { Manager = manager };
        var window = new SukiWindow { BackgroundForceSoftwareRendering = true };
        window.Hosts.Add(host);
        try
        {
            window.Show();
            var toast = new SukiToastBuilder(manager).Queue();
            window.UpdateLayout();
            Assert.Contains(toast, host.Items);
            manager.Dismiss(toast);
            for (var i = 0; i < 100 && host.Items.Count != 0; i++)
                await Task.Delay(20);
            Assert.Empty(host.Items);
        }
        finally
        {
            window.Close();
        }
    }

    private static void WaitForMotion(Func<bool> completed)
    {
        var timeout = System.Diagnostics.Stopwatch.StartNew();
        while (!completed() && timeout.Elapsed < TimeSpan.FromSeconds(3))
        {
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            Dispatcher.UIThread.RunJobs();
            System.Threading.Thread.Sleep(10);
        }
        Assert.True(completed(), "Motion did not reach the expected state.");
    }

    private static void WithSuki(Action<SukiTheme, SukiWindow> test)
    {
        var app = Application.Current!;
        var previous = app.RequestedThemeVariant;
        var theme = SukiTheme.GetInstance();
        var locale = theme.Locale;
        var window = new SukiWindow { Width = 800, Height = 640, BackgroundForceSoftwareRendering = true };
        try
        {
            test(theme, window);
        }
        finally
        {
            window.Close();
            theme.Locale = locale;
            theme.ChangeCompactness(SukiCompactness.Normal);
            app.RequestedThemeVariant = previous;
        }
    }
}
