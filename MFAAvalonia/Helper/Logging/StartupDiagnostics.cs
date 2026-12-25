using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;

namespace MFAAvalonia.Helper;

// Independent of Avalonia, the logging pipeline and the UI thread during bootstrap.
public sealed class StartupDiagnostics : IDisposable
{
    private static StartupDiagnostics? current;
    private readonly Timer timer;
    private string stage = "启动入口";
    private readonly Action<string> notify;
    private readonly string directory;
    private int finished;

    public static StartupDiagnostics Start()
    {
        return Start(Path.Combine(AppContext.BaseDirectory, "logs"),
            TimeSpan.FromSeconds(30), message =>
            {
                if (OperatingSystem.IsWindows())
                    MessageBox(IntPtr.Zero, message, "MFAAvalonia", 0x50030);
                else Console.Error.WriteLine(message);
            });
    }

    internal static StartupDiagnostics Start(string directory, TimeSpan timeout, Action<string> notify)
    {
        var monitor = new StartupDiagnostics(directory, timeout, notify);
        Volatile.Write(ref current, monitor);
        return monitor;
    }

    private StartupDiagnostics(string directory, TimeSpan timeout, Action<string> notify)
    {
        this.directory = directory;
        this.notify = notify;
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
        if (Volatile.Read(ref finished) != 0) return;
        try
        {
            var at = Volatile.Read(ref stage);
            var path = Write("启动超时");
            if (Volatile.Read(ref finished) != 0) return;
            notify($"启动时间较长，尚未打开窗口。当前阶段：{at}。\n程序仍在启动，请勿重复启动。"
                + (path == null ? "" : $"\n诊断日志：{path}"));
        }
        catch (Exception) { /* A diagnostic must never terminate the application. */ }
    }

    private string? Write(string detail)
    {
        foreach (var fallback in new[] { false, true })
        {
            try
            {
                var root = fallback ? Path.Combine(Path.GetTempPath(), "MFAAvalonia", "logs") : directory;
                Directory.CreateDirectory(root);
                var path = Path.Combine(root, $"startup-{DateTime.Now:yyyyMMdd}.log");
                File.AppendAllText(path, $"{DateTimeOffset.Now:O} PID={Environment.ProcessId} [{Volatile.Read(ref stage)}] {detail}{Environment.NewLine}");
                return path;
            }
            catch (Exception) { /* The install directory may not be writable. */ }
        }
        return null;
    }

    public void Dispose()
    {
        Interlocked.Exchange(ref finished, 1);
        Interlocked.CompareExchange(ref current, null, this);
        timer.Dispose();
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int MessageBox(IntPtr owner, string text, string title, uint flags);
}
