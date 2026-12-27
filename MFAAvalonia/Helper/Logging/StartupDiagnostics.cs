using System;
using System.IO;
using System.Diagnostics;
using System.Threading;

namespace MFAAvalonia.Helper;

// Independent of Avalonia, the logging pipeline and the UI thread during bootstrap.
public sealed class StartupDiagnostics : IDisposable
{
    private static StartupDiagnostics? current;
    private static long startedAt;
    internal static long ElapsedMilliseconds => startedAt == 0 ? 0 : (long)Stopwatch.GetElapsedTime(startedAt).TotalMilliseconds;
    private readonly Timer timer;
    private string stage = "启动入口";
    private readonly string directory;
    private int finished;

    public static StartupDiagnostics Start() =>
        Start(Path.Combine(AppContext.BaseDirectory, "logs"), TimeSpan.FromSeconds(30));

    internal static StartupDiagnostics Start(string directory, TimeSpan timeout)
    {
        startedAt = Stopwatch.GetTimestamp();
        var monitor = new StartupDiagnostics(directory, timeout);
        Volatile.Write(ref current, monitor);
        return monitor;
    }

    private StartupDiagnostics(string directory, TimeSpan timeout)
    {
        this.directory = directory;
        timer = new Timer(_ => ReportTimeout(), null, timeout, Timeout.InfiniteTimeSpan);
    }

    public static void Stage(string name)
    {
        var monitor = Volatile.Read(ref current);
        if (monitor != null) Volatile.Write(ref monitor.stage, name);
    }

    public static void WindowOpened() => Volatile.Read(ref current)?.Dispose();

    public static void Failed(Exception exception, string context)
    {
        var monitor = Volatile.Read(ref current);
        if (monitor == null) return;
        monitor.Dispose();
        monitor.Write($"{context}失败：{exception}");
    }

    private void ReportTimeout()
    {
        // A slow first window is not a startup failure. Never interrupt the user.
        if (Volatile.Read(ref finished) == 0) Write("启动超时");
    }

    private void Write(string detail)
    {
        foreach (var fallback in new[] { false, true })
        {
            try
            {
                var root = fallback ? Path.Combine(Path.GetTempPath(), "MFAAvalonia", "logs") : directory;
                Directory.CreateDirectory(root);
                var path = Path.Combine(root, $"startup-{DateTime.Now:yyyyMMdd}.log");
                File.AppendAllText(path, $"{DateTimeOffset.Now:O} PID={Environment.ProcessId} [{Volatile.Read(ref stage)}] {detail}{Environment.NewLine}");
                return;
            }
            catch (Exception) { /* The install directory may not be writable. */ }
        }
    }

    public void Dispose()
    {
        Interlocked.Exchange(ref finished, 1);
        Interlocked.CompareExchange(ref current, null, this);
        timer.Dispose();
    }
}
