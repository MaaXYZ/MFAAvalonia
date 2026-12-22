using System;
using System.Threading;

namespace MFAAvalonia.Extensions.MaaFW;

/// <summary>
/// 「任务链启动中/运行中」的占用状态。占用以运行号表示：0 为空闲，非 0 为持有者的运行号。
/// 释放必须带上运行号，避免迟到的收尾清除另一轮的占用。
/// </summary>
public sealed class TaskRunGate
{
    private readonly object _completionLock = new();
    private Action? _afterRun;
    private long _ownerRunId;
    private long _nextRunId;

    /// <summary>持有者的运行号；0 表示空闲。</summary>
    public long ActiveRunId => Volatile.Read(ref _ownerRunId);

    public bool IsActive => ActiveRunId != 0;

    /// <summary>尝试占用；成功时 runId 为新分配的运行号。</summary>
    public bool TryBegin(out long runId)
    {
        runId = NextRunId();
        return Interlocked.CompareExchange(ref _ownerRunId, runId, 0) == 0;
    }

    public bool IsCurrent(long runId)
    {
        return runId != 0 && ActiveRunId == runId;
    }

    /// <summary>仅当 runId 仍是持有者时释放。</summary>
    public bool TryEnd(long runId)
    {
        Action? afterRun;
        lock (_completionLock)
        {
            if (runId == 0 || Interlocked.CompareExchange(ref _ownerRunId, 0, runId) != runId)
                return false;
            afterRun = _afterRun;
            _afterRun = null;
        }
        afterRun?.Invoke();
        return true;
    }

    // A stop callback may itself request a new run. Never call it under the gate.
    public bool TryAfterRun(long runId, Action callback)
    {
        lock (_completionLock)
        {
            if (!IsCurrent(runId))
                return false;
            _afterRun += callback;
            return true;
        }
    }

    private long NextRunId()
    {
        var runId = Interlocked.Increment(ref _nextRunId);
        // 0 保留给「空闲」
        return runId == 0 ? Interlocked.Increment(ref _nextRunId) : runId;
    }
}
