using System.Collections.Generic;
using MFAAvalonia.Configuration;
using MFAAvalonia.Helper;
using Xunit;

namespace MFAAvalonia.OptionDefaults.Tests;

public class SystemSleepHelperTests
{
    [Theory]
    [InlineData(null, null, false, false, false)]
    [InlineData(null, null, true, true, true)]
    [InlineData(null, false, true, true, false)]
    [InlineData(false, null, true, false, false)]
    [InlineData(true, null, false, true, true)]
    [InlineData(false, true, true, false, true)]
    [InlineData(true, false, true, true, false)]
    public void ReadSettings_ResolvesLegacyOnceOnlyWhenNeeded(bool? system, bool? display,
        bool legacy, bool expectedSystem, bool expectedDisplay)
    {
        var config = new Dictionary<string, object>();
        if (system.HasValue) config[ConfigurationKeys.PreventSleep] = system.Value;
        if (display.HasValue) config[ConfigurationKeys.PreventDisplaySleep] = display.Value;
        var profile = new MFAConfiguration("Test", "test", config);
        var reads = 0;

        var settings = SystemSleepHelper.ReadSettings(profile, () =>
        {
            reads++;
            return legacy;
        });

        Assert.Equal((expectedSystem, expectedDisplay), settings);
        Assert.Equal(system.HasValue ? 0 : 1, reads);
    }
}
