using System;
using System.Threading;

namespace MFAAvalonia.Extensions.MaaFW;

/// <summary>
/// 「任务链启动中/运行中」的占用状态。占用以运行号表示：0 为空闲，非 0 为持有者的运行号。
/// 释放必须带上运行号，避免迟到的收尾清除另一轮的占用。
/// </summary>
public sealed class TaskRunGate
{
    public delegate void RunHandoff(Action callback);

    private readonly object _completionLock = new();
    private Action<RunHandoff>? _afterRun;
    private bool _handoffPending;
    private int _handoffThreadId;
    private long _ownerRunId;
    private long _nextRunId;

    /// <summary>持有者的运行号；0 表示空闲。</summary>
    public long ActiveRunId => Volatile.Read(ref _ownerRunId);

    public bool IsActive => ActiveRunId != 0;

    /// <summary>尝试占用；成功时 runId 为新分配的运行号。</summary>
    public bool TryBegin(out long runId)
    {
        lock (_completionLock)
        {
            runId = NextRunId();
            if (_handoffPending && _handoffThreadId != Environment.CurrentManagedThreadId)
                return false;
            return Interlocked.CompareExchange(ref _ownerRunId, runId, 0) == 0;
        }
    }

    public bool IsCurrent(long runId)
    {
        return runId != 0 && ActiveRunId == runId;
    }

    /// <summary>仅当 runId 仍是持有者时释放。</summary>
    public bool TryEnd(long runId)
    {
        Action<RunHandoff>? afterRun;
        lock (_completionLock)
        {
            if (runId == 0 || Interlocked.CompareExchange(ref _ownerRunId, 0, runId) != runId)
                return false;
            afterRun = _afterRun;
            _afterRun = null;
            _handoffPending = afterRun != null;
        }
        try
        {
            afterRun?.Invoke(InvokeHandoff);
        }
        catch
        {
            lock (_completionLock)
            {
                _handoffPending = false;
                _handoffThreadId = 0;
            }
            throw;
        }
        return true;
    }

    // A stop callback may itself request a new run. Never call it under the gate.
    public bool TryAfterRun(long runId, Action callback)
    {
        lock (_completionLock)
        {
            if (!IsCurrent(runId))
                return false;
            _afterRun += runHandoff => runHandoff(callback);
            return true;
        }
    }

    /// <summary>
    /// Registers a callback that may be dispatched asynchronously. Until it is invoked,
    /// other threads cannot claim the gate; the callback may claim it during the handoff.
    /// </summary>
    public bool TryAfterRunDeferred(long runId, Action<RunHandoff> callback)
    {
        lock (_completionLock)
        {
            if (!IsCurrent(runId))
                return false;
            _afterRun += callback;
            return true;
        }
    }

    private void InvokeHandoff(Action callback)
    {
        lock (_completionLock)
        {
            if (!_handoffPending || _handoffThreadId != 0)
                return;
            _handoffThreadId = Environment.CurrentManagedThreadId;
        }

        try
        {
            callback();
        }
        finally
        {
            lock (_completionLock)
            {
                _handoffThreadId = 0;
                _handoffPending = false;
            }
        }
    }

    private long NextRunId()
    {
        var runId = Interlocked.Increment(ref _nextRunId);
        // 0 保留给「空闲」
        return runId == 0 ? Interlocked.Increment(ref _nextRunId) : runId;
    }
}
