using System;
using System.IO;
using System.Threading.Tasks;
using MFAAvalonia.Helper;
using Xunit;

namespace MFAAvalonia.Controller.Tests;

public class MarkdownImagePathTests
{
    [Theory]
    [InlineData("tasks/images/CCMain.png")]
    [InlineData("announcement/images/newbie-main-interface.png")]
    public async Task RelativeImagesUseExactPathsBeforeFilenameSearch(string path)
    {
        var id = $"markdown-{Guid.NewGuid():N}";
        var package = Path.Combine(AppPaths.DataRoot, id);
        var resource = Path.Combine(AppPaths.ResourceDirectory, id);
        var relative = $"{id}/{path}";
        var resolver = new CustomPathResolver { AssetPathRoot = AppPaths.ResourceDirectory };
        try
        {
            WriteImage(package, path, 1);
            WriteImage(resource, $"unrelated/{Path.GetFileName(path)}", 2);
            await AssertImage(resolver, relative, 1);
            WriteImage(resource, path, 3);
            await AssertImage(resolver, relative, 3);
            resolver.AssetPathRoot = AppPaths.DataRoot;
            await AssertImage(resolver, relative, 1);
            File.Delete(Path.Combine(package, path));
            await AssertImage(resolver, relative, 3);
        }
        finally
        {
            if (Directory.Exists(resource)) Directory.Delete(resource, recursive: true);
            if (Directory.Exists(package)) Directory.Delete(package, recursive: true);
        }
    }

    private static void WriteImage(string root, string path, byte marker)
    {
        var file = Path.Combine(root, path);
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllBytes(file, [marker]);
    }

    private static async Task AssertImage(CustomPathResolver resolver, string path, byte marker)
    {
        using var stream = await resolver.ResolveImageResource(path);
        Assert.NotNull(stream);
        Assert.Equal(marker, stream.ReadByte());
    }
}
