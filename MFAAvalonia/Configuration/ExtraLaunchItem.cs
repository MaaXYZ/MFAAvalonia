using Microsoft.Extensions.Configuration;
using System.Collections.Generic;

namespace MFAAvalonia.Configuration;

// The settings page and global startup share the same indexed appsettings.json keys.
internal sealed record ExtraLaunchItem(string Name, string Path, string Args, double WaitSeconds, bool Enabled)
{
    internal static IEnumerable<ExtraLaunchItem> Read(IConfiguration snapshot, string defaultName)
    {
        int.TryParse(snapshot[ConfigurationKeys.GlobalExtraLaunchCount], out var count);
        for (var i = 0; i < count; i++)
        {
            string? Get(string format) => snapshot[string.Format(format, i)];
            double.TryParse(Get(ConfigurationKeys.GlobalExtraLaunchWaitKeyFormat), out var wait);
            yield return new ExtraLaunchItem(
                Get(ConfigurationKeys.GlobalExtraLaunchNameKeyFormat) ?? $"{defaultName} {i + 1}",
                Get(ConfigurationKeys.GlobalExtraLaunchPathKeyFormat) ?? string.Empty,
                Get(ConfigurationKeys.GlobalExtraLaunchArgsKeyFormat) ?? string.Empty,
                wait, (Get(ConfigurationKeys.GlobalExtraLaunchEnabledKeyFormat) ?? bool.TrueString) == bool.TrueString);
        }
    }

    internal static void Write(Dictionary<string, string> values, IReadOnlyList<ExtraLaunchItem> items)
    {
        int.TryParse(values.GetValueOrDefault(ConfigurationKeys.GlobalExtraLaunchCount), out var previous);
        values[ConfigurationKeys.GlobalExtraLaunchCount] = items.Count.ToString();
        for (var i = 0; i < items.Count || i < previous; i++)
        {
            var item = i < items.Count ? items[i] : null;
            void Set(string format, string? value)
            {
                var key = string.Format(format, i);
                if (item == null) values.Remove(key);
                else values[key] = value ?? string.Empty;
            }
            Set(ConfigurationKeys.GlobalExtraLaunchNameKeyFormat, item?.Name);
            Set(ConfigurationKeys.GlobalExtraLaunchPathKeyFormat, item?.Path);
            Set(ConfigurationKeys.GlobalExtraLaunchArgsKeyFormat, item?.Args);
            Set(ConfigurationKeys.GlobalExtraLaunchWaitKeyFormat, item?.WaitSeconds.ToString());
            Set(ConfigurationKeys.GlobalExtraLaunchEnabledKeyFormat, item?.Enabled.ToString());
        }
    }
}
