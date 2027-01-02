using System;
using System.Runtime.InteropServices;
using Avalonia.Threading;
using MFAAvalonia.Configuration;

namespace MFAAvalonia.Helper;

public static class SystemSleepHelper
{
    [Flags]
    private enum ExecutionState : uint
    {
        ES_AWAYMODE_REQUIRED = 0x00000040,
        ES_CONTINUOUS = 0x80000000,
        ES_DISPLAY_REQUIRED = 0x00000002,
        ES_SYSTEM_REQUIRED = 0x00000001
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Auto, SetLastError = true)]
    private static extern ExecutionState SetThreadExecutionState(ExecutionState esFlags);

    internal static (bool PreventSleep, bool PreventDisplaySleep) CurrentSettings =>
        ReadSettings(ConfigurationManager.Current, static () =>
            bool.TryParse(GlobalConfiguration.GetValue(ConfigurationKeys.PreventSleep), out var legacy) && legacy);

    internal static (bool PreventSleep, bool PreventDisplaySleep) ReadSettings(MFAConfiguration profile, Func<bool> readLegacy)
    {
        var preventSleep = profile.ContainsKey(ConfigurationKeys.PreventSleep)
            ? profile.GetValue(ConfigurationKeys.PreventSleep, false)
            : readLegacy();
        // Older profiles used one switch for both requests. Resolve its fallback only once.
        return (preventSleep, profile.GetValue(ConfigurationKeys.PreventDisplaySleep, preventSleep));
    }

    // SetThreadExecutionState is thread-scoped. Refresh and release on the same UI thread.
    private static DispatcherTimer? _refreshTimer;

    public static void ApplyPreventSleep()
    {
        if (!OperatingSystem.IsWindows())
            return;

        if (!Dispatcher.UIThread.CheckAccess())
        {
            Dispatcher.UIThread.Post(ApplyPreventSleep);
            return;
        }

        try
        {
            var state = ExecutionState.ES_CONTINUOUS;
            var settings = CurrentSettings;
            if (settings.PreventSleep)
            {
                if (_refreshTimer == null)
                {
                    _refreshTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(45) };
                    _refreshTimer.Tick += (_, _) => ApplyPreventSleep();
                }
                if (!_refreshTimer.IsEnabled)
                    _refreshTimer.Start();

                state |= ExecutionState.ES_SYSTEM_REQUIRED;
                if (settings.PreventDisplaySleep)
                    state |= ExecutionState.ES_DISPLAY_REQUIRED;
            }

            var previous = SetThreadExecutionState(state);
            if (previous == 0)
            {
                // Keep retrying if Windows failed to release a previous request.
                LoggerHelper.Error($"设置系统执行状态失败：错误码={Marshal.GetLastWin32Error()}");
                return;
            }

            if (state == ExecutionState.ES_CONTINUOUS)
                _refreshTimer?.Stop();

            if (previous != state)
                LoggerHelper.Info($"系统执行状态已更新：{state}");
        }
        catch (Exception ex)
        {
            LoggerHelper.Error($"设置系统执行状态失败：原因={ex.Message}", ex);
        }
    }
}
