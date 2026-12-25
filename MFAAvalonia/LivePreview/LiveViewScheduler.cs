using System;
using System.Timers;

namespace MFAAvalonia.LivePreview;

internal enum LiveViewPoll { Idle, Normal, InFlight }

/// <summary>Serializes capture ticks without holding the lifecycle lock during native calls.</summary>
internal sealed class LiveViewScheduler : IDisposable
{
    private readonly object _gate = new();
    private readonly Timer _timer = new();
    private readonly Func<LiveViewPoll> _poll;
    private double _fps;
    private bool _busy;
    private bool _disposed;

    internal LiveViewScheduler(double fps, Func<LiveViewPoll> poll)
    {
        _fps = fps;
        _poll = poll;
        _timer.Elapsed += Tick;
    }

    internal static double NormalizeRate(double fps) => Math.Clamp(double.IsFinite(fps) ? fps : 30, 1, 120);

    internal static double Interval(double fps, LiveViewPoll state)
    {
        var period = 1000 / NormalizeRate(fps);
        return state switch
        {
            // An attached surface may be waiting for a connection or for preview to be enabled.
            LiveViewPoll.Idle => Math.Max(250, period),
            LiveViewPoll.InFlight => Math.Clamp(period / 4, 5, 25),
            _ => period
        };
    }

    internal void SetEnabled(bool enabled)
    {
        lock (_gate)
        {
            if (_disposed || _timer.Enabled == enabled) return;
            if (enabled) ApplyInterval(LiveViewPoll.Normal);
            _timer.Enabled = enabled;
        }
    }

    internal void SetRate(double fps)
    {
        lock (_gate)
        {
            if (_disposed) return;
            _fps = fps;
            ApplyInterval(LiveViewPoll.Normal);
        }
    }

    private void ApplyInterval(LiveViewPoll state)
    {
        var interval = Interval(_fps, state);
        if (Math.Abs(_timer.Interval - interval) > 0.01)
            _timer.Interval = interval;
    }

    private void Tick(object? sender, ElapsedEventArgs args)
    {
        lock (_gate)
        {
            if (_disposed || !_timer.Enabled || _busy) return;
            _busy = true;
        }
        var next = LiveViewPoll.Normal;
        try { next = _poll(); }
        finally
        {
            lock (_gate)
            {
                _busy = false;
                if (!_disposed && _timer.Enabled) ApplyInterval(next);
            }
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            _timer.Elapsed -= Tick;
            _timer.Dispose();
        }
    }
}
