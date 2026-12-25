using Avalonia.Markup.Xaml;
using Avalonia.Styling;
using Avalonia.VisualTree;
using MFAAvalonia.Controls;
using System;
using System.Linq;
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
    [Fact]
    public Task SelectedInstanceHasPersistentMarkWithoutBlockingDrag() => Run(() =>
    {
        using var context = new OptionControlsTestContext();
        var uri = new Uri("avares://MFAAvalonia.Core/Assets/Style/InstanceTabsTheme.axaml");
        var resources = (ResourceDictionary)AvaloniaXamlLoader.Load(uri);
        var tab = new DragTabItem { Theme = (ControlTheme)resources[typeof(DragTabItem)]! };
        context.Show(tab);
        var mark = tab.GetVisualDescendants().OfType<Border>().Single(b => b.Name == "SelectionMark");
        mark.Transitions = null; // Check both resting states independently of the animation clock.
        Assert.False(mark.IsHitTestVisible);
        tab.IsSelected = true;
        Assert.Equal(1d, mark.Opacity);
        tab.IsSelected = false;
        Assert.Equal(0d, mark.Opacity);
    });

    [Fact]
    public Task InstanceSwitchOnlyConfirmsRealChangesAndCancelsOnUnload() => Run(() =>
    {
        using var context = new OptionControlsTestContext();
        var transform = new TranslateTransform();
        var content = new ContentControl { RenderTransform = transform };
        var number = new TextBlock();
        var badge = new Border { Child = number, IsVisible = false, Opacity = 0 };
        context.Show(new Grid { Children = { content, badge } });
        var feedback = new InstanceSwitchFeedback(content, badge, number);
        feedback.Select("one", 0);
        feedback.Select("one", 1);
        Assert.False(badge.IsVisible);

        feedback.Select("two", 2);
        Assert.True(badge.IsVisible);
        Assert.Equal("#3", number.Text);
        feedback.Select("one", 1);
        feedback.Select("three", 0);
        AvaloniaHeadlessPlatform.ForceRenderTimerTick(2);
        Dispatcher.UIThread.RunJobs();
        Assert.True(badge.IsVisible);
        Assert.Equal("#1", number.Text);

        feedback.Reset();
        AvaloniaHeadlessPlatform.ForceRenderTimerTick(2);
        Dispatcher.UIThread.RunJobs();
        Assert.False(badge.IsVisible);
        Assert.Equal(1d, content.Opacity);
        Assert.Equal(0d, transform.X);
        feedback.Select("two", 2);
        Assert.False(badge.IsVisible);
    });
}
