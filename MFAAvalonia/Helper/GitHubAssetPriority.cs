using System;
using System.Text.RegularExpressions;

namespace MFAAvalonia.Helper;

internal static class GitHubAssetPriority
{
    // Match whole labels, not project names. Keep x86_64 together before splitting on '_'.
    private static readonly Regex Labels = new(@"[a-z0-9]+", RegexOptions.CultureInvariant);

    public static int Rank(string? name, string os, string family, string arch)
    {
        if (string.IsNullOrWhiteSpace(name)) return -1;
        var file = name.ToLowerInvariant();
        if (file.EndsWith(".apk", StringComparison.Ordinal) != (os == "android")
            || file.EndsWith(".sha256", StringComparison.Ordinal) || file.EndsWith(".sig", StringComparison.Ordinal)
            || file.EndsWith(".sha512", StringComparison.Ordinal) || file.EndsWith(".asc", StringComparison.Ordinal))
            return -1;

        var platform = 0;
        var architecture = false;
        var host = 1; // MFA > unlabelled > MXU within a compatibility tier.
        foreach (Match match in Labels.Matches(file.Replace("x86_64", "x64")))
        {
            var label = match.Value switch
            {
                "windows" => "win",
                "macos" or "mac" or "darwin" => "osx",
                "debian" or "ubuntu" => "linux",
                "amd64" => "x64",
                "aarch64" => "arm64",
                "i386" or "i686" => "x86",
                "armv7" or "armv7a" or "armeabi" => "arm",
                _ => match.Value
            };
            switch (label)
            {
                case "win" or "osx" or "linux" or "android" or "unix" or "bsd" or "freebsd":
                    if (label == os) platform = 2;
                    else if (label == family) platform = Math.Max(platform, 1);
                    else return -1;
                    break;
                case "x64" or "x86" or "arm64" or "arm":
                    if (label != arch) return -1;
                    architecture = true;
                    break;
                case "mfa":
                    host = 2;
                    break;
                case "mxu" when host != 2:
                    host = 0;
                    break;
            }
        }

        // Keep unlabelled desktop packages as a last resort. Android requires a target label.
        if (os == "android" && platform == 0 && !architecture) return -1;
        return platform * 6 + (architecture ? 3 : 0) + host;
    }
}
