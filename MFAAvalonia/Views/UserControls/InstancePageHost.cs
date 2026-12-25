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
    public T? Current => _current?.Key;

    public void Show(T key)
    {
        if (ReferenceEquals(Current, key)) return;
        var index = _recent.FindIndex(page => ReferenceEquals(page.Key, key));
        var next = index >= 0 ? _recent[index] : new Page(key, new Decorator { Child = create(key) });
        if (index >= 0) _recent.RemoveAt(index);
        else if (_recent.Count == Capacity) RemoveAt(_recent.Count - 1);

        if (_current != null)
        {
            _current.Slot.IsVisible = false;
            activate(_current.Slot.Child!, false);
        }
        _recent.Insert(0, next);
        _current = next;
        next.Slot.IsVisible = true;
        activate(next.Slot.Child!, true);
        if (index < 0) panel.Children.Add(next.Slot);
    }

    public void Prune(Predicate<T> keep)
    {
        for (var i = _recent.Count - 1; i >= 0; --i)
            if (!keep(_recent[i].Key)) RemoveAt(i);
    }

    private void RemoveAt(int index)
    {
        var page = _recent[index];
        _recent.RemoveAt(index);
        if (_current == page)
        {
            _current = null;
            activate(page.Slot.Child!, false);
        }
        panel.Children.Remove(page.Slot);
    }
}
