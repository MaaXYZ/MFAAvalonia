using System;
using System.Threading;
using System.Threading.Tasks;

namespace MFAAvalonia.Extensions.MaaFW.Sessions;

/// <summary>Owns at most one dedicated preview, including an unpublished or retiring one.</summary>
internal sealed class ScreenshotSession<T>(Func<T, Task<bool>> retire, Action<Exception> report,
    TimeSpan retryDelay) where T : class
{
    // Also serializes publication of the pipelined frame with detachment.
    public object Gate { get; } = new();
    private Task<T?>? _initialization;
    private CancellationTokenSource? _cancel;
    private Task<bool> _retirement = Task.FromResult(true);
    private T? _failedRetirementValue;
    private long _retryAfter;
    private int _readers;
    private TaskCompletionSource? _idle;
    private bool _closed;
    private const int FailureLimit = 20;
    private int _consecutiveFailures;

    // Only terminal capture results count. Submission and in-flight polls are neutral.
    public bool RecordResult(bool succeeded)
    {
        lock (Gate)
        {
            if (!Available) return false;
            _consecutiveFailures = succeeded ? 0 : Math.Min(_consecutiveFailures + 1, FailureLimit);
            return _consecutiveFailures == FailureLimit;
        }
    }

    public void ResetFailures()
    {
        lock (Gate) _consecutiveFailures = 0;
    }

    private T? _current;
    public T? Current
    {
        get { lock (Gate) return _current; }
    }
    public bool HasDedicated
    {
        get { lock (Gate) return _initialization != null; }
    }

    public Task Start(Func<CancellationToken, Task<T?>> create, CancellationToken token)
    {
        lock (Gate)
        {
            if (_closed || token.IsCancellationRequested)
                return Task.CompletedTask;
            if (_retirement is { IsCompletedSuccessfully: true, Result: false }
                && _failedRetirementValue != null)
                return RetryThenStartAsync(Detach(), create, token);
            if (!Available || Environment.TickCount64 < _retryAfter)
                return Task.CompletedTask;
            if (_initialization != null) return _initialization;
            var owner = _cancel = CancellationTokenSource.CreateLinkedTokenSource(token);
            return _initialization = Task.Run(async () =>
            {
                T? result = null;
                try { result = await create(owner.Token).ConfigureAwait(false); }
                catch (OperationCanceledException) when (owner.IsCancellationRequested) { }
                catch (Exception error) { report(error); }
                lock (Gate)
                {
                    // Detach owns a late result through the captured initialization task.
                    if (!ReferenceEquals(_cancel, owner)) return result;
                    if (result != null && !owner.IsCancellationRequested)
                    {
                        _current = result;
                        return result;
                    }
                    if (result != null)
                    {
                        // Cancellation raced a successful native return. Transfer ownership
                        // exactly as for an explicit disconnect, including any active leases.
                        _ = Detach();
                        return result;
                    }
                    _retryAfter = Environment.TickCount64 + (long)retryDelay.TotalMilliseconds;
                    _cancel = null;
                    _initialization = null;
                    owner.Dispose();
                    return null;
                }
            });
        }
    }

    private bool Available => !_closed && _retirement is { IsCompletedSuccessfully: true, Result: true };

    private async Task RetryThenStartAsync(Task<bool> retirement,
        Func<CancellationToken, Task<T?>> create, CancellationToken token)
    {
        if (await retirement.ConfigureAwait(false) && !token.IsCancellationRequested)
            await Start(create, token).ConfigureAwait(false);
    }

    // A shared main controller can be borrowed, but is never released by this session.
    public Lease? Acquire(T? shared = null)
    {
        lock (Gate)
        {
            var value = shared ?? _current;
            if (!Available || value == null) return null;
            _readers++;
            return new Lease(this, value);
        }
    }

    internal sealed class Lease(ScreenshotSession<T> owner, T value) : IDisposable
    {
        private ScreenshotSession<T>? _owner = owner;
        public T Value { get; } = value;
        public void Dispose()
        {
            var session = Interlocked.Exchange(ref _owner, null);
            if (session == null) return;
            lock (session.Gate)
                if (--session._readers == 0) session._idle?.TrySetResult();
        }
    }

    public Task ReadersDrained { get; private set; } = Task.CompletedTask;

    public Task<bool> Detach(bool close = false)
    {
        lock (Gate)
        {
            _closed |= close;
            _consecutiveFailures = 0;
            if (_retirement is { IsCompleted: false }) return _retirement;
            if (_retirement is { IsCompletedSuccessfully: true, Result: true }
                && _failedRetirementValue == null && _initialization == null && _readers == 0)
                return _retirement;
            var retryValue = _retirement is { IsCompletedSuccessfully: true, Result: false }
                ? _failedRetirementValue : null;
            var pending = _initialization;
            var cancel = _cancel;
            _current = null;
            _initialization = null;
            _cancel = null;
            _retryAfter = 0;
            if (pending == null && retryValue == null && _readers == 0) return _retirement;
            _idle = _readers == 0 ? null : new(TaskCreationOptions.RunContinuationsAsynchronously);
            var readers = ReadersDrained = _idle?.Task ?? Task.CompletedTask;
            return _retirement = Task.Run(async () =>
            {
                try
                {
                    if (cancel != null) await cancel.CancelAsync().ConfigureAwait(false);
                }
                catch (Exception error) { report(error); }
                var value = retryValue ?? (pending == null ? null : await pending.ConfigureAwait(false));
                cancel?.Dispose();
                await readers.ConfigureAwait(false);
                var succeeded = value == null || await RetireAsync(value).ConfigureAwait(false);
                lock (Gate)
                {
                    _failedRetirementValue = succeeded ? null : value;
                }
                return succeeded;
            });
        }
    }

    private async Task<bool> RetireAsync(T value)
    {
        try { return await retire(value).ConfigureAwait(false); }
        catch (Exception error) { report(error); return false; }
    }
}
