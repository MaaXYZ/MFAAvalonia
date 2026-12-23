using Avalonia;
using Avalonia.Controls;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;

namespace MFAAvalonia.Views.UserControls;

public class DragAdorner : Control
{
    private readonly Pen _linePen;
    private double _originX;
    private double _totalWidth;
    private double _yPosition;
    private bool _begin;
    private bool _end;

    public DragAdorner(double x, double width, IBrush brush)
    {
        _linePen = new Pen(brush, 2);
        _linePen.Bind(Pen.BrushProperty, new DynamicResourceExtension("SukiPrimaryColor"));
        _originX = x;
        _totalWidth = width;
        IsHitTestVisible = false;
    }

    public void UpdatePosition(double y, bool begin = false, bool end = false)
    {
        if (_yPosition == y && _begin == begin && _end == end) return;
        _yPosition = y;
        _begin = begin;
        _end = end;
        InvalidateVisual();
    }

    public void UpdateWidth(double width)
    {
        if (_totalWidth == width) return;
        _totalWidth = width;
        InvalidateVisual();
    }

    public void UpdateXPosition(double x)
    {
        if (_originX == x) return;
        _originX = x;
        InvalidateVisual();
    }

    public override void Render(DrawingContext context)
    {
        const double inset = 8;
        if (_totalWidth <= 2 * inset) return;
        var y = _yPosition + (_begin ? 2 : _end ? -2 : 0);
        var start = new Point(_originX + inset, y);
        var end = new Point(_originX + _totalWidth - inset, y);
        context.DrawLine(_linePen, start, end);
        context.DrawEllipse(_linePen.Brush, null, start, 3, 3);
        context.DrawEllipse(_linePen.Brush, null, end, 3, 3);
    }
}
