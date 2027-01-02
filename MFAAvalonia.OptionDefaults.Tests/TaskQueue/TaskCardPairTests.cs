using Avalonia;
using Avalonia.Controls;
using MFAAvalonia.Configuration;
using MFAAvalonia.Helper;
using MFAAvalonia.Views.UserControls.Dashboard;
using Newtonsoft.Json;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using Xunit;

namespace MFAAvalonia.OptionDefaults.Tests;

public partial class OptionControlsTests
{
    [Fact]
    public Task HiddenCardsSurviveReloadAndRestoreIntoFreeCells() => Run(() =>
    {
        using var context = new OptionControlsTestContext();
        var previous = ConfigurationManager.Current;
        var file = "card-test-" + System.Guid.NewGuid().ToString("N");
        AppPaths.Initialize();
        var path = Path.Combine(AppPaths.ConfigDirectory, file + ".json");
        try
        {
            ConfigurationManager.Current = new("Test", file, new());
            var original = new DashboardCard { Template = null, CardId = "settings" };
            var grid = new DashboardCardGrid { GridId = "Test", Children = { original } };
            Assert.True(grid.SetCardShown(original, false));

            void Reload() => ConfigurationManager.Current = new("Test", file,
                JsonConvert.DeserializeObject<Dictionary<string, object>>(File.ReadAllText(path))!);
            Reload();
            var restored = new DashboardCard { Template = null, CardId = "settings", GridColumnSpan = 2 };
            var other = new DashboardCard { Template = null, CardId = "log" };
            var next = new DashboardCardGrid
            {
                GridId = "Test", Columns = 3, Rows = 1, Children = { restored, other }
            };
            next.LoadHiddenCards();
            Assert.False(restored.IsVisible);
            next.SetCardAvailable(restored, false);
            next.SetCardAvailable(restored, true);
            Assert.False(restored.IsVisible);
            Assert.True(next.SetCardShown(restored, true));
            Assert.True(restored.IsVisible);
            Assert.Equal(1, restored.GridColumn);
            Assert.Equal(2, restored.GridColumnSpan);
            Reload();
            var shown = new DashboardCard { Template = null, CardId = "settings" };
            new DashboardCardGrid { GridId = "Test", Children = { shown } }.LoadHiddenCards();
            Assert.True(shown.IsVisible);
        }
        finally
        {
            ConfigurationManager.Current = previous;
            File.Delete(path);
        }
    });

    [Fact]
    public Task TaskCardsUseRenderedOptionsAndResolvedDescription() => Run(() =>
    {
        using var context = new OptionControlsTestContext();
        Application.Current!.Resources["MdXamlPlugin"] = new Markdown.Avalonia.MdAvPlugins();
        var view = new MFAAvalonia.Views.Pages.TaskQueueView { DataContext = context.TaskQueue };
        var dashboard = view.FindControl<DashboardCardGrid>("TaskQueueDashboardGrid")!;
        var settings = view.FindControl<DashboardCard>("SettingCard")!;
        var description = view.FindControl<DashboardCard>("IntroductionCard")!;
        foreach (var child in dashboard.Children)
            if (child is DashboardCard card) card.Template = null;

        void Select(bool repeatable, string text)
        {
            var row = TaskEditFixture.CreateRow(new()
            {
                Name = "Preview", Entry = "Preview", Repeatable = repeatable, Document = [text]
            });
            row.OwnerViewModel = context.TaskQueue;
            view.SetOption(row, true);
            dashboard.Measure(new Size(1200, 800));
            dashboard.Arrange(new Rect(0, 0, 1200, 800));
        }

        Select(true, "  ");
        Assert.Equal(0, description.Opacity);
        Assert.Equal(1, settings.Opacity);
        Select(false, "Description");
        Assert.Equal(1, description.Opacity);
        Assert.Equal(0, settings.Opacity);
        Select(true, "Description");
        Assert.Equal(1, description.Opacity);
        Assert.Equal(1, settings.Opacity);
        Select(false, "");
        Assert.Equal(1, description.Opacity);
        Assert.Equal(1, settings.Opacity);
    });

