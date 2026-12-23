using MFAAvalonia.Helper;
using System;
using System.IO;
using System.Reflection;
using Xunit;

namespace MFAAvalonia.OptionDefaults.Tests;

public class UpdatePythonMetadataTests
{
    [Theory]
    [InlineData("python/Lib/site-packages")]
    [InlineData("python/lib/python3.13/site-packages")]
    public void FullPackageRemovesOnlySupersededMetadataAndCommits(string sitePackages)
    {
        using var fixture = new UpdateFixture();
        var old = fixture.Metadata(fixture.Target, sitePackages, "maafw-5.12.2", "MaaFw", "5.12.2");
        var unrelated = fixture.Metadata(fixture.Target, sitePackages, "user_library-1.0", "user-library", "1.0");
        var incoming = fixture.Metadata(fixture.Source, sitePackages, "maafw-5.15.0", "MaaFw", "5.15.0");
        using (var transaction = fixture.Transaction())
        {
            fixture.Clean(transaction);
            Assert.False(Directory.Exists(old));
            Assert.True(File.Exists(Path.Combine(unrelated, "METADATA")));
            Assert.True(File.Exists(Path.Combine(incoming, "METADATA")));
            transaction.GetType().GetMethod("Commit")!.Invoke(transaction, null);
        }
        Assert.False(Directory.Exists(old));
        Assert.Empty(Directory.GetDirectories(fixture.Temp));
    }

    [Fact]
    public void FailedUpdateRestoresTheEntireOldMetadataDirectory()
    {
        using var fixture = new UpdateFixture();
        const string site = "python/Lib/site-packages";
        var old = fixture.Metadata(fixture.Target, site, "maafw-5.12.2", "MaaFw", "5.12.2");
        fixture.Metadata(fixture.Source, site, "maafw-5.15.0", "MaaFw", "5.15.0");
        Directory.CreateDirectory(Path.Combine(old, "licenses"));
        File.WriteAllText(Path.Combine(old, "licenses", "LICENSE"), "original license");
        using (var transaction = fixture.Transaction())
        {
            fixture.Clean(transaction);
            Assert.False(Directory.Exists(old));
            // Dispose without Commit simulates a later payload-copy failure.
        }
        Assert.Contains("Version: 5.12.2", File.ReadAllText(Path.Combine(old, "METADATA")));
        Assert.Equal("original license", File.ReadAllText(Path.Combine(old, "licenses", "LICENSE")));
    }

    [Theory]
    [InlineData("some-package", "Some_Package")]
    [InlineData("some.package", "some-package")]
    public void DistributionNamesUsePythonNormalization(string installedName, string incomingName)
    {
        using var fixture = new UpdateFixture();
        const string site = "python/Lib/site-packages";
        var old = fixture.Metadata(fixture.Target, site, "some_package-1.0", installedName, "1.0");
        fixture.Metadata(fixture.Source, site, "some_package-2.0", incomingName, "2.0");
        using var transaction = fixture.Transaction();
        fixture.Clean(transaction);
        Assert.False(Directory.Exists(old));
    }

    [Fact]
    public void ResourceOnlyPackageLeavesPythonUntouched()
    {
        using var fixture = new UpdateFixture();
        var old = fixture.Metadata(fixture.Target, "python/Lib/site-packages", "maafw-5.12.2", "MaaFw", "5.12.2");
        using var transaction = fixture.Transaction();
        fixture.Clean(transaction);
        Assert.True(File.Exists(Path.Combine(old, "METADATA")));
    }

    [Fact]
    public void SameVersionMetadataAndUnidentifiedDirectoriesArePreserved()
    {
        using var fixture = new UpdateFixture();
        const string site = "python/Lib/site-packages";
        var same = fixture.Metadata(fixture.Target, site, "maafw-5.15.0", "MaaFw", "5.15.0");
        fixture.Metadata(fixture.Source, site, "maafw-5.15.0", "MaaFw", "5.15.0");
        var unidentified = Path.Combine(fixture.Target, site, "broken-1.0.dist-info");
        Directory.CreateDirectory(unidentified);
        using var transaction = fixture.Transaction();
        fixture.Clean(transaction);
        Assert.True(File.Exists(Path.Combine(same, "METADATA")));
        Assert.True(Directory.Exists(unidentified));
    }

    private sealed class UpdateFixture : IDisposable
    {
        private readonly string _root = Path.Combine(Path.GetTempPath(), "mfa-python-update-" + Guid.NewGuid().ToString("N"));
        public string Source => Path.Combine(_root, "package");
        public string Target => Path.Combine(_root, "installed");
        public string Temp => Path.Combine(_root, "temp");

        public UpdateFixture() => Directory.CreateDirectory(Source);

        public string Metadata(string root, string site, string folder, string name, string version)
        {
            var path = Path.Combine(root, site, folder + ".dist-info");
            Directory.CreateDirectory(path);
            File.WriteAllText(Path.Combine(path, "METADATA"), $"Metadata-Version: 2.4\nName: {name}\nVersion: {version}\n");
            return path;
        }

        public IDisposable Transaction() => (IDisposable)Activator.CreateInstance(
            typeof(VersionChecker).GetNestedType("UpdateFileTransaction", BindingFlags.NonPublic)!, Temp)!;

        public void Clean(IDisposable transaction) => typeof(VersionChecker)
            .GetMethod("RemoveSupersededPythonMetadata", BindingFlags.Static | BindingFlags.NonPublic)!
            .Invoke(null, [Source, Target, transaction]);

        public void Dispose() => Directory.Delete(_root, recursive: true);
    }
}
