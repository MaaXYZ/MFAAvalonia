using Avalonia.Controls;
using Avalonia.Media;
using System;

namespace MFAAvalonia.Views.UserControls;

// Both slots share one moving edge. Only render transforms change during a slide.
internal sealed class InstanceSwitchFeedback
{
    private const double DurationMs = 240;
    private Control? _outgoing, _incoming;
    private readonly TranslateTransform _exit = new(), _enter = new();
    private int _direction;
    private double _progress;
    private int _generation;

    public bool IsRunning => _outgoing != null;

    public void Switch(Panel panel, Control previous, Control next, int direction)
    {
        var reverse = next == _outgoing && direction == -_direction;
        var progress = reverse ? 1 - _progress : 0;
        Finish();
        next.IsVisible = true;
        if (direction == 0 || panel.Bounds.Width <= 0 || !panel.IsEffectivelyVisible ||
            TopLevel.GetTopLevel(panel) is not { } window || progress >= 1)
        {
            previous.IsVisible = false;
            return;
        }

        _outgoing = previous;
        _incoming = next;
        previous.IsHitTestVisible = false;
        if (previous.IsKeyboardFocusWithin) window.FocusManager?.Focus(null);
        previous.RenderTransform = _exit;
        next.RenderTransform = _enter;
        _direction = direction;
        var generation = _generation;
        TimeSpan? start = null;
        Position(panel.Bounds.Width, progress);
        window.RequestAnimationFrame(Tick);

        void Tick(TimeSpan now)
        {
            if (generation != _generation) return;
            start ??= now;
            var fraction = progress + (now - start.Value).TotalMilliseconds / DurationMs;
            if (fraction >= 1 || !panel.IsEffectivelyVisible || panel.Bounds.Width <= 0)
            {
                Finish();
                return;
            }
            Position(panel.Bounds.Width, fraction);
            window.RequestAnimationFrame(Tick);
        }
    }

    internal void Position(double width, double progress)
    {
        _progress = progress;
        var eased = progress * progress * (3 - 2 * progress);
        _exit.X = -_direction * width * eased;
        _enter.X = _exit.X + _direction * width;
    }

    public void Detach(Control slot)
    {
        if (slot == _incoming || slot == _outgoing) Finish();
    }

    public void Finish()
    {
        if (_outgoing == null) return;
        ++_generation;
        _outgoing.IsVisible = false;
        _outgoing.RenderTransform = _incoming!.RenderTransform = null;
        _outgoing.IsHitTestVisible = true;
        _outgoing = _incoming = null;
    }
}
