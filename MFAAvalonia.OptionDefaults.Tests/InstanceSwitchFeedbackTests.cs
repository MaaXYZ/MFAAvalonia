using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Media;
using Avalonia.Threading;
using MFAAvalonia.Views.UserControls;
using System.Threading.Tasks;
using Xunit;

namespace MFAAvalonia.OptionDefaults.Tests;

public partial class OptionControlsTests
{
    [Theory]
    [InlineData(1000, 0, 1, 65)]
    [InlineData(1000, 1, 0, -65)]
    [InlineData(300, 1, 2, 36)]
    [InlineData(2400, 1, 0, -80)]
    [InlineData(1000, 1, 1, 0)]
    [InlineData(0, 0, 1, 0)]
    public void InstanceSwitchTravelFollowsTabOrderAndViewport(int width, int from, int to, int pixels)
        => Assert.Equal((float)pixels, InstanceSwitchFeedback.Travel(width, from, to));

    [Fact]
    public Task InstanceSwitchMovesRenderedContentWithoutChangingLayout() => Run(() =>
    {
        using var context = new OptionControlsTestContext();
        var page = new Border { Background = Brushes.White };
        var host = new ContentControl
        {
            Content = page,
            HorizontalContentAlignment = Avalonia.Layout.HorizontalAlignment.Stretch,
            VerticalContentAlignment = Avalonia.Layout.VerticalAlignment.Stretch
        };
        context.Show(new Grid { Background = Brushes.Black, ClipToBounds = true, Children = { host } });
        Dispatcher.UIThread.RunJobs();
        AvaloniaHeadlessPlatform.ForceRenderTimerTick(2);
        var bounds = host.Bounds;
        InstanceSwitchFeedback.Play(host, 0, 1);
        AvaloniaHeadlessPlatform.ForceRenderTimerTick(2);
        using var forward = context.Window.CaptureRenderedFrame();
        Assert.NotNull(forward);
        Assert.True(ReadPixel(forward, 1, 100)[0] < ReadPixel(forward, 300, 100)[0]);

        InstanceSwitchFeedback.Play(host, 1, 0);
        AvaloniaHeadlessPlatform.ForceRenderTimerTick(2);
        using var back = context.Window.CaptureRenderedFrame();
        Assert.NotNull(back);
        Assert.True(ReadPixel(back, back.PixelSize.Width - 2, 100)[0] < ReadPixel(back, 300, 100)[0]);
        Assert.Equal(bounds, host.Bounds);
        Assert.Same(page, host.Content);
    });
}
