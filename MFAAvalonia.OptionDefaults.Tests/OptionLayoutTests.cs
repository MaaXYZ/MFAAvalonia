using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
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
    public Task GroupedInputsAlignWithTitleOnNarrowCards() => Run(() =>
    {
        using var context = new OptionControlsTestContext();
        var group = context.Generator.CreateInputControl(new() { Name = "files" }, new()
        {
            Name = "files", Type = "input", Label = "文件与输入控件", Description = "文件路径与敏感信息输入示例。",
            Inputs = [new() { Name = "file", Label = "配置文件", Default = "config.json" },
                      new() { Name = "key", Label = "密码（仅用假数据）", Default = "" }]
        });
        var surface = new Border { Classes = { "OptionSurface" }, Child = group };
        var card = new Border { Child = surface, Padding = new Thickness(12) };
        var app = new Uri("avares://MFAAvalonia.Core/");
        card.Styles.Add(new SukiUI.SukiTheme());
        card.Resources.MergedDictionaries.Add(new ResourceInclude(app) { Source = new Uri(app, "Assets/Theme/LightTheme.axaml") });
        card.Styles.Add(new StyleInclude(app) { Source = new Uri(app, "Assets/Style/TaskOptions.axaml") });
        context.Window.Width = 320;
        context.Window.Height = 320;
        context.Show(card);
        Dispatcher.UIThread.RunJobs();
        var title = group.GetVisualDescendants().OfType<TextBlock>().Single(t => t.Text == "文件与输入控件");
        var editors = group.GetVisualDescendants().OfType<TextBox>()
            .Select(box => box.GetVisualDescendants().OfType<Panel>().Single(p => p.Name == "PART_RootPanel"))
            .ToArray();
        Assert.Equal(2, editors.Length);
        foreach (var editor in editors)
            Assert.Equal(title.TranslatePoint(default, card)!.Value.X, editor.TranslatePoint(default, card)!.Value.X, 1);
        Assert.Equal(0, context.Saves);
    });
}
