using System;
using System.Collections.Generic;

namespace MFAAvalonia.Extensions.MaaFW.Sessions;

/// <summary>One handshake and its processes. A retired session is never reused.</summary>
internal sealed class AgentSession<T>(Predicate<T> stop) where T : class
{
    private enum Phase { Registering, Ready, Retired }

    private readonly object _gate = new();
    private readonly List<T> _contexts = [];
    private volatile Phase _phase;

    private bool _hasCreatedClient;

    public bool IsReady => _phase == Phase.Ready;

    public bool HasCreatedClient
    {
        get { lock (_gate) return _hasCreatedClient; }
    }

    public void MarkClientCreated()
    {
        lock (_gate) _hasCreatedClient = true;
    }

    public void Register(T context)
    {
        lock (_gate)
        {
            if (_phase != Phase.Registering)
                throw new InvalidOperationException("Agent registration is closed.");
            _contexts.Add(context);
        }
    }

    public bool TryActivate(Predicate<T> healthy)
    {
        lock (_gate)
        {
            if (_phase == Phase.Retired || _contexts.Count == 0 || !_contexts.TrueForAll(healthy))
                return false;
            _phase = Phase.Ready;
            return true;
        }
    }

    public bool TryInvalidate(T context, Predicate<T> current)
    {
        lock (_gate)
        {
            if (!IsReady || !_contexts.Exists(item => ReferenceEquals(item, context)) || !current(context))
                return false;
            _phase = Phase.Retired;
            return true;
        }
    }

    public void Detach()
    {
        lock (_gate) _phase = Phase.Retired;
    }

    public bool Stop()
    {
        Detach();
        // Exit callbacks only need the phase lock. Never hold it during a process wait.
        lock (_contexts)
        {
            _contexts.RemoveAll(stop);
            return _contexts.Count == 0;
        }
    }
}
