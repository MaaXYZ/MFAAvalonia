using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace MFAAvalonia.Extensions.MaaFW;

/// <summary>
/// How a single Agent output-pipe reader finished. Kept explicit so shutdown diagnostics can
/// tell EOF (all output delivered), cancellation (forced stop path), a stream fault, and a
/// drain timeout apart instead of reporting one generic "reader stopped".
/// </summary>
internal enum AgentStreamEndKind
{
    /// <summary>The pipe reached its end; every byte the process wrote has been read.</summary>
    Eof,

    /// <summary>The reader token was cancelled before the pipe closed.</summary>
    Canceled,

    /// <summary>The stream threw (process disposed underneath, OS error, ...).</summary>
    Faulted,

    /// <summary>The reader task had not finished when the drain window closed.</summary>
    Pending,
}

internal readonly record struct AgentStreamReadResult(AgentStreamEndKind Kind, Exception? Error = null);

/// <summary>
/// Bounded drain outcome: the per-reader results plus whether the first window elapsed and a
/// forced cancellation was required. TimedOut distinguishes a shutdown that closed cleanly at EOF
/// from one where a lingering write handle (e.g. an orphan grandchild) had to be cut short.
/// </summary>
internal readonly record struct AgentDrainOutcome(IReadOnlyList<AgentStreamReadResult> Results, bool TimedOut);

/// <summary>
/// Why a single Agent process exit is being logged. The labels keep the cases the host must never
/// conflate distinct: a crash observed by the Exited handler, a process that died during the
/// startup handshake, a host-initiated stop that actually killed a live process, and a stop
/// request that found the process already gone (whose exit was NOT caused by the host).
/// </summary>
internal enum AgentExitReason
{
    /// <summary>The Exited handler saw the process die while no stop was in progress.</summary>
    Natural,

    /// <summary>The process exited before/while the LinkStart handshake completed.</summary>
    StartupFailure,

    /// <summary>The host stop path killed a still-running process.</summary>
    HostStopped,

    /// <summary>The host stop path found the process already exited; the exit itself was not voluntary.</summary>
    AlreadyExitedAtStop,
}

internal static class AgentExitReasonExtensions
{
    /// <summary>Chinese log label; every value maps to a distinct wording.</summary>
    internal static string ToLogLabel(this AgentExitReason reason) => reason switch
    {
        AgentExitReason.Natural => "自然退出",
        AgentExitReason.StartupFailure => "启动期退出（握手未完成）",
        AgentExitReason.HostStopped => "主动停止",
        AgentExitReason.AlreadyExitedAtStop => "停止请求时进程已退出",
        _ => "退出",
    };
}

/// <summary>
/// One-shot gate for the per-process exit log. Both the Exited handler and the stop path may
/// observe the same exit (and a stop racing a natural death can hit both labels), so exactly the
/// first caller logs and later callers stay silent. A fresh instance exists per AgentContext, and
/// a context is created per launch, so restarts still log for the new process.
/// </summary>
internal sealed class AgentExitLogGate
{
    private int _logged;

    /// <summary>Returns true for exactly one caller; everyone else sees false.</summary>
    public bool TryBeginLog() => Interlocked.Exchange(ref _logged, 1) == 0;
}

/// <summary>
/// The cancellation token source and reader tasks spawned for one process launch. Ownership is
/// handed over atomically through <see cref="AgentPipelineSlot.Take"/>: whichever shutdown path
/// takes the pipeline is the only one allowed to cancel, drain, and release it, so the Exited
/// handler and StopProcess can never clean the same resources twice.
/// </summary>
internal sealed class AgentReaderPipeline(CancellationTokenSource cts, Task<AgentStreamReadResult>[] tasks)
{
    public CancellationTokenSource Cts { get; } = cts;
    public Task<AgentStreamReadResult>[] Tasks { get; } = tasks;

