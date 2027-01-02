using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Markup.Xaml.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using System;
using System.Linq;
using System.Threading.Tasks;
using Xunit;

namespace MFAAvalonia.OptionDefaults.Tests;

public partial class OptionControlsTests
{
    [Fact]
    public Task SelectAndInputAlignVisibleFramesAndResetButtons() => Run(() =>
    {
        using var context = new OptionControlsTestContext();
        var select = CreateSelectionControl(context, new() { Name = "choice" }, SelectDefinition("select", "A"));
        var input = context.Generator.CreateInputControl(new() { Name = "note" }, new()
        {
            Type = "input", Name = "note", Inputs = [new() { Name = "note", Default = "Text" }]
        });
        var card = new Border
        {
            Classes = { "OptionSurface" }, Padding = new Thickness(12),
            Child = new StackPanel { Children = { select, input } }
        };
        var app = new Uri("avares://MFAAvalonia.Core/");
        card.Styles.Add(new SukiUI.SukiTheme());
        card.Resources.MergedDictionaries.Add(new ResourceInclude(app) { Source = new Uri(app, "Assets/Theme/LightTheme.axaml") });
        card.Styles.Add(new StyleInclude(app) { Source = new Uri(app, "Assets/Style/TaskOptions.axaml") });
        context.Show(card);
        var combo = select.GetVisualDescendants().OfType<ComboBox>().Single();
        var frame = combo.GetVisualDescendants().OfType<Control>().Single(c => c.Name == "border" && c.TemplatedParent == combo);
        var text = input.GetVisualDescendants().OfType<Panel>().Single(p => p.Name == "PART_RootPanel");
        var choiceReset = FindReset(select, "RestoreResourceDefault:choice");
        var noteReset = FindReset(input, "RestoreResourceDefault:note");
        choiceReset.Transitions = noteReset.Transitions = null;
        combo.SelectedIndex = 1;
        foreach (var width in new[] { 640, 320 })
        {
            context.Window.Width = width;
            Dispatcher.UIThread.RunJobs();
            context.Window.UpdateLayout();
            Assert.Equal(text.Bounds.Size, frame.Bounds.Size);
            Assert.Equal(text.TranslatePoint(default, card)!.Value.X, frame.TranslatePoint(default, card)!.Value.X, 1);
            Assert.Equal(noteReset.TranslatePoint(default, card)!.Value.X, choiceReset.TranslatePoint(default, card)!.Value.X, 1);
            Assert.True(choiceReset.IsEnabled);
            Assert.False(noteReset.IsEnabled);
            Assert.True(choiceReset.Opacity > noteReset.Opacity);
            AvaloniaHeadlessPlatform.ForceRenderTimerTick(2);
            using var screenshot = context.Window.CaptureRenderedFrame();
            Assert.NotNull(screenshot);
            foreach (var reset in new[] { choiceReset, noteReset })
            {
                // A missing glyph can still measure correctly. Check for ink inside the button.
                var center = reset.TranslatePoint(new Point(reset.Bounds.Width / 2, reset.Bounds.Height / 2), context.Window)!.Value;
                var ink = 0;
                for (var y = -10; y < 10; y++)
                for (var x = -10; x < 10; x++)
                    if (ReadPixel(screenshot, (int)center.X + x, (int)center.Y + y)[1] < 225) ink++;
                Assert.True(ink >= 20, $"Only {ink} visible pixels in reset button at {center}");
            }
        }
    });

