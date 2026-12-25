using Avalonia.Controls;
using Avalonia.Threading;
using MFAAvalonia.Helper;
using System.Linq;
using System.Threading.Tasks;
using Xunit;

namespace MFAAvalonia.OptionDefaults.Tests;

public partial class OptionControlsTests
{
    [Fact]
    public Task OptionRowsWaitForVisibilityAndResumeInOrder() => Run(() =>
    {
        using var context = new OptionControlsTestContext();
        var panel = new IncrementalOptionPanel();
        foreach (var index in Enumerable.Range(0, 16))
            IncrementalOptionPanel.AddRow(panel, () => panel.Children.Add(new Border { Tag = index }));
        Assert.Equal(4, panel.Children.Count);
        var host = new Grid { Children = { panel } };
        panel.IsVisible = false;
        context.Show(host);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(4, panel.Children.Count);
        panel.IsVisible = true;
        host.Children.Remove(panel);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(4, panel.Children.Count);
        panel.SetPageActive(false);
        host.Children.Add(panel);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(4, panel.Children.Count);
        panel.SetPageActive(true);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(Enumerable.Range(0, 16), panel.Children.Select(row => (int)row.Tag!));
    });
}
