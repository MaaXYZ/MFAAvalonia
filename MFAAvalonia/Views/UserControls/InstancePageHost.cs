using Avalonia.Controls;
using System;
using System.Collections.Generic;

namespace MFAAvalonia.Views.UserControls;

internal sealed class InstancePageHost<T>(Panel panel, Func<T, Control> create, Action<Control, bool> activate)
    where T : class
{
    // Most recently used first. A page slot owns visibility, leaving the child layout intact.
    internal const int Capacity = 4;
    private sealed record Page(T Key, Decorator Slot);
    private readonly List<Page> _recent = new(Capacity);
    private Page? _current;
    private readonly InstanceSwitchFeedback _motion = new();
    public bool IsTransitioning => _motion.IsRunning;
    public void FinishTransition() => _motion.Finish();
    public T? Current => _current?.Key;

    public bool HasRoom => _recent.Count < Capacity;

    // Never evict a visited page for speculative work. Keep the slot collapsed so the
    // preview and input stay inactive, but prime the child at the actual viewport size.
    public bool TryPrepare(T key)
    {
        var size = panel.Bounds.Size;
        if (!HasRoom || size.Width <= 0 || size.Height <= 0 ||
            _recent.Exists(page => ReferenceEquals(page.Key, key))) return false;

        var view = create(key);
        activate(view, false);
        var slot = new Decorator { IsVisible = false, Child = view };
        panel.Children.Add(slot);
        try
        {
            view.Measure(size);
            view.Arrange(new Avalonia.Rect(size));
            _recent.Add(new Page(key, slot));
            return true;
        }
        catch
        {
            panel.Children.Remove(slot);
            throw;
        }
    }

    public Control Show(T key, int direction = 0)
    {
        if (ReferenceEquals(Current, key)) return _current!.Slot;
        var index = _recent.FindIndex(page => ReferenceEquals(page.Key, key));
        var next = index >= 0 ? _recent[index] : new Page(key, new Decorator { Child = create(key) });
        if (index >= 0) _recent.RemoveAt(index);
        else if (_recent.Count == Capacity) RemoveAt(_recent.Count - 1);

        var previous = _current?.Slot;
        if (previous != null) activate(previous.Child!, false);
        _recent.Insert(0, next);
        _current = next;
        next.Slot.IsVisible = true;
        activate(next.Slot.Child!, true);
        if (index < 0) panel.Children.Add(next.Slot);
        if (previous != null) _motion.Switch(panel, previous, next.Slot, direction);
        return next.Slot;
    }

    public void Prune(Predicate<T> keep)
    {
        for (var i = _recent.Count - 1; i >= 0; --i)
            if (!keep(_recent[i].Key)) RemoveAt(i);
    }

    private void RemoveAt(int index)
    {
        var page = _recent[index];
        _motion.Detach(page.Slot);
        _recent.RemoveAt(index);
        if (_current == page)
        {
            _current = null;
            activate(page.Slot.Child!, false);
        }
        panel.Children.Remove(page.Slot);
    }
}
