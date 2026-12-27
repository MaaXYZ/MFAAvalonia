using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Threading;
using System.Diagnostics;
using System.Globalization;
using MFAAvalonia.Helper;
using MFAAvalonia.LivePreview;
using System;

namespace MFAAvalonia.Views.UserControls;

/// <summary>Draws the latest frame on the window clock without replacing an Image.Source.</summary>
public sealed class LiveFrameSurface : Control
{
    public static readonly StyledProperty<CornerRadius> CornerRadiusProperty =
        Border.CornerRadiusProperty.AddOwner<LiveFrameSurface>();

    static LiveFrameSurface() => AffectsRender<LiveFrameSurface>(CornerRadiusProperty);

    public CornerRadius CornerRadius
    {
        get => GetValue(CornerRadiusProperty);
        set => SetValue(CornerRadiusProperty, value);
    }

    public static readonly StyledProperty<LiveFrameStream?> StreamProperty =
        AvaloniaProperty.Register<LiveFrameSurface, LiveFrameStream?>(nameof(Stream));

    public LiveFrameStream? Stream
    {
        get => GetValue(StreamProperty);
        set => SetValue(StreamProperty, value);
    }

    public static readonly StyledProperty<bool> PreviewReadyProperty =
        AvaloniaProperty.Register<LiveFrameSurface, bool>(nameof(PreviewReady), true);

    public bool PreviewReady
    {
        get => GetValue(PreviewReadyProperty);
        set => SetValue(PreviewReadyProperty, value);
    }

    private LiveFrameStream? _active;
    private bool _pageActive = true;

    internal void SetPageActive(bool active)
    {
        if (_pageActive == active) return;
        _pageActive = active;
        if (_window != null) Subscribe(active && PreviewReady ? Stream : null);
    }
    private TopLevel? _window;
    private bool _requested;
    private readonly DispatcherTimer _freshness = new() { Interval = TimeSpan.FromSeconds(1) };
    private long _lastFrame;
    private long _shownSeconds;
    private static readonly IBrush BadgeBackground = new SolidColorBrush(Color.FromArgb(216, 25, 29, 36));
    private static readonly IBrush PauseColor = new SolidColorBrush(Color.FromRgb(255, 196, 88));

    public LiveFrameSurface()
    {
        _freshness.Tick += (_, _) =>
        {
            var seconds = (long)Stopwatch.GetElapsedTime(_lastFrame).TotalSeconds;
            if (seconds < 4 || seconds == _shownSeconds) return;
            _shownSeconds = seconds;
            InvalidateVisual();
        };
    }

    private void OnPresented()
    {
        _lastFrame = Stopwatch.GetTimestamp();
        _shownSeconds = 0;
        if (_active?.Bitmap == null) _freshness.Stop();
        else if (!_freshness.IsEnabled) _freshness.Start();
        InvalidateVisual();
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _window = TopLevel.GetTopLevel(this);
        if (_pageActive && PreviewReady) Subscribe(Stream);
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        Subscribe(null);
        _window = null;
        _requested = false;
        base.OnDetachedFromVisualTree(e);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if ((change.Property == StreamProperty || change.Property == PreviewReadyProperty) && _pageActive && _window != null)
            Subscribe(PreviewReady ? Stream : null);
    }

    private void Subscribe(LiveFrameStream? stream)
    {
        if (_active != null)
        {
            _active.FrameAvailable -= RequestFrame;
            _active.Presented -= OnPresented;
        }
        _active = stream;
        if (stream != null)
        {
            stream.FrameAvailable += RequestFrame;
            stream.Presented += OnPresented;
            if (stream.HasPending) RequestFrame();
        }
        OnPresented();
    }

    private void RequestFrame()
    {
        if (_requested || _window == null) return;
        _requested = true;
        _window.RequestAnimationFrame(OnFrame);
    }

    private void OnFrame(TimeSpan timestamp)
    {
        _requested = false;
        try { _active?.Present(); }
        catch (Exception ex) { LoggerHelper.Warning($"Live frame presentation failed: {ex.Message}"); }
    }

    public override void Render(DrawingContext context)
    {
        if (_active?.Bitmap is not { } image || Bounds.Width <= 0 || Bounds.Height <= 0) return;
        var scale = Math.Min(Bounds.Width / image.Size.Width, Bounds.Height / image.Size.Height);
        var width = image.Size.Width * scale;
        var height = image.Size.Height * scale;
        var frame = new Rect((Bounds.Width - width) / 2, (Bounds.Height - height) / 2, width, height);
        using var clip = CornerRadius == default ? default : context.PushClip(new RoundedRect(frame, CornerRadius));
        context.DrawImage(image, frame);

        // The last good frame stays visible during capture interruptions.
        if (_shownSeconds == 0 || height < 40) return;
        var age = TimeSpan.FromSeconds(_shownSeconds);
        var label = age.TotalHours >= 1 ? $"{(int)age.TotalHours}:{age.Minutes:00}:{age.Seconds:00}" : $"{age.Minutes:00}:{age.Seconds:00}";
        var text = new FormattedText(label, CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
            Typeface.Default, 12, Brushes.White);
        var badgeWidth = Math.Ceiling(text.Width) + 32;
        if (width < badgeWidth + 16) return;
        var left = frame.Right - badgeWidth - 8;
        context.DrawRectangle(BadgeBackground, null, new Rect(left, frame.Y + 8, badgeWidth, 24), 6, 6);
        context.FillRectangle(PauseColor, new Rect(left + 8, frame.Y + 15, 3, 10));
        context.FillRectangle(PauseColor, new Rect(left + 14, frame.Y + 15, 3, 10));
        context.DrawText(text, new Point(left + 23, frame.Y + 20 - text.Height / 2));
    }
}