    [Fact]
    public Task MergedDragAndResizeUseBothCardsAndRespectMinimumHeights() => Run(() =>
    {
        using var context = new OptionControlsTestContext();
        var top = new DashboardCard { Template = null, GridRowSpan = 3, MinHeight = 150 };
        var bottom = new DashboardCard { Template = null, GridRowSpan = 2, GridRow = 3 };
        var obstacle = new DashboardCard { Template = null, GridColumn = 2, GridRow = 5 };
        var grid = new DashboardCardGrid
        {
            Columns = 4, Rows = 8, CellSpacing = 6, Padding = default,
            Children = { top, bottom, obstacle }
        };
        grid.SetContentPair(top, bottom, false, true);
        grid.Measure(new Size(800, 794));
        grid.Arrange(new Rect(0, 0, 800, 794));
        var pair = Assert.IsType<DashboardCardGrid.CardPair>(grid.CapturePair(bottom));
        Assert.Equal(3, pair.MinRows);
        Assert.False(grid.CanPlace(bottom, 1, 1, 1, 2, pair));
        Assert.False(grid.CanPlace(bottom, 2, 1, 1, 5, pair));
        Assert.True(grid.CanPlace(bottom, 0, 1, 1, 5, pair));
        pair.Place(1, 1, 1, 5);
        Assert.Equal((1, 1, 3), (top.GridColumn, top.GridRow, top.GridRowSpan));
        Assert.Equal((1, 4, 2), (bottom.GridColumn, bottom.GridRow, bottom.GridRowSpan));
        pair.Place(0, 2, 2, 3);
        Assert.Equal((0, 2, 2, 2), (top.GridColumn, top.GridRow, top.GridColumnSpan, top.GridRowSpan));
        Assert.Equal((0, 4, 2, 1), (bottom.GridColumn, bottom.GridRow, bottom.GridColumnSpan, bottom.GridRowSpan));
        pair.Place(0, 1, 2, 5);
        Assert.Equal(3, top.ExpandedRowSpan);
        Assert.Equal(2, bottom.ExpandedRowSpan);
    });

    [Fact]
    public Task TaskCardsShareOnlyAdjacentMatchingColumnsAndKeepSavedSpans() => Run(() =>
    {
        using var context = new OptionControlsTestContext();
        var settings = new DashboardCard { Template = null, GridColumnSpan = 2, GridRowSpan = 5 };
        var description = new DashboardCard { Template = null, GridColumnSpan = 2, GridRow = 5, GridRowSpan = 3 };
        var grid = new DashboardCardGrid
        {
            Columns = 4, Rows = 8, CellSpacing = 6, Padding = default,
            Children = { settings, description }
        };
        void Layout(bool options, bool text)
        {
            grid.SetContentPair(settings, description, options, text);
            grid.InvalidateMeasure();
            grid.Measure(new Size(800, 794));
            grid.Arrange(new Rect(0, 0, 800, 794));
        }

        Layout(true, true);
        Assert.Equal(494, settings.Bounds.Height);
        Assert.Equal(500, description.Bounds.Y);
        Layout(true, false);
        Assert.Equal(794, settings.Bounds.Height);
        Assert.Equal(0, description.Opacity);
        Assert.False(description.IsHitTestVisible);
        Layout(false, true);
        Assert.Equal(0, description.Bounds.Y);
        Assert.Equal(794, description.Bounds.Height);
        Assert.Equal(0, settings.Opacity);
        Assert.Equal(5, settings.GridRowSpan);
        Assert.Equal(5, description.GridRow);
        Assert.Equal(3, description.GridRowSpan);
        Layout(false, false);
        Assert.Equal(494, settings.Bounds.Height);
        Assert.Equal(294, description.Bounds.Height);
        Assert.True(settings.IsHitTestVisible);

        settings.GridRowSpan = 4;
        Layout(false, true);
        Assert.Equal(500, description.Bounds.Y);
        var between = new DashboardCard { Template = null, GridRow = 4, GridColumnSpan = 2 };
        grid.Children.Add(between);
        Layout(true, false);
        Assert.Equal(394, settings.Bounds.Height);
        Assert.Equal(400, between.Bounds.Y);
        Assert.Equal(1, description.Opacity);
        grid.Children.Remove(between);

        settings.GridRowSpan = 5;
        description.GridColumn = 2;
        Layout(true, false);
        Assert.Equal(494, settings.Bounds.Height);
        description.GridColumn = 0;
        description.GridColumnSpan = 1;
        Layout(true, false);
        Assert.Equal(494, settings.Bounds.Height);

        // The lower card can be either member of the pair.
        description.GridColumnSpan = 2;
        description.GridRow = 0;
        settings.GridRow = 3;
        Layout(true, false);
        Assert.Equal(0, settings.Bounds.Y);
        Assert.Equal(794, settings.Bounds.Height);
        description.IsCollapsed = true;
        Layout(true, false);
        Assert.Equal(494, settings.Bounds.Height);
    });
}