    public void CancelNow()
    {
        try { Cts.Cancel(); }
        catch (ObjectDisposedException) { }
    }

    public void Release()
    {
        try { Cts.Dispose(); }
        catch (ObjectDisposedException) { }
    }
}

/// <summary>
/// One ownership slot per AgentContext holding the current launch's reader pipeline. The gate is
/// only ever taken for the pointer swap — never while waiting on reader tasks — so a shutdown
/// waiting for readers cannot block a reader callback.
/// </summary>
internal sealed class AgentPipelineSlot
{
    private readonly Lock _gate = new();
    private AgentReaderPipeline? _pipeline;

    /// <summary>Atomically removes and returns the current pipeline, or null if already taken.</summary>
    public AgentReaderPipeline? Take()
    {
        lock (_gate)
        {
            var taken = _pipeline;
            _pipeline = null;
            return taken;
        }
    }

    /// <summary>
    /// Installs a new pipeline. A predecessor could only still be in the slot if its owning
    /// process was replaced without a confirmed stop; cancel it so its readers flush and exit
    /// instead of lingering on a dead launch, then release.
    /// </summary>
    public void Attach(AgentReaderPipeline pipeline)
    {
        AgentReaderPipeline? stale;
        lock (_gate)
        {
            stale = _pipeline;
            _pipeline = pipeline;
        }
        if (stale != null)
        {
            stale.CancelNow();
            stale.Release();
        }
    }
}

/// <summary>
/// Byte-level line reader for Agent child-process pipes plus the bounded drain helper used when
/// a process stops. Deliberately BCL-only (no logging/UI/native bindings) so Core.Tests can
/// compile this file directly and drive it with real processes and fake streams.
/// </summary>
internal static class AgentStreamReader
{
    /// <summary>Default window to wait for readers to reach EOF once the process is gone.</summary>
    internal static readonly TimeSpan DefaultDrain = TimeSpan.FromSeconds(3);

    /// <summary>Extra grace after a forced cancellation before the drain gives up on a reader.</summary>
    internal const int CancelGraceMs = 1000;


