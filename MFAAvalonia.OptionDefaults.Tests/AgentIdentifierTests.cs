using MFAAvalonia.Extensions.MaaFW;
using System.Linq;
using System.Reflection;
using Xunit;

namespace MFAAvalonia.OptionDefaults.Tests;

public class AgentIdentifierTests
{
    [Theory]
    [InlineData("27321")]
    [InlineData("1")]
    [InlineData("65535")]
    [InlineData("027321")]
    public void ExplicitTcpPortReachesFrameworkUnchanged(string port)
    {
        Assert.Equal(port, Resolve(port, "default"));
        Assert.Equal(port, Resolve(port, "other"));
    }

    [Theory]
    [InlineData("my-agent")]
    [InlineData("27321-agent")]
    [InlineData("agent27321")]
    [InlineData("２７３２１")]
    public void IpcNamesRemainIsolatedAcrossInstances(string name)
    {
        Assert.Equal(name + "_default", Resolve(name, "default"));
        Assert.Equal(name + "_other", Resolve(name, "other"));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(" ")]
    public void MissingIdentifierStillGetsAnIndependentRandomName(string? name)
    {
        var generated = Enumerable.Range(0, 20).Select(_ => Resolve(name, "default")).ToArray();
        Assert.Equal(generated.Length, generated.Distinct().Count());
        Assert.All(generated, value =>
        {
            Assert.Equal(8, value.Length);
            Assert.Matches("^[A-Za-z0-9]+$", value);
        });
    }

    private static string Resolve(string? value, string instanceId) => (string)typeof(AgentHelper)
        .GetMethod("ResolveIdentifier", BindingFlags.Static | BindingFlags.NonPublic)!
        .Invoke(null, [value, instanceId])!;
}
