using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using MFAAvalonia.Helper;

namespace MFAAvalonia.Extensions.MfaUI;

// Serialized off the UI thread. Retain only task names, outcomes and timing, never inputs or logs.
internal static class PageHistory
{
    internal record Entry(string name, string kind, string status, DateTimeOffset time, long durationMs);
    internal static bool Enabled { get; set; }
    private static readonly object Gate = new();
    private static Task _pending = Task.CompletedTask;

    internal static string FileFor(string instance)
    {
        var id = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"{MaaFW.MaaProcessor.Interface?.Name}\0{instance}")));
        return Path.Combine(AppPaths.ConfigDirectory, "pages", "history-" + id + ".json");
    }

    internal static void Record(string instance, string name, string kind, string status, TimeSpan elapsed)
    {
        if (!Enabled) return;
        Append(FileFor(instance), new(name, kind, status, DateTimeOffset.UtcNow, (long)elapsed.TotalMilliseconds));
    }

    internal static void Append(string path, Entry entry)
    {
        lock (Gate)
            _pending = _pending.ContinueWith(_ =>
            {
                var temp = path + ".tmp";
                try
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                    File.WriteAllBytes(temp, JsonSerializer.SerializeToUtf8Bytes(Load(path).Prepend(entry).Take(500)));
                    File.Move(temp, path, true);
                }
                catch (Exception ex) { LoggerHelper.Warning($"MFA history: {ex.Message}"); }
            }, TaskScheduler.Default);
    }

    private static Entry[] Load(string path)
    {
        if (!File.Exists(path)) return [];
        try { return JsonSerializer.Deserialize<Entry[]>(File.ReadAllBytes(path)) ?? []; }
        catch (JsonException) { return []; }
    }

    internal static async Task<Entry[]> Read(string path)
    {
        Task pending;
        lock (Gate) pending = _pending;
        await pending.ConfigureAwait(false);
        return await Task.Run(() => Load(path)).ConfigureAwait(false);
    }

    internal static object Stats(Entry[] items) => new
    {
        total = items.Length, succeeded = items.Count(e => e.status == "succeeded"),
        failed = items.Count(e => e.status == "failed"), stopped = items.Count(e => e.status == "stopped"),
        durationMs = items.Sum(e => e.durationMs)
    };
}
