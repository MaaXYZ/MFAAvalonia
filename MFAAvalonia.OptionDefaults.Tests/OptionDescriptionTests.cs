using Avalonia.Controls;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MFAAvalonia.Views.UserControls;
using System.Linq;
using System.Threading.Tasks;
using Xunit;

namespace MFAAvalonia.OptionDefaults.Tests;

public partial class OptionControlsTests
{
    [Fact]
    public Task LongDescriptionSpansTheRowBelowTitleAndEditor() => Run(() =>
    {
        using var context = new OptionControlsTestContext();
        var panel = context.Generator.CreateInputControl(new() { Name = "example" }, new()
        {
            Name = "example", Type = "input",
            Inputs = [new() { Name = "alias", Label = "Alias", Default = "Example",
                Description = string.Concat(Enumerable.Repeat("Description with many words. ", 15)) }]
        });
        panel.Width = 540;
        context.Show(panel);
        var details = panel.GetVisualDescendants().OfType<OptionDescription>().Single();
        var row = Assert.IsType<Grid>(details.Parent);
        var editor = row.Children.Single(c => Grid.GetColumn(c) == 1);
        var title = row.Children.Single(c => c != details && c != editor);
        foreach (var width in new[] { 540, 240, 540 })
        {
            panel.Width = width;
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(row.Bounds.Width, details.Bounds.Width, 1);
            Assert.True(details.Bounds.Top >= editor.Bounds.Bottom);
            if (width == 540)
                Assert.InRange(System.Math.Abs(title.Bounds.Center.Y - editor.Bounds.Center.Y), 0, 1);
            else Assert.True(editor.Bounds.Top >= title.Bounds.Bottom);
        }
        Assert.Equal(0, context.Saves);
    });

    [Fact]
    public Task DescriptionAdaptsToAvailableWidthAndExpandsWithoutSaving() => Run(() =>
    {
        using var context = new OptionControlsTestContext();
        var view = new OptionDescription { Width = 120, Description = "Word word word word word word word word word word word word word word." };
        context.Show(view);
        var body = Assert.IsType<TextBlock>(view.Children[0]);
        var toggle = Assert.IsType<Button>(view.Children[1]);
        Assert.True(toggle.IsVisible);
        Assert.Equal(2, body.TextLayout.TextLines.Count);
        Click(toggle);
        Dispatcher.UIThread.RunJobs();
        Assert.True(body.TextLayout.TextLines.Count > 2);
        Click(toggle);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(2, body.TextLayout.TextLines.Count);
        view.Width = 640;
        Dispatcher.UIThread.RunJobs();
        Assert.False(toggle.IsVisible);
        Assert.Equal(0, context.Saves);
    });

    [Fact]
    public Task DescriptionRoutesRichContentToHelpAndClearsEmptyText() => Run(() =>
    {
        using var context = new OptionControlsTestContext();
        var definition = SelectDefinition("select", "A");
        definition.Description = "Short plain hint";
        var panel = CreateSelectionControl(context, new() { Name = "choice" }, definition);
        context.Show(panel);
        var view = panel.GetVisualDescendants().OfType<OptionDescription>().Single();
        var body = Assert.IsType<TextBlock>(view.Children[0]);
        Assert.Equal(definition.Description, body.Text);
        Assert.False(view.Help.IsVisible);
        view.Description = "Summary\n**Full note**";
        Assert.Equal("Summary", body.Text);
        Assert.True(view.Help.IsVisible);
        Assert.Equal(view.Description, view.Help.TooltipText);
        view.Description = "![image](preview.png)";
        Assert.False(view.IsVisible);
        Assert.True(view.Help.IsVisible);
        view.Description = "  ";
        Assert.False(view.IsVisible);
        Assert.False(view.Help.IsVisible);
    });
}
