using System;
using System.Collections.Generic;

namespace MFAAvalonia.Extensions.MaaFW;

/// <summary>One handshake and its processes. A retired session is never reused.</summary>
internal sealed class AgentSession<T>(Func<List<T>, bool> stop) where T : class
{
    private readonly object _state = new();
    private readonly List<T> _contexts = [];
    private volatile bool _ready;
    private bool _retired;
    private bool _stopConfirmed = true;

    public bool IsReady => _ready;

    public void Register(T context)
    {
        lock (_state)
        {
            if (_retired || _ready)
                throw new InvalidOperationException("Agent registration is closed.");
            _contexts.Add(context);
        }
    }

    public bool TryActivate(Predicate<T> healthy)
    {
        lock (_state)
        {
            if (_retired || _contexts.Count == 0 || !_contexts.TrueForAll(healthy))
                return false;
            _ready = true;
            return true;
        }
    }

    public bool TryInvalidate(T context, Predicate<T> current)
    {
        lock (_state)
        {
            if (!_ready || !_contexts.Exists(item => ReferenceEquals(item, context)) || !current(context))
                return false;
            _ready = false;
            _retired = true;
            return true;
        }
    }

    public void Detach()
    {
        lock (_state)
        {
            _ready = false;
            _retired = true;
        }
    }

    public bool Stop()
    {
        Detach();
        // The stop delegate removes exited processes and retains failed ones for retry.
        // No state lock during process waits: exit callbacks can run on a different thread.
        lock (_contexts)
        {
            // A platform session can fail to dispose without leaving a retryable process.
            // An empty list alone is not proof of a successful shutdown.
            if (_contexts.Count != 0)
                _stopConfirmed = stop(_contexts);
            return _stopConfirmed;
        }
    }
}
