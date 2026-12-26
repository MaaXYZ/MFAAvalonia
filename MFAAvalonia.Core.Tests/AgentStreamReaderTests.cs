using MFAAvalonia.Extensions.MaaFW;
using System;
using System.Buffers;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace MFAAvalonia.Core.Tests;

/// <summary>
/// Covers the Agent stdout/stderr reader lifecycle: EOF delivery (including trailing partial
/// lines and buffered tail after the process dies), kill-then-drain on a voluntary stop, bounded
/// drain with forced-cancel timeout fallback, take-once pipeline ownership between the natural
/// Exited path and the stop path, and cross-session independence. Real-process cases launch
/// Python (skipped when absent) exactly the way AgentHelper.StartProcess wires the pipes.
/// </summary>
public class AgentStreamReaderTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), $"mfa-reader-{Guid.NewGuid():N}");

    public AgentStreamReaderTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    // -------------------------------------------------------------------------------------
    // Fake-stream level: end kinds and line delivery.
    // -------------------------------------------------------------------------------------

    private sealed class ChunkStream : Stream
    {
        private readonly Queue<byte[]> _chunks = new();
        private readonly int? _blockAfter;
        private byte[]? _current;
        private int _pos;
        private int _delivered;

        public ChunkStream(IEnumerable<byte[]> chunks, int? blockAfter = null)
        {
            foreach (var c in chunks) _chunks.Enqueue(c);
            _blockAfter = blockAfter;
        }

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => 0;
        public override long Position { get; set; }
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override int Read(byte[] buffer, int offset, int count) =>
            ReadSync(buffer.AsMemory(offset, count), CancellationToken.None).GetAwaiter().GetResult();

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            await Task.Yield();
            if (_blockAfter != null && _delivered >= _blockAfter.Value)
            {
                // Block like an open pipe whose writer never closes, until cancelled.
                var tcs = new TaskCompletionSource<int>();
                using var reg = cancellationToken.Register(static s =>
                    ((TaskCompletionSource<int>)s!).TrySetCanceled(), tcs);
                return await tcs.Task;
            }
            return await ReadSync(buffer, cancellationToken);
        }

        private ValueTask<int> ReadSync(Memory<byte> buffer, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            if (_current == null || _pos >= _current.Length)
            {
                if (_chunks.Count == 0) return ValueTask.FromResult(0); // EOF
                _current = _chunks.Dequeue();
                _delivered++;
                _pos = 0;
            }
            var n = Math.Min(buffer.Length, _current.Length - _pos);
            _current.AsMemory(_pos, n).CopyTo(buffer);
            _pos += n;
            return ValueTask.FromResult(n);
        }
    }

    private static byte[] B(string s) => Encoding.UTF8.GetBytes(s);

    private static (List<string> Lines, AgentStreamReadResult Result) ReadAll(Stream stream, CancellationToken token = default)
    {
        var lines = new List<string>();
        var result = AgentStreamReader.ReadProcessStreamAsync(stream, lines.Add, token).GetAwaiter().GetResult();
        return (lines, result);
    }

    [Fact]
    public void ReaderDeliversEveryLineAndStopsAtEof()
    {
        var (lines, result) = ReadAll(new ChunkStream([B("a\nb\r\nc\n")]));
        Assert.Equal(["a", "b", "c"], lines);
        Assert.Equal(AgentStreamEndKind.Eof, result.Kind);
        Assert.Null(result.Error);
    }

    [Fact]
    public void TrailingPartialLineWithoutNewlineIsStillDelivered()
    {
        // The tail-output loss this PR fixes: a process killed right after writing a final line
        // with no newline must not have that line swallowed.
        var (lines, result) = ReadAll(new ChunkStream([B("first\ntail-no-newline")]));
        Assert.Equal(["first", "tail-no-newline"], lines);
        Assert.Equal(AgentStreamEndKind.Eof, result.Kind);
    }

    [Fact]
    public void EmptyLinesArePassedThroughAndCarriageReturnsStripped()
    {
        var (lines, _) = ReadAll(new ChunkStream([B("\n\r\nx\r\n")]));
        Assert.Equal(["", "", "x"], lines);
    }

    [Fact]
    public void CancellationOnAnOpenPipeReportsCanceled()
    {
        using var cts = new CancellationTokenSource();
        // blockAfter 0: the very first read blocks like a never-closing pipe.
        var stream = new ChunkStream([], blockAfter: 0);
        var task = AgentStreamReader.ReadProcessStreamAsync(stream, _ => { }, cts.Token);
        Thread.Sleep(50); // let the reader reach the blocked read
        cts.Cancel();
        Assert.True(task.Wait(TimeSpan.FromSeconds(5)));
        Assert.Equal(AgentStreamEndKind.Canceled, task.GetAwaiter().GetResult().Kind);
    }

    [Fact]
    public void CancelMidReadStillFlushesBufferedPartialLine()
    {
        using var cts = new CancellationTokenSource();
        var seen = new List<string>();
        // "one" completes and is delivered; "tail" has no newline yet when the next read blocks.
        var stream = new ChunkStream([B("one\ntail")], blockAfter: 1);
        var task = AgentStreamReader.ReadProcessStreamAsync(stream, seen.Add, cts.Token);
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (seen.Count == 0 && DateTime.UtcNow < deadline) Thread.Sleep(10);
        Assert.Equal(["one"], seen); // reader is parked on the blocking read now
        cts.Cancel();
        Assert.True(task.Wait(TimeSpan.FromSeconds(5)));
        var result = task.GetAwaiter().GetResult();
        Assert.Equal(AgentStreamEndKind.Canceled, result.Kind);
        Assert.Equal(["one", "tail"], seen); // buffered tail delivered on cancel, not dropped
    }

    private sealed class ThrowingStream : Stream
    {
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => 0;
        public override long Position { get; set; }
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override int Read(byte[] buffer, int offset, int count) => throw new IOException("pipe broke");
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
            => throw new IOException("pipe broke");
    }

    [Fact]
    public void StreamFaultReportsFaultedWithOriginalException()
    {
        var (lines, result) = ReadAll(new ThrowingStream());
        Assert.Equal(AgentStreamEndKind.Faulted, result.Kind);
        Assert.IsType<IOException>(result.Error);
        Assert.Empty(lines);
    }

    [Theory]
    [InlineData(0, "退出码：0")]
    [InlineData(1, "退出码：1")]
    [InlineData(132, "退出码：132（推断信号 4=SIGILL，仅为推断）")]
    [InlineData(137, "退出码：137（推断信号 9=SIGKILL，仅为推断）")]
    [InlineData(139, "退出码：139（推断信号 11=SIGSEGV，仅为推断）")]
    [InlineData(unchecked((int)0xC0000005), "退出码：-1073741819")] // NTSTATUS access violation: no inference on Windows
    public void ExitCodeFormattingKeepsRawValueAndMarksInference(int code, string expectedOnPosix)
    {
        var posix = AgentStreamReader.FormatExitCode(code, isPosix: true);
        Assert.Equal(expectedOnPosix, posix);
        Assert.Contains(code.ToString(), posix); // raw value always present

        // Windows never infers signals from exit codes.
        var windows = AgentStreamReader.FormatExitCode(code, isPosix: false);
        Assert.Equal($"退出码：{code}", windows);
    }

    [Fact]
    public void ExitCodeFormattingHandlesUnreadableCode()
    {
        Assert.Contains("不可读取", AgentStreamReader.FormatExitCode(null, isPosix: true));
    }

    [Fact]
    public void DescribeDrainStaysQuietWhenAllReadersReachedEof()
    {
        var results = new[]
        {
            new AgentStreamReadResult(AgentStreamEndKind.Eof),
            new AgentStreamReadResult(AgentStreamEndKind.Eof),
        };
        Assert.Null(AgentStreamReader.DescribeDrain(results));
    }

    [Fact]
    public void DescribeDrainSeparatesCancelFaultTimeoutAndEof()
    {
        var results = new[]
        {
            new AgentStreamReadResult(AgentStreamEndKind.Canceled),
            new AgentStreamReadResult(AgentStreamEndKind.Faulted, new IOException("pipe broke")),
            new AgentStreamReadResult(AgentStreamEndKind.Pending),
            new AgentStreamReadResult(AgentStreamEndKind.Eof),
        };
        var summary = AgentStreamReader.DescribeDrain(results)!;
        Assert.Contains("读取被取消 1", summary);
        Assert.Contains("读取异常 1（pipe broke）", summary);
        Assert.Contains("读取超时未结束 1", summary);
        Assert.Contains("正常读到 EOF 1", summary);
    }

    // -------------------------------------------------------------------------------------
    // Exit-log gate and reason classification: one exit is logged once, and never labelled
    // "主动停止" when the host did not actually end a live process.
    // -------------------------------------------------------------------------------------

    [Fact]
    public void ExitGateLetsExactlyOnePathLog()
    {
        var gate = new AgentExitLogGate();
        Assert.True(gate.TryBeginLog());
        // The other shutdown path (or a repeated stop) must stay silent for this process.
        Assert.False(gate.TryBeginLog());
        Assert.False(gate.TryBeginLog());
    }

    [Fact]
    public void ExitGateRaceHasOneWinner()
    {
        // The Exited handler and a stop racing over the same exit: under concurrent TryBeginLog
        // exactly one caller may log, never zero and never two.
        var gate = new AgentExitLogGate();
        var winners = 0;
        Parallel.For(0, 64, _ =>
        {
            if (gate.TryBeginLog()) Interlocked.Increment(ref winners);
        });
        Assert.Equal(1, winners);
    }

    [Theory]
    [InlineData(true, (int)AgentExitReason.Natural)]
    [InlineData(false, (int)AgentExitReason.StartupFailure)]
    public void NaturalExitLabelsCrashOnlyAfterHandshake(bool handshaked, int expected)
        => Assert.Equal((AgentExitReason)expected, AgentStreamReader.ClassifyNaturalExit(handshaked));

    [Theory]
    // Killed a live, handshaked Agent: a genuine host stop.
    [InlineData(true, true, (int)AgentExitReason.HostStopped)]
    // Process already dead when the stop ran: the Agent exited on its own; the host must not
    // claim it stopped a working Agent (the exit was logged, or is, as natural).
    [InlineData(true, false, (int)AgentExitReason.AlreadyExitedAtStop)]
    // The LinkStart retry kills its own hung process — never a "主动停止" of a working Agent,
    // whether it was still alive or already gone.
    [InlineData(false, true, (int)AgentExitReason.StartupFailure)]
    [InlineData(false, false, (int)AgentExitReason.StartupFailure)]
    public void StopPathExitIsNeverMislabelledVoluntary(bool handshaked, bool killedLiveProcess, int expected)
        => Assert.Equal((AgentExitReason)expected, AgentStreamReader.ClassifyStopPathExit(handshaked, killedLiveProcess));

    [Theory]
    [InlineData((int)AgentExitReason.Natural, "自然退出")]
    [InlineData((int)AgentExitReason.StartupFailure, "启动期退出（握手未完成）")]
    [InlineData((int)AgentExitReason.HostStopped, "主动停止")]
    [InlineData((int)AgentExitReason.AlreadyExitedAtStop, "停止请求时进程已退出")]
    public void EveryExitReasonHasItsOwnLabel(int reason, string label)
        => Assert.Equal(label, ((AgentExitReason)reason).ToLogLabel());

    // -------------------------------------------------------------------------------------
    // Pipeline slot: take-once ownership, restart replacement.
    // -------------------------------------------------------------------------------------

    private static AgentReaderPipeline CompletedPipeline()
    {
        var cts = new CancellationTokenSource();
        return new AgentReaderPipeline(cts, [Task.FromResult(new AgentStreamReadResult(AgentStreamEndKind.Eof))]);
    }

    [Fact]
    public void TakeHandsOwnershipToExactlyOneShutdownPath()
    {
        var slot = new AgentPipelineSlot();
        var pipeline = CompletedPipeline();
        slot.Attach(pipeline);
        Assert.Same(pipeline, slot.Take());
        // The Exited handler ran first: the stop path must get nothing and clean nothing.
        Assert.Null(slot.Take());
        Assert.Null(slot.Take());
    }

    [Fact]
    public void RestartReplacesPipelineAndRetiresStaleOne()
    {
        var slot = new AgentPipelineSlot();
        var stale = CompletedPipeline();
        slot.Attach(stale);
        var fresh = CompletedPipeline();
        slot.Attach(fresh);
        Assert.Same(fresh, slot.Take());
        Assert.Null(slot.Take());
        // The stale pipeline was cancelled and released: registering on its disposed token
        // source now throws, and its completed reader is untouched.
        Assert.Throws<ObjectDisposedException>(() => stale.Cts.Token.Register(static () => { }));
        Assert.True(stale.Tasks[0].IsCompleted);
    }

    // -------------------------------------------------------------------------------------
    // Drain: bounded wait, timeout fallback, no locks involved.
    // -------------------------------------------------------------------------------------

    [Fact]
    public void DrainReturnsImmediatelyWhenReadersAlreadyFinished()
    {
        var pipeline = CompletedPipeline();
        var sw = Stopwatch.StartNew();
        var outcome = AgentStreamReader.Drain(pipeline, TimeSpan.FromSeconds(30));
        sw.Stop();
        Assert.False(outcome.TimedOut);
        Assert.Equal(AgentStreamEndKind.Eof, Assert.Single(outcome.Results).Kind);
        Assert.True(sw.ElapsedMilliseconds < 1000, $"drain of finished readers took {sw.ElapsedMilliseconds}ms");
    }

    [Fact]
    public void DrainTimesOutThenForceCancelsStuckReaderAndReports()
    {
        using var cts = new CancellationTokenSource();
        var stuck = Task.Run(() => AgentStreamReader.ReadProcessStreamAsync(
            new ChunkStream([], blockAfter: 0), _ => { }, cts.Token));
        var pipeline = new AgentReaderPipeline(cts, [stuck]);

        var sw = Stopwatch.StartNew();
        var outcome = AgentStreamReader.Drain(pipeline, TimeSpan.FromMilliseconds(200));
        sw.Stop();

        Assert.True(outcome.TimedOut);
        // The grace window must bound the total wait, not hang forever.
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(5), $"drain took {sw.Elapsed}");
        var result = Assert.Single(outcome.Results);
        Assert.Equal(AgentStreamEndKind.Canceled, result.Kind);
        Assert.True(stuck.IsCompleted);
    }

    // -------------------------------------------------------------------------------------
    // Real-process tier: exactly the pipe wiring StartProcess performs.
    // -------------------------------------------------------------------------------------

    private static string? FindPython()
    {
        foreach (var candidate in OperatingSystem.IsWindows() ? new[] { "python", "py" } : new[] { "python3", "python" })
        {
            try
            {
                var psi = new ProcessStartInfo
                {
                    FileName = candidate,
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    CreateNoWindow = true,
                };
                if (candidate == "py") psi.ArgumentList.Add("-3");
                psi.ArgumentList.Add("-c");
                psi.ArgumentList.Add("import sys;print('OK')");
                using var proc = Process.Start(psi);
                if (proc != null && proc.StandardOutput.ReadToEnd().Trim() == "OK" && proc.WaitForExit(10000))
                    return candidate;
            }
            catch (Exception) { }
        }
        return null;
    }

    private sealed record LaunchedPython(Process Process, AgentReaderPipeline Pipeline,
        ConcurrentBag<string> StdoutLines, ConcurrentBag<string> StderrLines);

    private static LaunchedPython Launch(string python, string code)
    {
        var psi = new ProcessStartInfo
        {
            FileName = python,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
            CreateNoWindow = true,
        };
        if (Path.GetFileNameWithoutExtension(psi.FileName) == "py") psi.ArgumentList.Add("-3");
        psi.ArgumentList.Add("-c");
        psi.ArgumentList.Add(code);

        var proc = Process.Start(psi)!;
        var stdout = proc.StandardOutput.BaseStream;
        var stderr = proc.StandardError.BaseStream;
        var cts = new CancellationTokenSource();
        var outs = new ConcurrentBag<string>();
        var errs = new ConcurrentBag<string>();
        var pipeline = new AgentReaderPipeline(cts, [
            Task.Run(() => AgentStreamReader.ReadProcessStreamAsync(stdout, outs.Add, cts.Token)),
            Task.Run(() => AgentStreamReader.ReadProcessStreamAsync(stderr, errs.Add, cts.Token)),
        ]);
        return new LaunchedPython(proc, pipeline, outs, errs);
    }

    private const string ManyLinesBothPipes = """
        import sys
        for i in range(3000):
            print('o%04d' % i)
            print('e%04d' % i, file=sys.stderr)
        sys.stdout.flush(); sys.stderr.flush()
        """;

    [Fact]
    public void NaturalExitDeliversEveryLineThroughEof()
    {
        Assert.SkipWhen(FindPython() == null, "No Python interpreter on PATH");
        var py = FindPython()!;
        var launch = Launch(py, ManyLinesBothPipes);
        Assert.True(launch.Process.WaitForExit(30000), "python did not exit");

        // Natural path: drain without any cancellation — readers must reach EOF on their own.
        var outcome = AgentStreamReader.Drain(launch.Pipeline, TimeSpan.FromSeconds(10));
        Assert.False(outcome.TimedOut);
        Assert.All(outcome.Results, r => Assert.Equal(AgentStreamEndKind.Eof, r.Kind));
        Assert.Equal(3000, launch.StdoutLines.Count);
        Assert.Equal(3000, launch.StderrLines.Count);
        Assert.Contains("o0000", launch.StdoutLines);
        Assert.Contains("e2999", launch.StderrLines);
    }

    [Fact]
    public void BothPipesFlushTogetherWithoutDeadlockUnderLoad()
    {
        // Large concurrent stdout+stderr (each beyond the 64 KiB OS pipe buffer): if one stream
        // were read serially, the child would block writing the other and this test would hang.
        Assert.SkipWhen(FindPython() == null, "No Python interpreter on PATH");
        var code = """
            import sys
            big = 'x' * 200
            for i in range(2000):
                print('o' + big)
                print('e' + big, file=sys.stderr)
            sys.stdout.flush(); sys.stderr.flush()
            """;
        var launch = Launch(FindPython()!, code);
        Assert.True(launch.Process.WaitForExit(30000));
        var outcome = AgentStreamReader.Drain(launch.Pipeline, TimeSpan.FromSeconds(10));
        Assert.False(outcome.TimedOut);
        Assert.Equal(2000, launch.StdoutLines.Count);
        Assert.Equal(2000, launch.StderrLines.Count);
    }

    [Fact]
    public void TailOutputSurvivesImmediateStopAfterWrite()
    {
        // The regression this PR fixes: the old code cancelled readers BEFORE killing, so output
        // the child had written but the reader had not yet consumed was lost. Now the process is
        // killed first and the still-open readers drain the buffered tail to EOF.
        Assert.SkipWhen(FindPython() == null, "No Python interpreter on PATH");
        var code = """
            import sys, time
            for i in range(500):
                print('tail%03d' % i)
            sys.stdout.flush()
            time.sleep(60)   # stay alive; we stop it from the outside
            """;
        var launch = Launch(FindPython()!, code);
        // Give the child time to have written everything into the pipe buffer.
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (launch.StdoutLines.Count < 500 && DateTime.UtcNow < deadline)
            Thread.Sleep(10);
        Assert.Equal(500, launch.StdoutLines.Count);

        launch.Process.Kill(entireProcessTree: true);
        Assert.True(launch.Process.WaitForExit(10000));
        var outcome = AgentStreamReader.Drain(launch.Pipeline, TimeSpan.FromSeconds(10));
        Assert.False(outcome.TimedOut);
        Assert.All(outcome.Results, r => Assert.Equal(AgentStreamEndKind.Eof, r.Kind));
        Assert.Contains("tail499", launch.StdoutLines);
    }

    [Fact]
    public void StopWhileWriterStillAliveUsesCancelFallbackAndKeepsEverythingRead()
    {
        // A child that keeps printing until killed: the drain may not see EOF instantly on a
        // busy pipe; after the bounded wait, the forced cancel ends the readers and every line
        // delivered so far stays intact. Nothing throws, nothing deadlocks.
        Assert.SkipWhen(FindPython() == null, "No Python interpreter on PATH");
        var code = """
            import sys, time
            i = 0
            while True:
                print('tick%05d' % i); sys.stdout.flush()
                i += 1
                time.sleep(0.001)
            """;
        var launch = Launch(FindPython()!, code);
        Thread.Sleep(300);
        launch.Process.Kill(entireProcessTree: true);
        launch.Process.WaitForExit(10000);

        var outcome = AgentStreamReader.Drain(launch.Pipeline, TimeSpan.FromMilliseconds(400));
        Assert.NotEmpty(launch.StdoutLines);
        Assert.All(outcome.Results, r => Assert.InRange(r.Kind, AgentStreamEndKind.Eof, AgentStreamEndKind.Canceled));
        // Whatever was delivered is self-consistent: ticks have no gaps in the prefix we received.
        var ticks = launch.StdoutLines.Select(l => int.Parse(l[4..])).OrderBy(x => x).ToList();
        Assert.Equal(Enumerable.Range(0, ticks.Count), ticks);
    }

    [Fact]
    public void PythonUncaughtExceptionTracebackReachesHost()
    {
        // The failure mode that motivated the faulthandler work, minus the signal: an ordinary
        // uncaught Python exception must have its whole stderr traceback delivered to the host
        // through the natural-exit drain (multi-line tail, no newline loss).
        Assert.SkipWhen(FindPython() == null, "No Python interpreter on PATH");
        var code = """
            import sys
            print('last-stdout-line')
            def boom():
                raise ValueError('agent exploded')
            boom()
            """;
        var launch = Launch(FindPython()!, code);
        Assert.True(launch.Process.WaitForExit(30000));
        Assert.Equal(1, launch.Process.ExitCode);
        var outcome = AgentStreamReader.Drain(launch.Pipeline, TimeSpan.FromSeconds(10));
        Assert.False(outcome.TimedOut);
        Assert.All(outcome.Results, r => Assert.Equal(AgentStreamEndKind.Eof, r.Kind));
        Assert.Contains("last-stdout-line", launch.StdoutLines);
        Assert.Contains("Traceback (most recent call last):", launch.StderrLines);
        Assert.Contains("ValueError: agent exploded", launch.StderrLines);
    }

    [Fact]
    public void StopImmediatelyAfterStartStillClassifiesAndDelivers()
    {
        // Start-then-stop with no handshake window: the stop kills the process right after launch.
        // Whatever the child wrote before dying must drain (EOF), and the classification for a
        // pre-handshake kill is the startup-failure label, never a natural crash.
        Assert.SkipWhen(FindPython() == null, "No Python interpreter on PATH");
        var code = """
            import sys, time
            print('early1'); sys.stdout.flush()
            print('early2'); sys.stdout.flush()
            time.sleep(60)
            """;
        var launch = Launch(FindPython()!, code);
        // Wait until the child has actually produced its first line before stopping: killing a
        // process that never got scheduled is a different (legitimate) race with no output to lose.
        var seen = DateTime.UtcNow.AddSeconds(10);
        while (launch.StdoutLines.Count == 0 && DateTime.UtcNow < seen) Thread.Sleep(10);
        Assert.Contains("early1", launch.StdoutLines);
        launch.Process.Kill(entireProcessTree: true);
        Assert.True(launch.Process.WaitForExit(10000));
        var outcome = AgentStreamReader.Drain(launch.Pipeline, TimeSpan.FromSeconds(10));
        Assert.False(outcome.TimedOut);
        Assert.All(outcome.Results, r => Assert.Equal(AgentStreamEndKind.Eof, r.Kind));
        Assert.Contains("early1", launch.StdoutLines);
        Assert.Contains("early2", launch.StdoutLines);
        Assert.Equal(AgentExitReason.StartupFailure,
            AgentStreamReader.ClassifyStopPathExit(handshaked: false, killedLiveProcess: true));
    }

    [Fact]
    public void RepeatedStartStopLeaksNoReaderTasksAcrossRestarts()
    {
        // Continuous start/stop cycles: every launch's readers must finish; no task may stay
        // running forever after its process was killed and drained.
        Assert.SkipWhen(FindPython() == null, "No Python interpreter on PATH");
        var py = FindPython()!;
        var pipelines = new List<AgentReaderPipeline>();
        for (var round = 0; round < 10; round++)
        {
            var launch = Launch(py, ManyLinesBothPipes);
            pipelines.Add(launch.Pipeline);
            Assert.True(launch.Process.WaitForExit(30000));
        }
        foreach (var pipeline in pipelines)
        {
            var outcome = AgentStreamReader.Drain(pipeline, TimeSpan.FromSeconds(10));
            Assert.False(outcome.TimedOut);
            Assert.All(pipeline.Tasks, t => Assert.True(t.IsCompleted));
        }
    }

    [Fact]
    public void NativeFatalSignalExitStillDeliversTailAndLabelsCrash()
    {
        // A Python Agent killed by a native fatal signal (SIGILL, the real M9A crash shape):
        // whatever the interpreter manages to flush before dying must still reach the reader, and
        // the classification must call a handshaked process's death a natural crash, never a stop.
        // POSIX-only: Windows has no SIGILL/128+signal convention to exercise here.
        Assert.SkipWhen(!OperatingSystem.IsLinux() && !OperatingSystem.IsMacOS(), "Signal exit shape is POSIX-only");
        Assert.SkipWhen(FindPython() == null, "No Python interpreter on PATH");
        var code = """
            import os, signal, sys
            print('before-crash-line')
            sys.stdout.flush()
            os.kill(os.getpid(), signal.SIGILL)
            """;
        var launch = Launch(FindPython()!, code);
        Assert.True(launch.Process.WaitForExit(30000));
        var outcome = AgentStreamReader.Drain(launch.Pipeline, TimeSpan.FromSeconds(10));
        Assert.False(outcome.TimedOut);
        Assert.All(outcome.Results, r => Assert.Equal(AgentStreamEndKind.Eof, r.Kind));
        Assert.Contains("before-crash-line", launch.StdoutLines);
        if (OperatingSystem.IsLinux())
            // POSIX shells report signal death as 128+signal; 132 = SIGILL. The raw code is what
            // the host must log verbatim; FormatExitCode adds the (inference-marked) name.
            Assert.Equal(132, launch.Process.ExitCode);
        Assert.Equal(AgentExitReason.Natural, AgentStreamReader.ClassifyNaturalExit(handshaked: true));
    }

    [Fact]
    public void ConcurrentMultiAgentSessionsDoNotMixOutput()
    {
        // Two independent launches (simulating two agents) with distinguishable payloads:
        // each pipeline's callback list must contain only its own session tag.
        Assert.SkipWhen(FindPython() == null, "No Python interpreter on PATH");
        string Code(string tag) => $"""
            import sys
            for i in range(400):
                print('{tag}-o%03d' % i)
                print('{tag}-e%03d' % i, file=sys.stderr)
            sys.stdout.flush(); sys.stderr.flush()
            """;
        var a = Launch(FindPython()!, Code("A"));
        var b = Launch(FindPython()!, Code("B"));
        Assert.True(a.Process.WaitForExit(30000));
        Assert.True(b.Process.WaitForExit(30000));
        AgentStreamReader.Drain(a.Pipeline, TimeSpan.FromSeconds(10));
        AgentStreamReader.Drain(b.Pipeline, TimeSpan.FromSeconds(10));

        Assert.All(a.StdoutLines.Concat(a.StderrLines), line => Assert.StartsWith("A-", line));
        Assert.All(b.StdoutLines.Concat(b.StderrLines), line => Assert.StartsWith("B-", line));
        Assert.Equal(800, a.StdoutLines.Count + a.StderrLines.Count);
        Assert.Equal(800, b.StdoutLines.Count + b.StderrLines.Count);
    }

    [Fact]
    public void ExitRaceNaturalThenStopCleansOnce()
    {
        // Natural exit racing a stop: first Take() wins the pipeline; the second caller must get
        // null (and therefore skip cancel/drain/dispose). Simulated at the slot layer with the
        // exact real-process wiring.
        Assert.SkipWhen(FindPython() == null, "No Python interpreter on PATH");
        var launch = Launch(FindPython()!, ManyLinesBothPipes);
        var slot = new AgentPipelineSlot();
        slot.Attach(launch.Pipeline);

        Assert.True(launch.Process.WaitForExit(30000));
        var first = slot.Take();
        var second = slot.Take();
        Assert.NotNull(first);
        Assert.Null(second);
        var outcome = AgentStreamReader.Drain(first!, TimeSpan.FromSeconds(10));
        Assert.False(outcome.TimedOut);
        Assert.All(outcome.Results, r => Assert.Equal(AgentStreamEndKind.Eof, r.Kind));
        Assert.Equal(3000, launch.StdoutLines.Count);
    }
}
