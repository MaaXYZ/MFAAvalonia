using System;
using System.Threading.Tasks;

namespace MFAAvalonia.Extensions.MaaFW.Sessions;

/// <summary>
/// One native connection. Stop is reusable across runs; retirement permanently closes
/// admission. A caller's timeout never cancels the worker or transfers its ownership.
/// </summary>
internal sealed class MainTaskerSession<T>(T tasker, Func<T, bool> stop, Action<T> release,
    Task? pendingLink = null)
    where T : class
{
    private readonly object _gate = new();
    private Task<bool>? _stop;
    private Task<bool>? _retirement;

    public T Tasker => tasker;

    public Task<bool> StopAsync()
    {
        lock (_gate)
        {
            if (_retirement != null)
                return _retirement;
            return StopCore();
        }
    }

    private Task<bool> StopCore()
    {
        if (_stop is not { IsCompleted: false })
            _stop = Task.Run(async () =>
            {
                // Cancellation of the managed wait does not interrupt native LinkStart.
                // Its result is irrelevant for retirement, but its lifetime is not.
                if (pendingLink != null)
                    await pendingLink.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
                return stop(tasker);
            });
        return _stop;
    }

    public Task<bool> RetireAsync(Task? readers = null)
    {
        lock (_gate)
        {
            // Only a confirmed stop failure can be retried. Never replay a partial release.
            if (_retirement == null || _retirement is { IsCompletedSuccessfully: true, Result: false })
            {
                var stopped = StopCore();
                _retirement = Task.Run(async () =>
                {
                    if (!await stopped.ConfigureAwait(false))
                        return false;
                    if (readers != null) await readers.ConfigureAwait(false);
                    release(tasker);
                    return true;
                });
            }
            return _retirement;
        }
    }
}