    private static readonly Encoding Utf8Strict = new UTF8Encoding(false, true);
    private static readonly Regex UnicodeSurrogatePairRegex = new(
        @"\\u([dD][89abAB][0-9a-fA-F]{2})\\u([dD][cdefCDEF][0-9a-fA-F]{2})",
        RegexOptions.Compiled);
    private static readonly Regex UnicodeEscapeRegex = new(
        @"\\u([0-9a-fA-F]{4})",
        RegexOptions.Compiled);
    private static readonly Lazy<Encoding> GbkEncoding = new(() =>
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        return Encoding.GetEncoding(936);
    });
    private static readonly Lazy<Encoding> Gb18030Encoding = new(() =>
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        return Encoding.GetEncoding(54936);
    });
    private static readonly Lazy<Encoding> Big5Encoding = new(() =>
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        return Encoding.GetEncoding(950);
    });

    /// <summary>
    /// Reads <paramref name="stream"/> line by line until EOF, cancellation, or a stream fault,
    /// delivering every complete line — and a trailing partial line — to <paramref name="onLine"/>.
    /// Never throws: the completion kind and fault are returned as an
    /// <see cref="AgentStreamReadResult"/> so shutdown can wait on the task and log why it ended.
    /// </summary>
    internal static async Task<AgentStreamReadResult> ReadProcessStreamAsync(
        Stream stream,
        Action<string> onLine,
        CancellationToken token)
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        var readBuffer = new byte[4096];
        var lineBuffer = new List<byte>();

        try
        {
            while (!token.IsCancellationRequested)
            {
                int bytesRead;
                try
                {
                    bytesRead = await stream.ReadAsync(readBuffer.AsMemory(0, readBuffer.Length), token);
                }
                catch (OperationCanceledException)
                {
                    FlushLine(lineBuffer, onLine);
                    return new AgentStreamReadResult(AgentStreamEndKind.Canceled);
                }
                if (bytesRead <= 0) break;

                for (int i = 0; i < bytesRead; i++)
                {
                    var value = readBuffer[i];
                    if (value == (byte)'\n')
                    {
                        if (lineBuffer.Count > 0 && lineBuffer[^1] == (byte)'\r')
                            lineBuffer.RemoveAt(lineBuffer.Count - 1);
                        onLine(lineBuffer.Count > 0 ? DecodeProcessLine(lineBuffer.ToArray()) : string.Empty);
                        lineBuffer.Clear();
                    }
                    else
                    {
                        lineBuffer.Add(value);
                    }
                }
            }

            // A cancelled token seen at the loop head (not during a read) still ends as a
            // cancellation, so shutdown reporting cannot confuse it with a real EOF.
            if (token.IsCancellationRequested)
            {
                FlushLine(lineBuffer, onLine);
                return new AgentStreamReadResult(AgentStreamEndKind.Canceled);
            }

            FlushLine(lineBuffer, onLine);
            return new AgentStreamReadResult(AgentStreamEndKind.Eof);
        }
        catch (Exception ex)
        {
            // Preserve whatever was already buffered before reporting the fault.
            FlushLine(lineBuffer, onLine);
            return new AgentStreamReadResult(AgentStreamEndKind.Faulted, ex.GetBaseException());
        }
    }

    /// <summary>
    /// Boundedly waits for the pipeline's reader tasks. The process must already be killed/exited
    /// so the pipes close and readers reach EOF naturally. If they do not finish within
    /// <paramref name="timeout"/>, the token is cancelled once and a further grace window is
    /// granted; readers still pending then are reported (TimedOut / Pending), never dropped.
    /// Safe to call from the UI thread because a reader never blocks on the UI: it reads a pipe
    /// and posts lines with Dispatcher.Post. This must be called WITHOUT holding any lock a reader
    /// callback could take, which is why it takes the pipeline out of the slot first.
    /// </summary>
    internal static AgentDrainOutcome Drain(AgentReaderPipeline pipeline, TimeSpan timeout)
    {
        var tasks = pipeline.Tasks;
        if (tasks is not { Length: > 0 })
            return new AgentDrainOutcome(Array.Empty<AgentStreamReadResult>(), TimedOut: false);

        var whenAll = Task.WhenAll(tasks);
        // Readers never throw by contract, but an observed-exception sink keeps a faulted task
        // from surfacing as an unobserved TaskScheduler exception if that ever changes.
        _ = whenAll.ContinueWith(t => _ = t.Exception, TaskContinuationOptions.OnlyOnFaulted);

        var timedOut = false;
        if (!whenAll.Wait(timeout))
        {
            timedOut = true;
            pipeline.CancelNow();
            _ = whenAll.Wait(TimeSpan.FromMilliseconds(CancelGraceMs));
        }

        var results = new AgentStreamReadResult[tasks.Length];
        for (var i = 0; i < tasks.Length; i++)
        {
            var task = tasks[i];
            results[i] = task switch
            {
                { IsFaulted: true } => new AgentStreamReadResult(
                    AgentStreamEndKind.Faulted, task.Exception?.GetBaseException()),
                { IsCanceled: true } => new AgentStreamReadResult(AgentStreamEndKind.Canceled),
                { IsCompleted: true } => task.Result,
                _ => new AgentStreamReadResult(AgentStreamEndKind.Pending),
            };
        }

        return new AgentDrainOutcome(results, timedOut);
    }

    private static void FlushLine(List<byte> lineBuffer, Action<string> onLine)
    {
        if (lineBuffer.Count > 0)
            onLine(DecodeProcessLine(lineBuffer.ToArray()));
        lineBuffer.Clear();
    }

    internal static string DecodeProcessLine(byte[] buffer)
    {
        try { return Utf8Strict.GetString(buffer); }
        catch (DecoderFallbackException) { }
        try { return Gb18030Encoding.Value.GetString(buffer); }
        catch (DecoderFallbackException) { }
        try { return GbkEncoding.Value.GetString(buffer); }
        catch (DecoderFallbackException) { }
        return Big5Encoding.Value.GetString(buffer);
    }

    /// <summary>
    /// Summarises reader outcomes for one shutdown, or null when every reader closed cleanly at
    /// EOF so nothing extra gets logged.
    /// </summary>
    internal static string? DescribeDrain(IReadOnlyList<AgentStreamReadResult> results)
    {
        if (results.Count == 0)
            return null;

        var eof = results.Count(r => r.Kind == AgentStreamEndKind.Eof);
        if (eof == results.Count)
            return null;

        var parts = new List<string>();
        void Add(AgentStreamEndKind kind, string label)
        {
            var hits = results.Where(r => r.Kind == kind).ToList();
            if (hits.Count == 0) return;
            var errors = hits.Where(r => r.Error != null)
                .Select(r => r.Error!.Message)
                .Distinct()
                .ToList();
            parts.Add(errors.Count > 0
                ? $"{label} {hits.Count}（{string.Join("; ", errors)}）"
                : $"{label} {hits.Count}");
        }

        Add(AgentStreamEndKind.Canceled, "读取被取消");
        Add(AgentStreamEndKind.Faulted, "读取异常");
        Add(AgentStreamEndKind.Pending, "读取超时未结束");
        if (eof > 0)
            parts.Add($"正常读到 EOF {eof}");
        return string.Join("，", parts);
    }

    /// <summary>
    /// Exit reason for a natural death seen by the Exited handler: a running-Agent crash once the
    /// handshake completed, otherwise a startup failure.
    /// </summary>
    internal static AgentExitReason ClassifyNaturalExit(bool handshaked) =>
        handshaked ? AgentExitReason.Natural : AgentExitReason.StartupFailure;

    /// <summary>
    /// Exit reason for the active-stop path. Before a completed handshake every exit is a startup
    /// failure — including the kill the LinkStart retry performs on its own hung process, which
    /// must not be misread as a voluntary stop of a working Agent. After a successful handshake,
    /// a stop that killed a live process is a genuine host stop, while finding the process already
    /// exited means the exit was the Agent's own (the gate usually already logged it as natural).
    /// </summary>
    internal static AgentExitReason ClassifyStopPathExit(bool handshaked, bool killedLiveProcess) =>
        !handshaked
            ? AgentExitReason.StartupFailure
            : killedLiveProcess ? AgentExitReason.HostStopped : AgentExitReason.AlreadyExitedAtStop;

    /// <summary>
    /// Formats a raw exit code, appending a platform-based signal inference that is explicitly
    /// marked as an inference. POSIX exit codes above 128 conventionally mean 128+signal; code
    /// 132 therefore suggests SIGILL but does not prove it (faulthandler output is the proof).
    /// Windows exit codes are NTSTATUS values and get no inference here.
    /// </summary>
    internal static string FormatExitCode(int? exitCode, bool isPosix)
    {
        if (exitCode == null)
            return "退出码：不可读取";
        if (exitCode == 0)
            return "退出码：0";

        if (isPosix && exitCode is > 128 and < 160)
        {
            var signal = exitCode.Value - 128;
            var name = signal switch
            {
                4 => "SIGILL",
                5 => "SIGTRAP",
                6 => "SIGABRT",
                8 => "SIGFPE",
                9 => "SIGKILL",
                11 => "SIGSEGV",
                13 => "SIGPIPE",
                15 => "SIGTERM",
                _ => null,
            };
            return name == null
                ? $"退出码：{exitCode}（推断信号 {signal}，仅为推断）"
                : $"退出码：{exitCode}（推断信号 {signal}={name}，仅为推断）";
        }

        return $"退出码：{exitCode}";
    }
}
