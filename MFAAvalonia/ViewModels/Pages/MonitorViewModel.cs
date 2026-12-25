using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MFAAvalonia.Extensions.MaaFW;
using MFAAvalonia.Helper;
using System;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading;
using Avalonia.Threading;

namespace MFAAvalonia.ViewModels.Pages;

public partial class MonitorViewModel : ViewModelBase, IDisposable
{
    private const double BaseCardWidth = 360;
    private const double BaseCardHeight = 240;
    private const double MinCardScale = 0.6;
    private const double MaxCardScale = 1.8;
    private const double CardScaleStep = 0.1;

    public ObservableCollection<MonitorItemViewModel> Items { get; } = new();
    private readonly DispatcherTimer _timer;
    private int _attachedViews;
    private int _refreshPending;
    private bool _disposed;

    [ObservableProperty]
    private int _sortIndex;

    [ObservableProperty]
    private double _cardScale = 1.0;

    public double CardWidth => BaseCardWidth * CardScale;
    public double CardHeight => BaseCardHeight * CardScale;
    public string CardScaleText => $"{(int)Math.Round(CardScale * 100)}%";

    partial void OnSortIndexChanged(int value) => SortItems();
    partial void OnCardScaleChanged(double value)
    {
        OnPropertyChanged(nameof(CardWidth));
        OnPropertyChanged(nameof(CardHeight));
        OnPropertyChanged(nameof(CardScaleText));
    }

    public MonitorViewModel()
    {
        _timer = new DispatcherTimer
        {
            Interval = TimeSpan.FromSeconds(1.5)
        };
        _timer.Tick += (s, e) => UpdateAll();

        MaaProcessor.Processors.CollectionChanged += Processors_CollectionChanged;
        RefreshItems();
    }

    private void Processors_CollectionChanged(object? sender, System.Collections.Specialized.NotifyCollectionChangedEventArgs e)
    {
        RefreshItems();
    }

    private void RefreshItems()
    {
        // Multiple collection events can share one snapshot on the UI thread.
        if (Interlocked.Exchange(ref _refreshPending, 1) != 0)
            return;

        DispatcherHelper.PostOnMainThread(() =>
        {
            Interlocked.Exchange(ref _refreshPending, 0);
            if (_disposed) return;

            var processors = MaaProcessor.Processors.ToList();
            var missing = processors.ToHashSet();
            for (var i = Items.Count - 1; i >= 0; i--)
            {
                var item = Items[i];
                if (missing.Remove(item.Processor)) continue;
                item.Dispose();
                Items.RemoveAt(i);
            }

            // Preserve processor order when adding new cards.
            foreach (var processor in processors)
            {
                if (missing.Remove(processor))
                    Items.Add(new MonitorItemViewModel(processor, this));
            }

            SortItems();
        });
    }

    private void SortItems()
    {
        var sorted = SortIndex switch
        {
            1 => Items.OrderByDescending(i => i.IsRunning)
                .ThenByDescending(i => i.IsConnected).ToList(),
            2 => Items.OrderBy(i => i.Name, StringComparer.CurrentCulture).ToList(),
            3 => Items.OrderBy(i => i.CreatedAt).ToList(),
            _ => null
        };

        if (sorted == null) return;

        for (int i = 0; i < sorted.Count; i++)
        {
            if (ReferenceEquals(Items[i], sorted[i])) continue;
            var oldIndex = Items.IndexOf(sorted[i]);
            Items.Move(oldIndex, i);
        }
    }

    private void UpdateAll()
    {
        foreach(var item in Items)
            item.UpdateInfo();
    }

    internal void AttachMonitor()
    {
        if (_disposed || ++_attachedViews != 1) return;
        UpdateAll();
        SortItems();
        _timer.Start();
    }

    internal void DetachMonitor()
    {
        if (_attachedViews > 0 && --_attachedViews == 0)
            _timer.Stop();
    }

    [RelayCommand]
    private void ZoomIn()
    {
        var next = Math.Round(CardScale + CardScaleStep, 2);
        CardScale = Math.Clamp(next, MinCardScale, MaxCardScale);
    }

    [RelayCommand]
    private void ZoomOut()
    {
        var next = Math.Round(CardScale - CardScaleStep, 2);
        CardScale = Math.Clamp(next, MinCardScale, MaxCardScale);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _attachedViews = 0;
        _timer.Stop();
        MaaProcessor.Processors.CollectionChanged -= Processors_CollectionChanged;
        foreach(var item in Items) item.Dispose();
        Items.Clear();
        GC.SuppressFinalize(this);
    }
}
