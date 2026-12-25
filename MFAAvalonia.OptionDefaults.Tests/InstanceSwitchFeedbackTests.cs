using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Media;
using Avalonia.Threading;
using MFAAvalonia.ViewModels.Other;
using MFAAvalonia.Views.UserControls;
using System.Threading.Tasks;
using Xunit;

namespace MFAAvalonia.OptionDefaults.Tests;

public partial class OptionControlsTests
{
    [Fact]
    public Task RapidSelectionsRefreshOnlyTheLatestTabAfterRender() => Run(() =>
    {
        var queue = new InstanceTabBarViewModel.SwitchRefreshQueue();
        var selected = 0;
        var refreshed = new System.Collections.Generic.List<int>();
        void Select(int index)
        {
            selected = index;
            queue.Request(() => refreshed.Add(selected));
        }

        Select(1);
        Select(2);
        Select(0);
        Dispatcher.UIThread.RunJobs(DispatcherPriority.Render);
        Assert.Empty(refreshed);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(new[] { 0 }, refreshed);
        Select(2);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(new[] { 0, 2 }, refreshed);
    });

    [Fact]
    public Task RecentPagesStayAttachedAndOnlyActivePreviewConsumesFrames() => Run(() =>
    {
        using var context = new OptionControlsTestContext();
        using var first = new MFAAvalonia.LivePreview.LiveFrameStream();
        using var second = new MFAAvalonia.LivePreview.LiveFrameStream();
        using var third = new MFAAvalonia.LivePreview.LiveFrameStream();
        var grid = new Grid();
        context.Show(grid);
        var created = 0;
        var detached = 0;
        var host = new InstancePageHost<MFAAvalonia.LivePreview.LiveFrameStream>(grid, stream =>
        {
            created++;
            var page = new LiveFrameSurface { Stream = stream };
            page.DetachedFromVisualTree += (_, _) => detached++;
            return page;
        }, (page, active) => ((LiveFrameSurface)page).SetPageActive(active));
        host.Show(first);
        host.Show(second);
        host.Show(second);
        Assert.False(first.HasConsumers);
        Assert.True(second.HasConsumers);
        host.Show(first);
        Assert.True(first.HasConsumers);
        Assert.False(second.HasConsumers);
        Assert.Equal(2, created);
        Assert.Equal(0, detached);
        host.Show(third);
        Assert.Equal(0, detached);
        Assert.Equal(3, grid.Children.Count);
        Assert.False(first.HasConsumers);
        Assert.True(third.HasConsumers);
        host.Show(second);
        host.Show(first);
        host.Show(third);
        Assert.Equal(3, created);
        Assert.Equal(0, detached);
        Assert.Single(grid.Children, slot => slot.IsVisible);
        host.Prune(key => key == third);
        Assert.True(Assert.Single(grid.Children).IsVisible);
        host.Prune(_ => false);
        Assert.Empty(grid.Children);
        Assert.False(third.HasConsumers);
    });

    [Fact]
    public Task PageCacheEvictsLeastRecentAndPreservesWarmLayout() => Run(() =>
    {
        using var context = new OptionControlsTestContext();
        var grid = new Grid();
        context.Show(grid);
        var keys = new[] { new object(), new object(), new object(), new object(), new object() };
        var views = new System.Collections.Generic.Dictionary<object, LayoutProbe>();
        var host = new InstancePageHost<object>(grid, key => views[key] = new LayoutProbe(), (_, _) => { });
        foreach (var key in keys[..4]) host.Show(key);
        grid.UpdateLayout();
        host.Show(keys[0]);
        grid.UpdateLayout();
        var first = views[keys[0]];
        var measured = first.Measures;
        Assert.True(measured > 0);
        host.Show(keys[4]);
        grid.UpdateLayout();
        Assert.Equal(4, grid.Children.Count);
        Assert.Null(TopLevel.GetTopLevel(views[keys[1]]));
        Assert.False(first.IsEffectivelyVisible);
        host.Show(keys[0]);
        grid.UpdateLayout();
        Assert.Same(first, views[keys[0]]);
        Assert.True(first.IsEffectivelyVisible);
        Assert.Equal(measured, first.Measures);
    });

