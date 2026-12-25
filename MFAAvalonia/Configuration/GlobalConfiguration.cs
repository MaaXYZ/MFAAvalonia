using System.IO;
using System.Linq;
using System.Text.Json;
using Microsoft.Extensions.Configuration;
using System;
using System.Collections.Generic;
using MFAAvalonia.Helper;

namespace MFAAvalonia.Configuration;

public static class GlobalConfiguration
{
    private static readonly object _fileLock = new();
    private static string ConfigFilePath
    {
        get
        {
            AppPaths.Initialize();
            return AppPaths.GlobalConfigPath;
        }
    }

    public static string ConfigPath => ConfigFilePath;
    public static bool HasFileAccessError { get; private set; }
    public static string? LastFileAccessErrorMessage { get; private set; }

    private static readonly JsonSerializerOptions WriteOptions = new() { WriteIndented = true };

    // One snapshot per operation, never a process-wide cache: external edits remain visible.
    internal static IConfiguration ReadSnapshot()
    {
        try
        {
            lock (_fileLock)
            {
                var path = ConfigFilePath;
                if (!File.Exists(path))
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                    File.WriteAllText(path, "{}");
                }
                return ReadFile(path);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or FormatException or JsonException)
        {
            ReportFileAccessError(ex);
            return new ConfigurationBuilder().Build();
        }
    }

    internal static IConfiguration ReadFile(string path)
    {
        using var stream = File.OpenRead(path);
        return new ConfigurationBuilder().AddJsonStream(stream).Build();
    }

    public static string GetValue(string key, string defaultValue = "") => ReadSnapshot()[key] ?? defaultValue;

    public static void SetValue(string key, string value) => Update(values => values[key] = value);

    public static void RemoveValues(IEnumerable<string> keys) => Update(values =>
    {
        foreach (var key in keys) values.Remove(key);
    });

    internal static void Update(Action<Dictionary<string, string>> edit)
    {
        try { UpdateFile(ConfigFilePath, edit); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            ReportFileAccessError(ex);
        }
    }

    internal static bool UpdateFile(string path, Action<Dictionary<string, string>> edit)
    {
        lock (_fileLock)
        {
            var original = File.Exists(path)
                ? JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(path)) ?? []
                : new Dictionary<string, string>();
            var values = new Dictionary<string, string>(original);
            edit(values);
            if (values.Count == original.Count && original.All(pair =>
                values.TryGetValue(pair.Key, out var value) && value == pair.Value)) return false;

            JsonHelper.WriteAtomic(path, JsonSerializer.Serialize(values, WriteOptions));
            return true;
        }
    }

    private static void ReportFileAccessError(Exception ex)
    {
        HasFileAccessError = true;
        LastFileAccessErrorMessage = ex.Message;
        LoggerHelper.Error($"全局配置文件访问失败: {ConfigFilePath}", ex);
    }

    internal static string TimerKey(int index) => $"Timer.Timer{index + 1}";

    public static string GetTimer(int i, string defaultValue)
    {
        return GetValue(TimerKey(i), defaultValue);
    }

    public static void SetTimer(int i, string value)
    {
        SetValue(TimerKey(i), value);
    }

    public static string GetTimerTime(int i, string defaultValue)
    {
        return GetValue(TimerKey(i) + "Time", defaultValue);
    }

    public static void SetTimerTime(int i, string value)
    {
        SetValue(TimerKey(i) + "Time", value);
    }

    public static string GetTimerConfig(int i, string defaultValue)
    {
        return GetValue(TimerKey(i) + ".Config", defaultValue);
    }

    public static void SetTimerConfig(int i, string value)
    {
        SetValue(TimerKey(i) + ".Config", value);
    }

    public static string GetTimerSchedule(int i, string defaultValue)
    {
        return GetValue(TimerKey(i) + ".Schedule", defaultValue);
    }

    public static void SetTimerSchedule(int i, string value)
    {
        SetValue(TimerKey(i) + ".Schedule", value);
    }

    public static string GetTimerAction(int i, string defaultValue)
    {
        return GetValue(TimerKey(i) + ".Action", defaultValue);
    }

    public static void SetTimerAction(int i, string value)
    {
        SetValue(TimerKey(i) + ".Action", value);
    }

    public static int GetTimerCount(int defaultValue = 8)
    {
        var val = GetValue("Timer.Count", defaultValue.ToString());
        return int.TryParse(val, out var count) ? count : defaultValue;
    }

    public static void SetTimerCount(int value)
    {
        SetValue("Timer.Count", value.ToString());
    }

    public static string GetTimerStopConnectedProcess(int i, string defaultValue)
    {
        return GetValue(TimerKey(i) + ".StopConnectedProcess", defaultValue);
    }

    public static void SetTimerStopConnectedProcess(int i, string value)
    {
        SetValue(TimerKey(i) + ".StopConnectedProcess", value);
    }

    public static string GetTimerStopMFA(int i, string defaultValue)
    {
        return GetValue(TimerKey(i) + ".StopMFA", defaultValue);
    }

    public static void SetTimerStopMFA(int i, string value)
    {
        SetValue(TimerKey(i) + ".StopMFA", value);
    }

    public static void RemoveTimerConfig(int i) => Update(values => ClearTimer(values, i));

    internal static void ClearTimer(Dictionary<string, string> values, int index)
    {
        var key = TimerKey(index);
        foreach (var suffix in new[] { "", "Time", ".Config", ".Schedule", ".Action", ".StopConnectedProcess", ".StopMFA" })
            values[key + suffix] = string.Empty;
    }
}
