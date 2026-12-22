using MFAAvalonia.Helper;
using Xunit;

namespace MFAAvalonia.Core.Tests;

public class GitHubAssetPriorityTests
{
    private static int Win(string? name) => GitHubAssetPriority.Rank(name, "win", "windows", "x64");

    [Theory]
    [InlineData("maapvz-mfa-win-x86_64-v1.5.8-beta.5.zip")]
    [InlineData("maapvz_MfA_Windows_AMD64.zip")]
    [InlineData("MFA.win-x64.zip")]
    public void PreferMfaWithinSameTarget(string name)
    {
        Assert.True(Win(name) > Win("maapvz-mxu-win-x86_64-v1.5.8-beta.5.zip"));
    }

    [Theory]
    [InlineData("app-mfa-linux-x64.zip")]
    [InlineData("app-mfa-win-arm64.zip")]
    [InlineData("app-mfa-windows-x86.zip")]
    [InlineData("app-mfa-macos-x64.zip")]
    [InlineData("app-mfa-x64.apk")]
    [InlineData("app-mfa-win-x64.zip.sha256")]
    [InlineData(null)]
    public void RejectIncompatibleEvenWhenOnlyCandidate(string? name) => Assert.True(Win(name) < 0);

    [Fact]
    public void UnlabelledMaaPvzPackageBeatsExplicitMxuAtEqualCompatibility()
    {
        var plain = Win("MaaPVZ-win-x86_64-v1.5.8-beta.4.zip");
        Assert.True(plain > Win("MaaPVZ-MXU-win-x86_64-v1.5.8-beta.4.zip"));
        Assert.True(Win("MaaPVZ-MFA-win-x86_64-v1.5.8-beta.4.zip") > plain);
    }

    [Fact]
    public void SpecificityBeatsHostAndGenericRemainsFallback()
    {
        Assert.True(Win("app-mxu-win-x64.zip") > Win("app-mfa-win.zip"));
        Assert.True(Win("app.zip") >= 0);
        Assert.Equal(Win("app-win-x64.zip"), Win("app-mfadata-win-x64.zip"));
    }

    [Theory]
    [InlineData("app-unix-aarch64.tar.gz", "linux", "unix", "arm64", true)]
    [InlineData("app-ubuntu-arm64.zip", "osx", "unix", "arm64", false)]
    [InlineData("app-win-x86_64.zip", "win", "windows", "x86", false)]
    [InlineData("app-android-arm64-v8a.apk", "android", "android", "arm64", true)]
    [InlineData("app-mfa-android-x64.apk", "android", "android", "arm64", false)]
    [InlineData("app-mfa.apk", "android", "android", "arm64", false)]
    [InlineData("app-android-arm64.zip", "android", "android", "arm64", false)]
    public void RespectTarget(string name, string os, string family, string arch, bool accepted) =>
        Assert.Equal(accepted, GitHubAssetPriority.Rank(name, os, family, arch) >= 0);
}
