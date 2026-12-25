using Avalonia.Animation;
using Avalonia.Animation.Easings;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Styling;
using MFAAvalonia.Helper;
using System;
using System.Threading;
using System.Threading.Tasks;

namespace MFAAvalonia.Views.UserControls;

// Animate only the incoming host. Never keep two task pages (or live previews) attached.
internal sealed class InstanceSwitchFeedback(ContentControl content, Border badge, TextBlock number)
{
    private string? _currentId;
    private int _index;
    private CancellationTokenSource? _playing;

    internal void Reset()
    {
        _currentId = null;
        _playing?.Cancel();
        badge.IsVisible = false;
    }

    internal void Select(string id, int index)
    {
        if (index < 0) return;
        var previous = _currentId;
        var direction = Math.Sign(index - _index);
        _currentId = id;
        _index = index;
        if (previous == null || previous == id) return;

        _playing?.Cancel();
        number.Text = $"#{index + 1}";
        _ = PlayAsync(direction);
    }

    private async Task PlayAsync(int direction)
    {
        using var playback = new CancellationTokenSource();
        _playing = playback;
        badge.IsVisible = true;
        try
        {
            var enter = new Animation
            {
                Duration = TimeSpan.FromMilliseconds(180),
                Easing = new CubicEaseOut(),
                Children =
                {
                    Frame(0, 0.65, 12d * direction),
                    Frame(1, 1, 0)
                }
            };
            var confirm = new Animation
            {
                Duration = TimeSpan.FromMilliseconds(1050),
                Children = { Frame(0, 0), Frame(0.12, 1), Frame(0.75, 1), Frame(1, 0) }
            };
            await Task.WhenAll(enter.RunAsync(content, playback.Token), confirm.RunAsync(badge, playback.Token));
        }
        catch (OperationCanceledException) when (playback.IsCancellationRequested) { }
        catch (Exception ex) { LoggerHelper.Error("Instance switch animation failed", ex); }
        finally
        {
            if (ReferenceEquals(_playing, playback))
            {
                badge.IsVisible = false;
                _playing = null;
            }
        }
    }

    private static KeyFrame Frame(double cue, double opacity, double? offset = null)
    {
        var frame = new KeyFrame { Cue = new Cue(cue), Setters = { new Setter(Control.OpacityProperty, opacity) } };
        if (offset.HasValue) frame.Setters.Add(new Setter(TranslateTransform.XProperty, offset.Value));
        return frame;
    }
}
