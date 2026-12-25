using System;
using System.Collections.Generic;

namespace MFAAvalonia.Helper;

/// <summary>One posted callback per burst. Yield between batches so rendering can run.</summary>
internal sealed class UiLogBatch<T>(Action<Action> post, Action<IReadOnlyList<T>> consume)
{
    private const int BatchSize = 32;
    private readonly Queue<T> _pending = new();
    private bool _scheduled;

    internal void Enqueue(T entry)
    {
        lock (_pending)
        {
            _pending.Enqueue(entry);
            if (_scheduled) return;
            _scheduled = true;
        }
        post(Drain);
    }

    private void Drain()
    {
        List<T> batch;
        lock (_pending)
        {
            var count = Math.Min(_pending.Count, BatchSize);
            batch = new List<T>(count);
            for (var i = 0; i < count; i++) batch.Add(_pending.Dequeue());
        }
        try { consume(batch); }
        finally
        {
            bool more;
            lock (_pending) more = _scheduled = _pending.Count != 0;
            if (more) post(Drain);
        }
    }
}
