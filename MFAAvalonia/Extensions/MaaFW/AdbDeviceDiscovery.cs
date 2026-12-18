using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using MaaFramework.Binding;
using MFAAvalonia.Helper;
using Newtonsoft.Json;

namespace MFAAvalonia.Extensions.MaaFW;

public static class AdbDeviceDiscovery
{
    public const string WorkerArgument = "--internal-adb-discovery";
    private const string ResultPrefix = "MFAA_ADB_RESULT ";
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(20);
    private static readonly SingleFlight<List<AdbDeviceInfo>> Flight = new();

    internal static async Task<List<AdbDeviceInfo>> FindAsync(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var devices = await Flight.GetOrStart(RunWorkerProcess).WaitAsync(token).ConfigureAwait(false);
        return new List<AdbDeviceInfo>(devices);
    }

    private static List<AdbDeviceInfo> RunWorkerProcess() =>
        RunWorkerProcessAsync().GetAwaiter().GetResult();

    private static async Task<List<AdbDeviceInfo>> RunWorkerProcessAsync()
    {
        var executable = Environment.ProcessPath
            ?? throw new InvalidOperationException("无法确定 ADB 扫描进程的启动路径。");
        var startInfo = new ProcessStartInfo(executable)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            WorkingDirectory = AppContext.BaseDirectory,
        };

        if (string.Equals(Path.GetFileNameWithoutExtension(executable), "dotnet", StringComparison.OrdinalIgnoreCase))
            startInfo.ArgumentList.Add(Assembly.GetEntryAssembly()!.Location);
        startInfo.ArgumentList.Add(WorkerArgument);
        startInfo.ArgumentList.Add(AppPaths.DataRoot);

        using var process = Process.Start(startInfo)
            ?? throw new InvalidOperationException("无法启动 ADB 扫描进程。");
        using var deadline = new CancellationTokenSource(Timeout);
        try
        {
            var result = await ReadResultAsync(process.StandardOutput, deadline.Token).ConfigureAwait(false);
            await process.WaitForExitAsync(deadline.Token).ConfigureAwait(false);
            if (result == null)
                throw new InvalidOperationException($"ADB 扫描进程未返回结果（退出码 {process.ExitCode}）。");
            if (process.ExitCode != 0)
                throw new InvalidOperationException(JsonConvert.DeserializeObject<string>(result));

            return JsonConvert.DeserializeObject<List<AdbDeviceInfo>>(result)
                ?? throw new InvalidOperationException("ADB 扫描进程返回了无效结果。");
        }
        catch (OperationCanceledException) when (deadline.IsCancellationRequested)
        {
            if (!process.HasExited)
            {
                try
                {
                    // ADB server may have been started by discovery. Only kill the isolated scanner.
                    process.Kill();
                }
                catch (InvalidOperationException) when (process.HasExited)
                {
                }
            }
            throw new TimeoutException($"ADB 设备扫描超时（{Timeout.TotalSeconds:0} 秒）。");
        }
    }

    private static async Task<string?> ReadResultAsync(StreamReader output, CancellationToken token)
    {
        while (await output.ReadLineAsync(token).ConfigureAwait(false) is { } line)
        {
            if (line.StartsWith(ResultPrefix, StringComparison.Ordinal))
                return line[ResultPrefix.Length..];
        }
        return null;
    }

    public static void RunWorker(string dataRoot)
    {
        try
        {
            var toolkit = new MaaToolkit(true, dataRoot);
            var devices = toolkit.AdbDevice.Find().ToList();
            Console.WriteLine();
            Console.WriteLine(ResultPrefix + JsonConvert.SerializeObject(devices));
        }
        catch (Exception ex)
        {
            Console.WriteLine();
            Console.WriteLine(ResultPrefix + JsonConvert.SerializeObject(ex.Message));
            Environment.ExitCode = 1;
        }
    }
}