    [Fact]
    public Task OptionGuttersStaySymmetricWithAndWithoutScrollBar() => Run(() =>
    {
        using var context = new OptionControlsTestContext();
        var body = new Grid { Classes = { "TaskOptionsBody" } };
        var viewer = new ScrollViewer { Classes = { "TaskOptions" }, Content = body };
        var card = new Border { Padding = new Thickness(12, 0), Height = 200, Child = viewer };
        var app = new Uri("avares://MFAAvalonia.Core/");
        card.Styles.Add(new SukiUI.SukiTheme());
        card.Styles.Add(new StyleInclude(app) { Source = new Uri(app, "Assets/Style/TaskOptions.axaml") });
        context.Show(card);
        var bar = viewer.GetVisualDescendants().OfType<ScrollBar>().Single(b => b.Name == "PART_VerticalScrollBar");
        foreach (var width in new[] { 320, 560 })
        foreach (var height in new[] { 100, 500, 100 })
        {
            card.Width = width;
            body.Height = height;
            Dispatcher.UIThread.RunJobs();
            context.Window.UpdateLayout();
            Assert.Equal(height > 200, bar.IsVisible);
            var left = body.TranslatePoint(default, card)!.Value.X;
            Assert.Equal(12, left, 1);
            Assert.Equal(left, card.Bounds.Width - body.Bounds.Width - left, 1);
            if (bar.IsVisible)
            {
                var barLeft = bar.TranslatePoint(default, card)!.Value.X;
                Assert.True(barLeft >= left + body.Bounds.Width, $"Bar starts at {barLeft}, width {bar.Bounds.Width}, content ends at {left + body.Bounds.Width}");
            }
        }
    });

    [Fact]
    public Task GroupedInputsKeepAlignedEditorsAcrossWidths() => Run(() =>
    {
        using var context = new OptionControlsTestContext();
        var group = context.Generator.CreateInputControl(new() { Name = "files" }, new()
        {
            Name = "files", Type = "input", Label = "文件与输入控件", Description = "文件路径与敏感信息输入示例。",
            Inputs = [new() { Name = "file", Label = "配置文件", Default = "config.json" },
                      new() { Name = "key", Label = "密码（仅用假数据）", Password = true },
                      new() { Name = "note", Label = "这是一个很长的选项标题，用于检查面板中的换行效果", Default = "Long text / 中文混排 / 0123456789", Description = "拖动分隔线以调整布局。" }]
        });
        var card = new Border { Child = group, Padding = new Thickness(12) };
        var app = new Uri("avares://MFAAvalonia.Core/");
        card.Styles.Add(new SukiUI.SukiTheme());
        card.Resources.MergedDictionaries.Add(new ResourceInclude(app) { Source = new Uri(app, "Assets/Theme/LightTheme.axaml") });
        card.Styles.Add(new StyleInclude(app) { Source = new Uri(app, "Assets/Style/TaskOptions.axaml") });
        context.Window.Width = 640;
        context.Window.Height = 480;
        context.Show(card);
        Dispatcher.UIThread.RunJobs();
        var title = group.GetVisualDescendants().OfType<TextBlock>().Single(t => t.Text == "文件与输入控件");
        var editors = group.GetVisualDescendants().OfType<TextBox>()
            .Select(box => box.GetVisualDescendants().OfType<Panel>().Single(p => p.Name == "PART_RootPanel"))
            .ToArray();
        Assert.Equal(3, editors.Length);
        var reset = FindReset(group, "RestoreResourceDefault:file");
        reset.Transitions = null;
        Assert.InRange(reset.Opacity, 0.1, 0.9);
        Assert.False(reset.IsEnabled);
        foreach (var width in new[] { 640, 320 })
        {
            context.Window.Width = width;
            Dispatcher.UIThread.RunJobs();
            context.Window.UpdateLayout();
            var left = editors[0].TranslatePoint(default, card)!.Value.X;
            if (width == 320) Assert.Equal(title.TranslatePoint(default, card)!.Value.X, left, 1);
            else Assert.True(left > card.Bounds.Width / 3);
            foreach (var editor in editors)
            {
                Assert.Equal(left, editor.TranslatePoint(default, card)!.Value.X, 1);
                Assert.Equal(editors[0].Bounds.Width, editor.Bounds.Width, 1);
            }
        }
        Assert.Equal(0, context.Saves);
        var file = group.GetVisualDescendants().OfType<TextBox>().First();
        var originalWidth = file.Bounds.Width;
        file.Text = "changed.json";
        Dispatcher.UIThread.RunJobs();
        Assert.True(reset.Opacity == 1 && reset.IsEnabled);
        Assert.Equal(originalWidth, file.Bounds.Width);
        Click(reset);
        Dispatcher.UIThread.RunJobs();
        Assert.InRange(reset.Opacity, 0.1, 0.9);
        Assert.False(reset.IsEnabled);
        Assert.Equal(originalWidth, file.Bounds.Width);
    });
}
