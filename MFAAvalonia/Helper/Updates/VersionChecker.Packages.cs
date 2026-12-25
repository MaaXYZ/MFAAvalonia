using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Notifications;
using Avalonia.Layout;
using Avalonia.Media;
using MaaFramework.Binding.Interop.Native;
using MFAAvalonia.Configuration;
using MFAAvalonia.Extensions;
using MFAAvalonia.Extensions.MaaFW;
using MFAAvalonia.Helper.Converters;
using MFAAvalonia.Helper.ValueType;
using MFAAvalonia.ViewModels.UsersControls.Settings;
using MFAAvalonia.ViewModels.Windows;
using MFAAvalonia.Views.UserControls;
using MFAAvalonia.Views.Windows;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Semver;
using SharpCompress.Archives;
using SukiUI.Controls;
using SukiUI.Dialogs;
using SukiUI.Enums;
using SukiUI.Toasts;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Security;
using System.Net.Sockets;
using System.Numerics;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace MFAAvalonia.Helper;
#pragma warning  disable CS1998 // 此异步方法缺少 "await" 运算符，将以同步方式运行。
#pragma warning  disable CS4014 // 由于此调用不会等待，因此在此调用完成之前将会继续执行当前方法。
public static partial class VersionChecker
{
    public sealed record LocalResourcePackageInspection(
        bool HasInterface,
        bool IsValid,
        string ResourceName,
        string CurrentVersion,
        string PackageVersion,
        string ErrorMessage);

