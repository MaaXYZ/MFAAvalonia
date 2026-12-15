using MFAAvalonia.Helper;
using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using Xunit;

namespace MFAAvalonia.Core.Tests;

public sealed class LogArchiveTests : IDisposable
{
    private readonly DirectoryInfo _source = Directory.CreateTempSubdirectory();
    private string? _archiveDirectory;

    [Fact]
    public void CompressibleLogsLargerThanVolumeLimitShareOneZip()
    {
        AddFile("a.log", 24_000_000);
        AddFile("b.log", 24_000_000);
        AddFile("c.log", 24_000_000);

        var path = Assert.Single(Export(true));
        using var zip = ZipFile.OpenRead(path);
        Assert.Equal(["a.log", "b.log", "c.log"], zip.Entries.Select(entry => entry.FullName));
        Assert.All(zip.Entries, entry => Assert.Equal(24_000_000, entry.Length));
    }

    [Fact]
    public void IncompressibleLogStartsNewVolumeWhenRemainingSpaceIsInsufficient()
    {
        AddFile("a.png", 23_700_000);
        var data = new byte[100_000];
        new Random(42).NextBytes(data);
        File.WriteAllBytes(Path.Combine(_source.FullName, "b.log"), data);

        var paths = Export(true);
        Assert.Equal(2, paths.Length);
        using var second = ZipFile.OpenRead(paths[1]);
        using var input = Assert.Single(second.Entries).Open();
        using var output = new MemoryStream();
        input.CopyTo(output);
        Assert.Equal(data, output.ToArray());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void StoredImagesAndCompressedLogsRespectSplitSetting(bool split)
    {
        AddFile("a.png", 12_000_000);
        AddFile("b.log", 14_000_000);
        AddFile("c.JPG", 12_000_000);

        var paths = Export(split);
        Assert.Equal(split ? 2 : 1, paths.Length);
        using var first = ZipFile.OpenRead(paths[0]);
        Assert.Equal(split ? 2 : 3, first.Entries.Count);
        Assert.NotNull(first.GetEntry("b.log"));
        if (split)
        {
            using var second = ZipFile.OpenRead(paths[1]);
            Assert.Equal("c.JPG", Assert.Single(second.Entries).FullName);
            Assert.All(paths, path => Assert.True(new FileInfo(path).Length <= 23_750_000));
        }
    }

    private void AddFile(string name, long size)
    {
        using var file = File.Create(Path.Combine(_source.FullName, name));
        file.SetLength(size);
    }

    private string[] Export(bool split)
    {
        var paths = FileLogExporter.CreateArchiveVolumes(_source.FullName, split);
        _archiveDirectory = Path.GetDirectoryName(paths[0]);
        return paths.ToArray();
    }

    public void Dispose()
    {
        _source.Delete(true);
        if (_archiveDirectory != null)
            Directory.Delete(_archiveDirectory, true);
    }
}
