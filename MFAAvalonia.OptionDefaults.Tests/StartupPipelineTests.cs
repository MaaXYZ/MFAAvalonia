using MFAAvalonia.Extensions.MaaFW;
using System.IO;
using Xunit;

namespace MFAAvalonia.OptionDefaults.Tests;

public class StartupPipelineTests
{
    [Theory]
    [InlineData("task.json", true)]
    [InlineData("task.jsonc", true)]
    [InlineData("task.JSONC", true)]
    [InlineData("task.json.bak", false)]
    public void DetectsNestedPipelineWithoutCountingEveryFile(string name, bool expected)
    {
        var root = Directory.CreateTempSubdirectory("MFAA-startup-");
        var nested = Path.Combine(root.FullName, "pipeline", "nested");
        var file = Path.Combine(nested, name);
        try
        {
            Assert.False(MaaProcessor.HasPipelineFiles(root.FullName));
            Directory.CreateDirectory(nested);
            Assert.False(MaaProcessor.HasPipelineFiles(root.FullName));
            File.WriteAllText(file, "{}");
            Assert.Equal(expected, MaaProcessor.HasPipelineFiles(root.FullName));
        }
        finally
        {
            File.Delete(file);
            if (Directory.Exists(nested)) Directory.Delete(nested);
            var pipeline = Path.Combine(root.FullName, "pipeline");
            if (Directory.Exists(pipeline)) Directory.Delete(pipeline);
            root.Delete();
        }
    }
}