    public static bool IsSupportedLocalResourcePackage(string packagePath)
    {
        if (string.IsNullOrWhiteSpace(packagePath))
            return false;

        var fileName = Path.GetFileName(packagePath);
        return fileName.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)
               || fileName.EndsWith(".tar", StringComparison.OrdinalIgnoreCase)
               || fileName.EndsWith(".tar.gz", StringComparison.OrdinalIgnoreCase)
               || fileName.EndsWith(".tgz", StringComparison.OrdinalIgnoreCase)
               || fileName.EndsWith(".rar", StringComparison.OrdinalIgnoreCase);
    }

    public static Task<LocalResourcePackageInspection> InspectLocalResourcePackageAsync(string packagePath) =>
        Task.Run(() => InspectLocalResourcePackage(packagePath));

    private static LocalResourcePackageInspection InspectLocalResourcePackage(string packagePath)
    {
        var currentName = MaaProcessor.Interface?.Name?.Trim() ?? string.Empty;
        var currentRid = MaaProcessor.Interface?.RID?.Trim() ?? string.Empty;
        var currentVersion = MaaProcessor.Interface?.Version?.Trim() ?? string.Empty;

        try
        {
            if (!File.Exists(packagePath) || !IsSupportedLocalResourcePackage(packagePath))
                return new(false, false, string.Empty, currentVersion, string.Empty, string.Empty);

            using var archive = ArchiveFactory.Open(packagePath);
            var entries = archive.Entries
                .Where(entry => !entry.IsDirectory)
                .Select(entry => new
                {
                    Entry = entry,
                    Path = NormalizeArchiveEntryPath(entry.Key)
                })
                .Where(item => !string.IsNullOrWhiteSpace(item.Path))
                .ToList();

            var interfaceEntry = entries
                .Where(item => IsSupportedPackageInterfacePath(item.Path))
                .OrderBy(item => item.Path.Count(character => character == '/'))
                .FirstOrDefault();
            if (interfaceEntry == null)
                return new(false, false, string.Empty, currentVersion, string.Empty, string.Empty);

            var packageRoot = interfaceEntry.Path[..^"interface.json".Length];
            var hasResourceContent = entries.Any(item =>
                item.Path.StartsWith($"{packageRoot}resource/", StringComparison.OrdinalIgnoreCase));
            var hasIncrementalManifest = entries.Any(item =>
                item.Path.Equals($"{packageRoot}changes.json", StringComparison.OrdinalIgnoreCase));
            if (!hasResourceContent && !hasIncrementalManifest)
            {
                return new(true, false, string.Empty, currentVersion, string.Empty,
                    LangKeys.DroppedResourcePackageInvalid.ToLocalization());
            }

            JObject packageInterface;
            try
            {
                using var entryStream = interfaceEntry.Entry.OpenEntryStream();
                using var reader = new StreamReader(entryStream, Encoding.UTF8, true);
                packageInterface = JObject.Parse(reader.ReadToEnd(), new JsonLoadSettings
                {
                    CommentHandling = CommentHandling.Ignore,
                    LineInfoHandling = LineInfoHandling.Load
                });
            }
            catch (Exception ex)
            {
                LoggerHelper.Warning($"拖拽资源包 interface.json 解析失败：文件={packagePath}，原因={ex.Message}");
                return new(true, false, string.Empty, currentVersion, string.Empty,
                    LangKeys.DroppedResourcePackageInvalid.ToLocalization());
            }

            var packageName = packageInterface["name"]?.ToString().Trim() ?? string.Empty;
            var packageRid = packageInterface["mirrorchyan_rid"]?.ToString().Trim() ?? string.Empty;
            var packageVersion = packageInterface["version"]?.ToString().Trim() ?? string.Empty;
            var displayName = !string.IsNullOrWhiteSpace(packageName)
                ? packageName
                : !string.IsNullOrWhiteSpace(currentName)
                    ? currentName
                    : packageRid;

            if (!string.IsNullOrWhiteSpace(currentRid) && !string.IsNullOrWhiteSpace(packageRid))
            {
                if (!packageRid.Equals(currentRid, StringComparison.OrdinalIgnoreCase))
                {
                    return new(true, false, displayName, currentVersion, packageVersion,
                        LangKeys.DroppedResourceRidMismatch.ToLocalizationFormatted(false, packageRid, currentRid));
                }
            }
            else if (string.IsNullOrWhiteSpace(currentName)
                     || string.IsNullOrWhiteSpace(packageName)
                     || !packageName.Equals(currentName, StringComparison.OrdinalIgnoreCase))
            {
                return new(true, false, displayName, currentVersion, packageVersion,
                    LangKeys.DroppedResourceNameMismatch.ToLocalizationFormatted(false, packageName, currentName));
            }

            if (!TryCompareVersions(packageVersion, currentVersion, out var versionComparison))
            {
                return new(true, false, displayName, currentVersion, packageVersion,
                    LangKeys.DroppedResourcePackageInvalid.ToLocalization());
            }

            if (versionComparison < 0)
            {
                return new(true, false, displayName, currentVersion, packageVersion,
                    LangKeys.DroppedResourceVersionTooLow.ToLocalizationFormatted(false, packageVersion, currentVersion));
            }

            // TODO: Use the currently loaded MaaFramework to preflight package resources and agents.
            return new(true, true, displayName, currentVersion, packageVersion, string.Empty);
        }
        catch (Exception ex)
        {
            LoggerHelper.Error($"检查拖拽资源包失败：文件={packagePath}，原因={ex.Message}", ex);
            return new(false, false, string.Empty, currentVersion, string.Empty, string.Empty);
        }
    }

    private static string NormalizeArchiveEntryPath(string entryPath) =>
        (entryPath ?? string.Empty).Replace('\\', '/').TrimStart('/');

    private static bool IsSupportedPackageInterfacePath(string entryPath)
    {
        var segments = entryPath.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (segments.Length == 1)
            return segments[0].Equals("interface.json", StringComparison.OrdinalIgnoreCase);
        if (segments.Length == 2)
            return segments[1].Equals("interface.json", StringComparison.OrdinalIgnoreCase);
        return segments.Length == 3
               && segments[1].Equals("assets", StringComparison.OrdinalIgnoreCase)
               && segments[2].Equals("interface.json", StringComparison.OrdinalIgnoreCase);
    }

    private static string GetLocalPackageExtractDirectory(string localPackagePath)
    {
        var normalizedPackagePath = Path.GetFullPath(localPackagePath);
        var pathHash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(normalizedPackagePath)))[..12]
            .ToLowerInvariant();
        return Path.Combine(AppPaths.TempResourceUpdateDirectory, $"local_package_{pathHash}_extracted");
    }

    private static async Task UpdateResourceFromLocalPackageCoreAsync(string packagePath, string currentVersion)
    {
        var extractDirectory = GetLocalPackageExtractDirectory(packagePath);
        try
        {
            await UpdateResource(
                    false,
                    currentVersion: currentVersion,
                    localPackagePath: packagePath)
                .ConfigureAwait(false);
        }
        finally
        {
            CleanupLocalPackageExtractDirectory(extractDirectory);
        }
    }

    private static void CleanupLocalPackageExtractDirectory(string extractDirectory)
    {
        try
        {
            if (!Directory.Exists(extractDirectory))
                return;

            Directory.Delete(extractDirectory, true);
            LoggerHelper.Info($"已清理本地资源包解压目录：目录={extractDirectory}");
        }
        catch (Exception ex)
        {
            // App startup also clears temp_res, so a locked directory is cleaned on the next launch.
            LoggerHelper.Warning($"清理本地资源包解压目录失败，将在下次启动时重试：目录={extractDirectory}，原因={ex.Message}");
        }
    }

    public class MirrorChangesJson
    {
        [JsonProperty("modified")] public List<string>? Modified;
        [JsonProperty("deleted")] public List<string>? Deleted;
        [JsonProperty("added")] public List<string>? Added;
        [JsonProperty("deleted_dir")] public List<string>? DeletedDirectories;
        [JsonProperty("added_dir")] public List<string>? AddedDirectories;
        [JsonExtensionData]
        public Dictionary<string, object>? AdditionalData { get; set; } = new();
    }

    private static bool ValidateExtractedResourcePackage(
        string tempExtractDir,
        bool isIncrementalPackage,
        out string originPath,
        out string interfacePath,
        out string resourceDirPath,
        out string validationMessage)
    {
        var candidateRoots = GetResourcePackageCandidateRoots(tempExtractDir);

        originPath = tempExtractDir;
        interfacePath = Path.Combine(tempExtractDir, "interface.json");
        resourceDirPath = Path.Combine(tempExtractDir, "resource");
        validationMessage = string.Empty;

        if (!isIncrementalPackage
            && TryFindFullResourcePackageRoot(tempExtractDir, out var fullPackageRoot,
                out var fullPackageInterfacePath, out var fullPackageResourcePath))
        {
            originPath = fullPackageRoot;
            interfacePath = fullPackageInterfacePath;
            resourceDirPath = fullPackageResourcePath;
        }
        else foreach (var candidateRoot in candidateRoots)
        {
            var candidateInterfacePath = Path.Combine(candidateRoot, "interface.json");
            var candidateResourcePath = Path.Combine(candidateRoot, "resource");
            var hasInterface = File.Exists(candidateInterfacePath);
            var hasResourceDir = Directory.Exists(candidateResourcePath);
            var hasChanges = File.Exists(Path.Combine(candidateRoot, "changes.json"));
            var hasPatchFiles = Directory.Exists(candidateRoot)
                && Directory.EnumerateFiles(candidateRoot, "*", SearchOption.AllDirectories)
                    .Any(file => !Path.GetFileName(file).Equals("changes.json", StringComparison.OrdinalIgnoreCase));

            if (hasInterface || hasResourceDir || hasChanges || hasPatchFiles)
            {
                originPath = candidateRoot;
                interfacePath = candidateInterfacePath;
                resourceDirPath = candidateResourcePath;
                break;
            }
        }

        if (!Directory.Exists(originPath))
        {
            validationMessage = $"资源包目录不存在: {originPath}";
            return false;
        }

        if (!isIncrementalPackage && !File.Exists(interfacePath))
        {
            validationMessage = "资源包缺少 interface.json";
            return false;
        }

        if (!isIncrementalPackage && !Directory.Exists(resourceDirPath))
        {
            validationMessage = "资源包缺少 resource 目录";
            return false;
        }

        if (File.Exists(interfacePath))
        {
            try
            {
                _ = JObject.Parse(File.ReadAllText(interfacePath), new JsonLoadSettings
                {
                    CommentHandling = CommentHandling.Ignore,
                    LineInfoHandling = LineInfoHandling.Load
                });
            }
            catch (Exception ex)
            {
                validationMessage = $"资源包中的 interface.json 无法解析: {ex.Message}";
                return false;
            }
        }

        if (isIncrementalPackage)
        {
            bool hasResourceDir = Directory.Exists(resourceDirPath);
            bool hasInterface = File.Exists(interfacePath);
            bool hasPatchFiles = Directory.EnumerateFiles(originPath, "*", SearchOption.AllDirectories)
                .Any(file => !Path.GetFileName(file).Equals("changes.json", StringComparison.OrdinalIgnoreCase));

            if (!hasResourceDir && !hasInterface && !hasPatchFiles)
            {
                validationMessage = "增量资源包不包含可应用的更新内容";
                return false;
            }
        }

        return true;
    }

    private static bool TryCompareVersions(string leftVersion, string rightVersion, out int comparison)
    {
        comparison = 0;
        if (string.IsNullOrWhiteSpace(leftVersion) || string.IsNullOrWhiteSpace(rightVersion))
            return false;

        const string versionPattern = @"^[vV]?\d+(?:\.\d+)?(?:\.\d+)?(?:-[0-9a-zA-Z\-\.]+)?(?:\+[0-9a-zA-Z\-\.]+)?$";
        if (!Regex.IsMatch(leftVersion.Trim(), versionPattern)
            || !Regex.IsMatch(rightVersion.Trim(), versionPattern))
            return false;

        try
        {
            comparison = ParseAndNormalizeVersion(leftVersion).ComparePrecedenceTo(ParseAndNormalizeVersion(rightVersion));
            return true;
        }
        catch (Exception ex)
        {
            LoggerHelper.Warning($"比较拖拽资源包版本失败：package={leftVersion}, current={rightVersion}, reason={ex.Message}");
            return false;
        }
    }

    private static IReadOnlyList<string> GetResourcePackageCandidateRoots(string extractDirectory)
    {
        var candidateRoots = new List<string>
        {
            extractDirectory,
            Path.Combine(extractDirectory, "assets")
        };

        try
        {
            var directChildDirectories = Directory.Exists(extractDirectory)
                ? Directory.GetDirectories(extractDirectory, "*", SearchOption.TopDirectoryOnly)
                : [];

            if (directChildDirectories.Length == 1)
            {
                candidateRoots.Add(directChildDirectories[0]);
                candidateRoots.Add(Path.Combine(directChildDirectories[0], "assets"));
            }
        }
        catch
        {
            // Ignore probing failures and fall back to the direct package roots.
        }

        return candidateRoots
            .Where(path => !string.IsNullOrWhiteSpace(path))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private static bool TryFindFullResourcePackageRoot(
        string extractDirectory,
        out string packageRoot,
        out string interfacePath,
        out string resourceDirectory)
    {
        foreach (var candidateRoot in GetResourcePackageCandidateRoots(extractDirectory))
        {
            var candidateInterface = Path.Combine(candidateRoot, "interface.json");
            var candidateResource = Path.Combine(candidateRoot, "resource");
            if (!File.Exists(candidateInterface) || !Directory.Exists(candidateResource))
                continue;

            packageRoot = candidateRoot;
            interfacePath = candidateInterface;
            resourceDirectory = candidateResource;
            return true;
        }

        packageRoot = extractDirectory;
        interfacePath = Path.Combine(extractDirectory, "interface.json");
        resourceDirectory = Path.Combine(extractDirectory, "resource");
        return false;
    }
}
