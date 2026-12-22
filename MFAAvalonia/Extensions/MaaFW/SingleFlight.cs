using System;
using System.Threading.Tasks;

namespace MFAAvalonia.Extensions.MaaFW;

/// <summary>
/// 单飞（single-flight）：同一时刻只让一个调用者真正执行工厂，其余调用者共享同一次结果。
/// 工厂卡死时在途任务不会完成，后续调用者只是在等同一个任务，不会再堆积新的执行；
/// 调用方应带超时等待（例如 <see cref="Task.WaitAsync(TimeSpan)"/>），不会被拖死。
/// </summary>
public sealed class SingleFlight<T>
{
    private readonly object _lock = new();
    private Task<T>? _inFlight;

    /// <summary>返回在途任务；没有则启动一次新的执行。任务完成（含失败）后，下一次调用会重新执行。</summary>
    public Task<T> GetOrStart(Func<T> factory)
    {
        lock (_lock)
        {
            if (_inFlight is { IsCompleted: false } inFlight)
                return inFlight;

            var task = Task.Run(factory);
            // 等待者可能全部超时离开，这里兜底观察异常，避免留下未被观察的失败任务。
            _ = task.ContinueWith(static t => _ = t.Exception, TaskContinuationOptions.OnlyOnFaulted);
            _inFlight = task;
            return task;
        }
    }
}
