using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using SukiUI.Controls;
using Xunit;

namespace MFAAvalonia.Background.Tests;

public class SettingsRowTests
{
    [AvaloniaFact]
    public void EditorReturnsToRightColumnAfterNarrowLayout()
    {
        var editor = new TextBox { Height = 36 };
        var label = new Border { Height = 48 };
        var row = new SettingsRow { Children = { editor, label } };
        foreach (var width in new[] { 680, 290, 680 })
        {
            row.Measure(new Size(width, double.PositiveInfinity));
            row.Arrange(new Rect(0, 0, width, row.DesiredSize.Height));
            Assert.Equal((double)width, editor.Bounds.Right);
            if (width == 290) Assert.True(editor.Bounds.Top > label.Bounds.Bottom);
            else Assert.True(editor.Bounds.Left > label.Bounds.Right);
        }
    }

    [AvaloniaFact]
    public void PhoneWidthKeepsToggleBesideDescription()
    {
        // Measure the row with a known switch footprint independent of the test host theme.
        var toggle = new ToggleSwitch { Template = null, Width = 56, Height = 32 };
        var description = new Border { Height = 70 };
        var row = new SettingsRow { Children = { toggle, description } };
        row.Measure(new Size(280, double.PositiveInfinity));
        row.Arrange(new Rect(0, 0, 280, row.DesiredSize.Height));
        Assert.True(description.Bounds.Width >= 200);
        Assert.True(toggle.Bounds.Left > description.Bounds.Right);
        Assert.Equal(280d, toggle.Bounds.Right);
    }
}
