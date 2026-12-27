using Avalonia;
using Avalonia.Controls;
using System;

namespace SukiUI.Controls;

/// <summary>Places the editor after the description, stacking them on small screens.</summary>
public sealed class SettingsRow : Panel
{
    private const double Gap = 16;
    private const double EditorWidth = 216;
    private const double Breakpoint = 464;

    private double _editorWidth;
    private bool _stacked;

    protected override Size MeasureOverride(Size availableSize)
    {
        if (Children.Count != 2) return base.MeasureOverride(availableSize);
        var editor = Children[0];
        var label = Children[1];
        var compact = editor is ToggleSwitch || editor is Button { HorizontalAlignment: Avalonia.Layout.HorizontalAlignment.Right };
        _stacked = !compact && availableSize.Width < Breakpoint;
        editor.Measure(new Size(_stacked ? availableSize.Width : Math.Min(availableSize.Width, EditorWidth), availableSize.Height));
        _editorWidth = compact ? editor.DesiredSize.Width : EditorWidth;
        label.Measure(new Size(_stacked ? availableSize.Width : Math.Max(0, availableSize.Width - _editorWidth - Gap), availableSize.Height));
        return _stacked
            ? new Size(Math.Max(label.DesiredSize.Width, editor.DesiredSize.Width), label.DesiredSize.Height + 8 + editor.DesiredSize.Height)
            : new Size(label.DesiredSize.Width + Gap + _editorWidth, Math.Max(label.DesiredSize.Height, editor.DesiredSize.Height));
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        if (Children.Count != 2) return base.ArrangeOverride(finalSize);
        var editor = Children[0];
        var label = Children[1];
        if (_stacked)
        {
            label.Arrange(new Rect(0, 0, finalSize.Width, label.DesiredSize.Height));
            editor.Arrange(new Rect(0, label.DesiredSize.Height + 8, finalSize.Width, editor.DesiredSize.Height));
        }
        else
        {
            label.Arrange(new Rect(0, 0, Math.Max(0, finalSize.Width - _editorWidth - Gap), finalSize.Height));
            editor.Arrange(new Rect(finalSize.Width - _editorWidth, 0, _editorWidth, finalSize.Height));
        }
        return finalSize;
    }
}
