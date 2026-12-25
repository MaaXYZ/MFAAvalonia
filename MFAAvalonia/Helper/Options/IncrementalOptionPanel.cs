using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;
using System;
using System.Collections.Generic;
using System.Diagnostics;

namespace MFAAvalonia.Helper;

// A cached desktop panel owns its unfinished rows. Detached panels do not keep posting work.
internal sealed class IncrementalOptionPanel : StackPanel
{
    private const int BatchSize = 4;
    private readonly Queue<Action> _remaining = new();
    private bool _posted;

    public IncrementalOptionPanel() => Loaded += (_, _) => Schedule();

    internal static void AddRow(Panel panel, Action build)
    {
        if (panel is not IncrementalOptionPanel target || target.Children.Count < BatchSize)
        {
            build();
            return;
        }
        target._remaining.Enqueue(build);
        target.Schedule();
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == IsVisibleProperty && IsVisible) Schedule();
    }

    private void Schedule()
    {
        if (_posted || !IsLoaded || !IsVisible || _remaining.Count == 0) return;
        _posted = true;
        Dispatcher.UIThread.Post(BuildBatch, DispatcherPriority.Background);
    }

    private void BuildBatch()
    {
        _posted = false;
        var start = Stopwatch.GetTimestamp();
        for (var i = 0; i < BatchSize && IsLoaded && IsVisible && _remaining.TryDequeue(out var build); i++)
        {
            build();
            if (Stopwatch.GetElapsedTime(start).TotalMilliseconds >= 4) break;
        }
        Schedule();
    }
}
