using MFAAvalonia.Configuration;
using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using Xunit;

namespace MFAAvalonia.OptionDefaults.Tests;

public sealed class GlobalConfigurationTests : IDisposable
{
    private readonly string _path = Path.GetTempFileName();
    public void Dispose() => File.Delete(_path);

    [Fact]
    public void BatchPreservesUnrelatedKeysAndSkipsIdenticalUpdates()
    {
        File.WriteAllText(_path, """{"Other":"keep","Timer.Timer1":"True"}""");
        Assert.True(GlobalConfiguration.UpdateFile(_path, values =>
        {
            GlobalConfiguration.ClearTimer(values, 1);
            values["Timer.Count"] = "1";
        }));
        var snapshot = GlobalConfiguration.ReadFile(_path);
        Assert.Equal("keep", snapshot["Other"]);
        Assert.Equal("True", snapshot["Timer.Timer1"]);
        Assert.Equal("1", snapshot["Timer.Count"]);
        foreach (var suffix in new[] { "", "Time", ".Config", ".Schedule", ".Action", ".StopConnectedProcess", ".StopMFA" })
            Assert.Equal("", snapshot["Timer.Timer2" + suffix]);
        Assert.False(GlobalConfiguration.UpdateFile(_path, values => GlobalConfiguration.ClearTimer(values, 1)));
        File.WriteAllText(_path, """{"Other":"external"}""");
        Assert.Equal("keep", snapshot["Other"]);
        Assert.Equal("external", GlobalConfiguration.ReadFile(_path)["Other"]);
    }

    [Fact]
    public void LaunchEntriesRoundTripAndRemoveOnlyTheOldTail()
    {
        File.WriteAllText(_path, "{}");
        var first = new ExtraLaunchItem("one", "example", "--flag", 1.25, false);
        var second = new ExtraLaunchItem("two", "other", "", 2, true);
        GlobalConfiguration.UpdateFile(_path, values => ExtraLaunchItem.Write(values, [first, second]));
        Assert.Equal(new[] { first, second }, ExtraLaunchItem.Read(GlobalConfiguration.ReadFile(_path), "item").ToArray());
        GlobalConfiguration.UpdateFile(_path, values => ExtraLaunchItem.Write(values, [second]));
        var snapshot = GlobalConfiguration.ReadFile(_path);
        Assert.Equal(second, Assert.Single(ExtraLaunchItem.Read(snapshot, "item")));
        foreach (var field in new[] { "Name", "Path", "Args", "Wait", "Enabled" })
            Assert.Null(snapshot["GlobalExtraLaunch_1_" + field]);
    }

    [Fact]
    public void FailedEditsAndMalformedInputNeverOverwriteSettings()
    {
        File.WriteAllText(_path, "{}");
        Assert.Throws<InvalidOperationException>(() => GlobalConfiguration.UpdateFile(_path, values =>
        {
            values["key"] = "partial";
            throw new InvalidOperationException();
        }));
        Assert.Equal("{}", File.ReadAllText(_path));
        File.WriteAllText(_path, "{");
        Assert.ThrowsAny<JsonException>(() => GlobalConfiguration.UpdateFile(_path, values => values.Clear()));
        Assert.Equal("{", File.ReadAllText(_path));
    }
}
