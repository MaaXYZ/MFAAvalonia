using Avalonia.Controls;
using MFAAvalonia.Extensions;
using MFAAvalonia.LivePreview;
using MFAAvalonia.Views.UserControls;
using System.Threading.Tasks;
using Xunit;

namespace MFAAvalonia.OptionDefaults.Tests;

public partial class OptionControlsTests
{
    [Fact]
    public Task StartupPreviewWaitsForDetailsAndActivePage() => Run(() =>
    {
        using var context = new OptionControlsTestContext();
        using var first = new LiveFrameStream();
        using var second = new LiveFrameStream();
        var preview = new LiveFrameSurface { PreviewReady = false, Stream = first };
        context.Show(preview);
        Assert.False(first.HasConsumers);
        preview.Stream = second;
        Assert.False(second.HasConsumers);
        preview.SetPageActive(false);
        preview.PreviewReady = true;
        Assert.False(second.HasConsumers);
        preview.SetPageActive(true);
        Assert.True(second.HasConsumers);
        preview.PreviewReady = false;
        Assert.False(second.HasConsumers);
    });

    [Fact]
    public Task DeferredViewCreatesOnlyOnFirstVisitAndPreservesState() => Run(() =>
    {
        using var context = new OptionControlsTestContext();
        var created = 0;
        var page = new DeferredView(() =>
        {
            created++;
            return new TextBox();
        });
        var navigation = new ContentControl { Content = new Border() };
        context.Show(navigation);
        Assert.Equal(0, created);
        navigation.Content = page;
        context.Window.UpdateLayout();
        var editor = Assert.IsType<TextBox>(page.Child);
        editor.Text = "saved";
        navigation.Content = null;
        context.Window.UpdateLayout();
        navigation.Content = page;
        context.Window.UpdateLayout();
        Assert.Equal(1, created);
        Assert.Same(editor, page.Child);
        Assert.Equal("saved", editor.Text);
    });
}