    [Fact]
    public Task PreparedPageIsMeasuredBeforeSelectionWithoutActivatingOrEvicting() => Run(() =>
    {
        using var context = new OptionControlsTestContext();
        var grid = new Grid();
        context.Show(grid);
        var views = new System.Collections.Generic.Dictionary<object, LayoutProbe>();
        var active = new System.Collections.Generic.HashSet<Control>();
        var host = new InstancePageHost<object>(grid, key => views[key] = new LayoutProbe(),
            (view, enabled) => { if (enabled) active.Add(view); else active.Remove(view); });
        var a = new object();
        var b = new object();
        host.Show(a);
        grid.UpdateLayout();
        Assert.True(host.TryPrepare(b));
        Dispatcher.UIThread.RunJobs();
        var prepared = views[b];
        Assert.False(prepared.IsEffectivelyVisible);
        Assert.Same(views[a], Assert.Single(active));
        Assert.Same(a, host.Current);
        Assert.False(host.TryPrepare(b));
        var measures = prepared.Measures;
        Assert.True(measures > 0);
        host.Show(b);
        grid.UpdateLayout();
        Assert.Same(prepared, Assert.Single(active));
        Assert.Equal(measures, prepared.Measures);
        Assert.True(host.TryPrepare(new object()));
        Assert.True(host.TryPrepare(new object()));
        Assert.False(host.TryPrepare(new object()));
        Assert.Equal(4, views.Count);
        Assert.NotNull(TopLevel.GetTopLevel(views[a]));
    });

    private sealed class LayoutProbe : Control
    {
        public int Measures { get; private set; }
        protected override Avalonia.Size MeasureOverride(Avalonia.Size availableSize)
        {
            Measures++;
            return new Avalonia.Size(100, 100);
        }
    }

    [Theory]
    [InlineData(1)]
    [InlineData(-1)]
    public Task PagesShareOneEdgeAndReverseWithoutJumping(int direction) => Run(() =>
    {
        using var context = new OptionControlsTestContext();
        var a = new Border { Background = Brushes.White };
        var b = new Border { Background = Brushes.Red };
        var grid = new Grid { Children = { a, b }, ClipToBounds = true };
        context.Show(grid);
        var width = grid.Bounds.Width;
        var motion = new InstanceSwitchFeedback();
        motion.Switch(grid, a, b, direction);
        Assert.False(a.IsHitTestVisible);
        Assert.Equal(direction * width, Assert.IsType<TranslateTransform>(b.RenderTransform).X);
        motion.Position(width, 0.25);
        var x = Assert.IsType<TranslateTransform>(a.RenderTransform).X;
        Assert.Equal(x + direction * width, Assert.IsType<TranslateTransform>(b.RenderTransform).X);
        motion.Switch(grid, b, a, -direction);
        Assert.Equal(x, Assert.IsType<TranslateTransform>(a.RenderTransform).X);
        motion.Finish();
        Assert.False(b.IsVisible);
        Assert.True(a.IsVisible && a.IsHitTestVisible);
        Assert.Null(a.RenderTransform);
    });

    [Fact]
    public Task ColdSwitchKeepsOldFrameUntilSlideAndPruneSettlesLatestPage() => Run(() =>
    {
        using var context = new OptionControlsTestContext();
        var grid = new Grid { Background = Brushes.Black, ClipToBounds = true };
        context.Show(grid);
        var a = new object();
        var b = new object();
        var host = new InstancePageHost<object>(grid, key => new Border
            { Background = key == a ? Brushes.White : Brushes.Red }, (_, _) => { });
        var old = host.Show(a);
        grid.UpdateLayout();
        var next = host.Show(b, 1);
        grid.UpdateLayout();
        AvaloniaHeadlessPlatform.ForceRenderTimerTick(2);
        using var frame = context.Window.CaptureRenderedFrame();
        Assert.NotNull(frame);
        Assert.Equal(255, ReadPixel(frame, 300, 100)[1]);
        Assert.False(old.IsHitTestVisible);
        var latest = host.Show(new object(), 1);
        Assert.False(old.IsVisible);
        host.Prune(key => key != b);
        AvaloniaHeadlessPlatform.ForceRenderTimerTick(2);
        Assert.Null(next.RenderTransform);
        Assert.Null(latest.RenderTransform);
        Assert.True(latest.IsVisible && latest.IsHitTestVisible);
        using var final = context.Window.CaptureRenderedFrame();
        Assert.NotNull(final);
        Assert.Equal(0, ReadPixel(final, 300, 100)[1]);
    });
}
