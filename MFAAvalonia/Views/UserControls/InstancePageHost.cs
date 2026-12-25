using Avalonia.Controls;
using System;

namespace MFAAvalonia.Views.UserControls;

// Keep only the most recent pair attached. Switching back does not reparent either page.
internal sealed class InstancePageHost<T>(Panel panel, Func<T, Control> create, Action<Control, bool> activate)
    where T : class
{
    private sealed record Page(T Key, Control View);
    private Page? _current;
    private Page? _previous;
    public T? Current => _current?.Key;

    public void Show(T key)
    {
        if (ReferenceEquals(Current, key)) return;
        var reuse = ReferenceEquals(_previous?.Key, key);
        var next = reuse ? _previous! : new Page(key, create(key));
        if (!reuse && _previous != null) panel.Children.Remove(_previous.View);
        _previous = _current;
        _current = next;
        if (_previous != null)
        {
            _previous.View.IsVisible = false;
            activate(_previous.View, false);
        }
        next.View.IsVisible = true;
        activate(next.View, true);
        if (!reuse) panel.Children.Add(next.View);
    }

    public void Prune(Predicate<T> keep)
    {
        if (_previous != null && !keep(_previous.Key))
        {
            panel.Children.Remove(_previous.View);
            _previous = null;
        }
        if (_current != null && !keep(_current.Key))
        {
            panel.Children.Remove(_current.View);
            _current = null;
        }
    }
}
