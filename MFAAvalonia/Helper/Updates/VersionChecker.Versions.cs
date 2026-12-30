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
    public static void CheckMinVersion()
    {
        if (IsNewVersionAvailable(GetMinVersion(), GetLocalVersion()))
        {
            Instances.DialogManager.CreateDialog().OfType(NotificationType.Warning).WithContent(LangKeys.UiVersionBelowResourceRequirement.ToLocalizationFormatted(false, GetLocalVersion(), GetMinVersion()))
                .WithActionButton(LangKeys.Ok.ToLocalization(), dialog => { }, true).TryShow();
        }
    }
    public static async Task CheckForCdkAsync(bool isGithub = true)
    {
        if (isGithub) return;
        try
        {
            await GetDownloadUrlFromMirrorAsync("v0.0.0", "MFAAvalonia", CDK(), onlyCheck: false, saveAnnouncement: false);
        }
        catch (Exception)
        {
        }
    }

    private static object CreateUpdateToastContent(string subject, string latestVersion)
    {
        var summary = subject + LangKeys.NewVersionAvailableLatestVersion.ToLocalization() + latestVersion;
        var releasePath = Path.Combine(AppPaths.ResourceDirectory, ChangelogViewModel.ReleaseFileName);

        try
        {
            if (File.Exists(releasePath))
            {
                var release = File.ReadAllText(releasePath);
                if (!string.IsNullOrWhiteSpace(release) && !release.Trim().Equals("placeholder", StringComparison.OrdinalIgnoreCase))
                    return new UpdateToastContentView($"{summary}\n\n{release}");
            }
        }
        catch (Exception ex)
        {
            LoggerHelper.Warning($"读取更新说明失败：{ex.Message}");
        }

        return summary;
    }

    public static async Task CheckForResourceUpdatesAsync(
        bool isGithub = true,
        bool notifyWhenUpToDate = true,
        bool notifyOnError = true)
    {
        Instances.RootViewModel.SetUpdating(true);
        var url = MaaProcessor.Interface?.Github ?? MaaProcessor.Interface?.Url ?? string.Empty;

        string[] strings = [];
        try
        {
            if (isGithub)
            {
                if (string.IsNullOrWhiteSpace(url))
                {
                    ToastHelper.Info(LangKeys.CurrentResourcesNotSupportGitHub.ToLocalization());
                    Instances.RootViewModel.SetUpdating(false);
                    return;
                }
                strings = GetRepoFromUrl(url);
            }
            var resourceVersion = GetResourceVersion();
            if (string.IsNullOrWhiteSpace(resourceVersion))
            {
                Instances.RootViewModel.SetUpdating(false);
                return;
            }

            string latestVersion = string.Empty;
            string sha256 = string.Empty;
            if (isGithub)
            {
                var result = await GetLatestVersionAndDownloadUrlFromGithubAsync(strings[0], strings[1], true, currentVersion: resourceVersion).ConfigureAwait(false);
                latestVersion = result.latestVersion;
                sha256 = result.sha256;
            }
            else
                (_, latestVersion, sha256, _) = await GetDownloadUrlFromMirrorAsync(resourceVersion, GetResourceID(), CDK(), onlyCheck: true, currentVersion: resourceVersion).ConfigureAwait(false);

            if (string.IsNullOrWhiteSpace(latestVersion))
            {
                Instances.RootViewModel.SetUpdating(false);
                return;
            }

            if (IsNewVersionAvailable(latestVersion, resourceVersion))
            {
                DispatcherHelper.PostOnMainThread(() =>
                {
                    Instances.RootViewModel.WindowUpdateInfo = LangKeys.MirrorChyanResourceUpdateShortTip.ToLocalizationFormatted(false, latestVersion);

                    Instances.ToastManager.CreateToast().WithTitle(LangKeys.UpdateResource.ToLocalization())
                        .WithContent(CreateUpdateToastContent(
                            LangKeys.ResourceOption.ToLocalization(), latestVersion)).Dismiss().After(TimeSpan.FromSeconds(6))
                        .WithActionButton(LangKeys.Later.ToLocalization(), _ => { }, true, SukiButtonStyles.Basic)
                        .WithActionButton(LangKeys.Update.ToLocalization(), _ =>
                        {
                            if (!Instances.RootViewModel.IsUpdating)
                                UpdateResourceAsync();
                            else
                                ToastHelper.Warn(LangKeys.Warning.ToLocalization(), LangKeys.CurrentOtherUpdatingTask.ToLocalization());
                        }, true).Queue();
                });
                Instances.RootViewModel.TempResourceUpdateAction = () =>
                    DispatcherHelper.PostOnMainThread(() =>
                    {
                        Instances.ToastManager.CreateToast().WithTitle(LangKeys.UpdateResource.ToLocalization())
                            .WithContent(CreateUpdateToastContent(
                                LangKeys.ResourceOption.ToLocalization(), latestVersion)).Dismiss().After(TimeSpan.FromSeconds(6))
                            .WithActionButton(LangKeys.Later.ToLocalization(), _ => { }, true, SukiButtonStyles.Basic)
                            .WithActionButton(LangKeys.Update.ToLocalization(), _ =>
                            {
                                if (!Instances.RootViewModel.IsUpdating)
                                    UpdateResourceAsync();
                                else
                                    ToastHelper.Warn(LangKeys.Warning.ToLocalization(), LangKeys.CurrentOtherUpdatingTask.ToLocalization());
                            }, true).Queue();
                    });
            }
            else
            {
                if (notifyWhenUpToDate)
                    ToastHelper.Info(LangKeys.ResourcesAreLatestVersion.ToLocalization());
            }
            Instances.RootViewModel.SetUpdating(false);
        }
        catch (Exception ex)
        {
            Instances.RootViewModel.SetUpdating(false);
            if (notifyOnError)
            {
                if (ex.Message.Contains("resource not found"))
                    ToastHelper.Error(LangKeys.CurrentResourcesNotSupportMirror.ToLocalization());
                else
                    ToastHelper.Error(LangKeys.ErrorWhenCheck.ToLocalizationFormatted(true, "Resource"), ex.Message, -1);
            }
            LoggerHelper.Error($"检查资源更新失败：来源={(isGithub ? "GitHub" : "Mirror")}，原因={ex.Message}", ex);
        }
    }

    public static async Task CheckForMFAUpdatesAsync(bool isGithub = true)
    {
        try
        {
            Instances.RootViewModel.SetUpdating(true);
            var localVersion = GetLocalVersion();
            string latestVersion = string.Empty;
            string sha256 = string.Empty;
            if (isGithub)
            {
                var result = await GetLatestVersionAndDownloadUrlFromGithubAsync().ConfigureAwait(false);
                latestVersion = result.latestVersion;
                sha256 = result.sha256;
            }
            else
                (_, latestVersion, sha256, _) = await GetDownloadUrlFromMirrorAsync(localVersion, "MFAAvalonia", CDK(), isUI: true, onlyCheck: true).ConfigureAwait(false);
            var mirrocS = false;
            if (IsNewVersionAvailable(latestVersion, GetMaxVersion()))
            {
                latestVersion = GetMaxVersion();
                if (!isGithub) mirrocS = true;
            }
            if (mirrocS)
            {
                ToastHelper.Warn(LangKeys.Warning.ToLocalization(), LangKeys.SwitchUiUpdateSourceToGithub.ToLocalization());
            }
            else if (IsNewVersionAvailable(latestVersion, localVersion))
            {
                DispatcherHelper.PostOnMainThread(() =>
                {
                    Instances.ToastManager.CreateToast().WithTitle(LangKeys.SoftwareUpdate.ToLocalization())
                        .WithContent(CreateUpdateToastContent("MFA", latestVersion)).Dismiss().After(TimeSpan.FromSeconds(6))
                        .WithActionButton(LangKeys.Later.ToLocalization(), _ => { }, true, SukiButtonStyles.Basic)
                        .WithActionButton(LangKeys.Update.ToLocalization(), _ =>
                        {
                            if (!Instances.RootViewModel.IsUpdating)
                                UpdateMFAAsync();
                            else
                                ToastHelper.Warn(LangKeys.Warning.ToLocalization(), LangKeys.CurrentOtherUpdatingTask.ToLocalization());
                        }, true).Queue();
                });
            }
            else
            {
                ToastHelper.Info(LangKeys.MFAIsLatestVersion.ToLocalization());
            }

            Instances.RootViewModel.SetUpdating(false);
        }
        catch (Exception ex)
        {
            if (ex.Message.Contains("resource not found"))
                ToastHelper.Error(LangKeys.CurrentResourcesNotSupportMirror.ToLocalization());
            else
                ToastHelper.Error(LangKeys.ErrorWhenCheck.ToLocalizationFormatted(false, "MFA"), ex.Message);
            Instances.RootViewModel.SetUpdating(false);
            LoggerHelper.Error($"检查 MFA 更新失败：来源={(isGithub ? "GitHub" : "Mirror")}，原因={ex.Message}", ex);
        }
    }

    public static async Task<(string url, string latestVersion, string sha256)> GetLatestVersionAndDownloadUrlFromGithubAsync(
        string owner = "MaaXYZ",
        string repo = "MFAAvalonia",
        bool onlyCheck = false,
        string targetVersion = "",
        string currentVersion = "v0.0.0")
    {
        var versionType = repo.Equals("MFAAvalonia", StringComparison.OrdinalIgnoreCase)
            ? Instances.VersionUpdateSettingsUserControlModel.UIUpdateChannelIndex.ToVersionType()
            : Instances.VersionUpdateSettingsUserControlModel.ResourceUpdateChannelIndex.ToVersionType();
        string url = string.Empty;
        string latestVersion = string.Empty;
        string sha256 = string.Empty;
        if (string.IsNullOrWhiteSpace(owner) || string.IsNullOrWhiteSpace(repo))
            return (url, latestVersion, sha256);

        var releaseUrl = $"https://api.github.com/repos/{owner}/{repo}/releases";
        int page = 1;
        const int perPage = 30;
        using var httpClient = CreateHttpClientWithProxy();

        if (!string.IsNullOrWhiteSpace(Instances.VersionUpdateSettingsUserControlModel.GitHubToken))
        {
            httpClient.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(
                "Bearer",
                Instances.VersionUpdateSettingsUserControlModel.GitHubToken);
        }

        httpClient.DefaultRequestHeaders.UserAgent.TryParseAdd("request");
        httpClient.DefaultRequestHeaders.Accept.TryParseAdd("application/json");

        // 用于存储找到的最佳版本
        JToken? bestRelease = null;
        string bestVersion = string.Empty;

        while (page < 101)
        {
            var urlWithParams = $"{releaseUrl}?per_page={perPage}&page={page}";
            try
            {
                var response = await httpClient.GetAsync(urlWithParams).ConfigureAwait(false);
                if (response.IsSuccessStatusCode)
                {
                    string json = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
                    var tags = JArray.Parse(json);
                    if (tags.Count == 0)
                    {
                        break;
                    }
                    foreach (var tag in tags)
                    {
                        // 检查是否为预发布版本
                        if ((bool)tag["prerelease"] && versionType == VersionType.Stable)
                        {
                            continue;
                        }

                        var tagVersion = tag["tag_name"]?.ToString() ?? string.Empty;
                        if (string.IsNullOrEmpty(tagVersion)) continue;
                        // 检查版本类型是否符合更新渠道
                        var isAlpha = tagVersion.Contains("alpha", StringComparison.OrdinalIgnoreCase);
                        var isBeta = tagVersion.Contains("beta", StringComparison.OrdinalIgnoreCase);

                        // Alpha渠道：接受所有版本（alpha、beta、stable）
                        // Beta渠道：接受beta和stable版本，不接受alpha
                        // Stable渠道：只接受stable版本，不接受alpha和beta
                        if (isAlpha && versionType != VersionType.Alpha)
                        {
                            continue;
                        }
                        if (isBeta && versionType == VersionType.Stable)
                        {
                            continue;
                        }

                        // 如果指定了目标版本，直接查找该版本
                        if (!string.IsNullOrEmpty(targetVersion) && tagVersion.Trim().Equals(targetVersion.Trim(), StringComparison.OrdinalIgnoreCase))
                        {
                            latestVersion = tagVersion;
                            if (IsNewVersionAvailable(latestVersion, currentVersion))
                            {
                                if (onlyCheck && repo != "MFAAvalonia")
                                    SaveRelease(tag, "body");
                                if (!onlyCheck && repo != "MFAAvalonia")
                                    SaveChangelog(tag, "body");
                            }
                            (url, sha256) = await GetDownloadUrlFromGitHubReleaseAsync(latestVersion, owner, repo).ConfigureAwait(false);
                            return (url, latestVersion, sha256);
                        }

                        // 比较版本，找到符合条件的最新版本
                        if (string.IsNullOrEmpty(targetVersion))
                        {
                            if (string.IsNullOrEmpty(bestVersion) || IsNewVersionAvailable(tagVersion, bestVersion))
                            {
                                bestVersion = tagVersion;
                                bestRelease = tag;
                            }
                        }
                    }
                }
                else if (response.StatusCode == HttpStatusCode.Forbidden && response.ReasonPhrase?.Contains("403") == true)
                {
                    LoggerHelper.Error("GitHub API 速率限制已超出，请稍后再试。");
                    throw new Exception("GitHub API速率限制已超出，请稍后再试。");
                }
                else
                {
                    LoggerHelper.Error($"请求 GitHub 失败：状态码={(int)response.StatusCode} {response.StatusCode}，原因={response.ReasonPhrase}");
                    throw new Exception($"请求 GitHub 失败：状态码={(int)response.StatusCode} {response.StatusCode}，原因={response.ReasonPhrase}");
                }
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                LoggerHelper.Error($"处理 GitHub 响应失败：原因={e.Message}", e);
                throw new Exception($"处理 GitHub 响应失败：原因={e.Message}");
            }
            page++;
        }

        // 如果找到了最佳版本，返回它
        if (!string.IsNullOrEmpty(bestVersion) && bestRelease != null)
        {
            latestVersion = bestVersion;
            if (IsNewVersionAvailable(latestVersion, currentVersion))
            {
                if (onlyCheck && repo != "MFAAvalonia")
                    SaveRelease(bestRelease, "body");
                if (!onlyCheck && repo != "MFAAvalonia")
                    SaveChangelog(bestRelease, "body");
            }
            (url, sha256) = await GetDownloadUrlFromGitHubReleaseAsync(latestVersion, owner, repo).ConfigureAwait(false);
        }
        return (url, latestVersion, sha256);
    }

    private static string ExtractSha256FromDigest(string? digest)
    {
        if (string.IsNullOrEmpty(digest))
            return string.Empty;

        if (digest.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase))
        {
            // 提取冒号后的部分
            return digest.Substring(7);
        }

        return digest;
    }

    // 标准化操作系统标识
    private static (string os, string family) GetNormalizedOSInfo()
    {
        if (OperatingSystem.IsAndroid())
            return ("android", "android");

        if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
            return ("win", "windows");

        if (RuntimeInformation.IsOSPlatform(OSPlatform.OSX))
            // macOS/OS X 既属于"osx"具体系统，也属于"unix"家族
            return ("osx", "unix");

        if (RuntimeInformation.IsOSPlatform(OSPlatform.Linux))
            // Linux 属于"linux"具体系统，也属于"unix"家族
            return ("linux", "unix");

        // 其他类Unix系统（如FreeBSD）
        if (IsUnixLike())
            return ("unix", "unix");

        return ("unknown", "unknown");
    }

    // 辅助判断：是否为类Unix系统（非Windows）
    private static bool IsUnixLike()
    {
        var platform = RuntimeInformation.IsOSPlatform(OSPlatform.Windows)
            ? "windows"
            : RuntimeInformation.IsOSPlatform(OSPlatform.OSX)
                ? "osx"
                : RuntimeInformation.IsOSPlatform(OSPlatform.Linux)
                    ? "linux"
                    : "unknown";
        return platform != "windows" && platform != "unknown";
    }

    public static string GetNormalizedArchitecture()
    {
        return RuntimeInformation.ProcessArchitecture switch
        {
            Architecture.X64 => "x64", // 保持x64，不强制转为x86_64
            Architecture.Arm64 => "arm64", // 保持arm64，不强制转为aarch64
            Architecture.X86 => "x86",
            Architecture.Arm => "arm",
            _ => "unknown"
        };
    }

    private static async Task<(string downloadUrl, string sha256)> GetDownloadUrlFromGitHubReleaseAsync(string version, string owner, string repo)
    {
        string downloadUrl = string.Empty;
        string sha256 = string.Empty;
        // 获取系统信息（具体系统 + 家族）
        var (osPlatform, osFamily) = GetNormalizedOSInfo();
        var cpuArch = GetNormalizedArchitecture();
        LoggerHelper.Info($"目标系统：平台={osPlatform}，系统家族={osFamily}，架构={cpuArch}");

        var releaseUrl = $"https://api.github.com/repos/{owner}/{repo}/releases/tags/{version}";
        using var httpClient = CreateHttpClientWithProxy();
        httpClient.DefaultRequestHeaders.UserAgent.TryParseAdd("MFAComponentUpdater/1.0");
        httpClient.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));

        if (!string.IsNullOrWhiteSpace(Instances.VersionUpdateSettingsUserControlModel.GitHubToken))
        {
            httpClient.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(
                "Bearer",
                Instances.VersionUpdateSettingsUserControlModel.GitHubToken);
        }

        try
        {
            var response = await httpClient.GetAsync(releaseUrl).ConfigureAwait(false);
            if (response.IsSuccessStatusCode)
            {
                var jsonResponse = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
                var releaseData = JObject.Parse(jsonResponse);

                if (releaseData["assets"] is JArray { Count: > 0 } assets)
                {
                    var orderedAssets = assets
                        .Select(asset => new
                        {
                            // The API asset URL supports authenticated downloads for private repositories.
                            // Keep browser_download_url as a fallback for older/non-standard API responses.
                            Url = asset["url"]?.ToString() ?? asset["browser_download_url"]?.ToString(),
                            Name = asset["name"]?.ToString(),
                            Sha256 = ExtractSha256FromDigest(asset["digest"]?.ToString())
                        })
                        .Select(a => new { a.Url, a.Name, a.Sha256, Priority = GitHubAssetPriority.Rank(a.Name, osPlatform, osFamily, cpuArch) })
                        .Where(a => !string.IsNullOrWhiteSpace(a.Url) && a.Priority >= 0)
                        .OrderByDescending(a => a.Priority)
                        .ToList();

                    foreach (var asset in orderedAssets)
                        LoggerHelper.Info($"候选资产优先级：名称={asset.Name}，优先级={asset.Priority}");

                    var bestAsset = orderedAssets.FirstOrDefault();
                    downloadUrl = bestAsset?.Url ?? string.Empty;
                    sha256 = bestAsset?.Sha256 ?? string.Empty;
                }
            }
            else
            {
                LoggerHelper.Error($"请求 GitHub 失败：状态码={(int)response.StatusCode} {response.StatusCode}，原因={response.ReasonPhrase}");
                throw new Exception($"{response.StatusCode} - {response.ReasonPhrase}");
            }
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            LoggerHelper.Error($"处理 GitHub 响应失败：原因={e.Message}", e);
            throw;
        }
        return (downloadUrl, sha256);
    }


    private static async Task<(string Url, string LatestVersion, string Sha256, bool IsFull)> GetDownloadUrlFromMirrorAsync(string version,
        string resId,
        string cdk,
        string userAgent = "MFA",
        bool isUI = false,
        bool onlyCheck = false,
        string currentVersion = "v0.0.0",
        bool showResponse = false,
        bool saveAnnouncement = true
    )
    {
        var versionType = isUI ? Instances.VersionUpdateSettingsUserControlModel.UIUpdateChannelIndex.ToVersionType() : Instances.VersionUpdateSettingsUserControlModel.ResourceUpdateChannelIndex.ToVersionType();
        if (string.IsNullOrWhiteSpace(resId))
        {
            throw new Exception(LangKeys.CurrentResourcesNotSupportMirror.ToLocalization());
        }
        if (string.IsNullOrWhiteSpace(cdk) && !onlyCheck)
        {
            throw new Exception(LangKeys.MirrorCdkEmpty.ToLocalization());
        }
        var cdkD = onlyCheck ? string.Empty : $"cdk={cdk}&";
        var multiplatform = MaaProcessor.Interface?.Multiplatform == true;
        var os = OperatingSystem.IsAndroid() ? "android" :
            RuntimeInformation.IsOSPlatform(OSPlatform.Windows) ? "windows" :
            RuntimeInformation.IsOSPlatform(OSPlatform.Linux) ? "linux" :
            RuntimeInformation.IsOSPlatform(OSPlatform.OSX) ? "darwin" : "unknown";

        var arch = RuntimeInformation.ProcessArchitecture switch
        {
            Architecture.X86 => "386",
            Architecture.X64 => "amd64",
            Architecture.Arm => "arm",
            Architecture.Arm64 => "arm64",
            _ => "unknown"
        };
        var channel = versionType.GetName();
        var multiplatformString = multiplatform ? $"os={os}&arch={arch}&" : "";
        var current_version = version == "v0.0.0" ? "" : $"&current_version={version}";
        var releaseUrl = isUI
            ? $"https://mirrorchyan.com/api/resources/{resId}/latest?channel={channel}{current_version}&{cdkD}os={os}&arch={arch}&user_agent={userAgent}"
            : $"https://mirrorchyan.com/api/resources/{resId}/latest?channel={channel}{current_version}&{cdkD}{multiplatformString}user_agent={userAgent}";
        using var httpClient = CreateHttpClientWithProxy();
        httpClient.DefaultRequestHeaders.UserAgent.TryParseAdd("request");
        httpClient.DefaultRequestHeaders.Accept.TryParseAdd("application/json");

        try
        {
            using var response = await httpClient.GetAsync(releaseUrl).ConfigureAwait(false);
            var jsonResponse = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
            var responseData = JObject.Parse(jsonResponse);
            if (!onlyCheck)
                LoggerHelper.Info($"镜像接口原始响应摘要：长度={jsonResponse.Length}");
            Exception? exception = null;
            // 处理 HTTP 状态码
            if (!response.IsSuccessStatusCode)
            {
                exception = HandleHttpError(response.StatusCode, responseData);
            }

            // 处理业务错误码
            var responseCode = (int)responseData["code"]!;
            if (responseCode != 0)
            {
                HandleBusinessError(responseCode, responseData);
            }

            // 成功处理
            var data = responseData["data"]!;


            var url = data["url"]?.ToString() ?? string.Empty;
            var latestVersion = data["version_name"]?.ToString() ?? string.Empty;
            var sha256 = data["sha256"]?.ToString() ?? string.Empty;
            var updateType = data["update_type"]?.ToString() ?? string.Empty;
            var isFull = updateType.Equals("full", StringComparison.OrdinalIgnoreCase);
            LoggerHelper.Info($"Mirror 更新响应：rid={resId}，平台={os}，架构={arch}，版本={latestVersion}，类型={updateType}，返回平台={data["os"]}，返回架构={data["arch"]}，APK={url.EndsWith(".apk", StringComparison.OrdinalIgnoreCase)}，SHA256={(string.IsNullOrWhiteSpace(sha256) ? "缺失" : "存在")}");

            if (OperatingSystem.IsAndroid() && isUI && !url.EndsWith(".apk", StringComparison.OrdinalIgnoreCase))
                throw new Exception("Android Mirror 更新资产不是 APK，已拒绝下载。");

            // 解析并存储 CDK 过期时间戳
            if (data["cdk_expired_time"] != null && long.TryParse(data["cdk_expired_time"]?.ToString(), out var cdkExpiredTime))
            {
                await DispatcherHelper.RunOnMainThreadAsync(() =>
                    Instances.VersionUpdateSettingsUserControlModel.CdkExpiredTime = cdkExpiredTime).ConfigureAwait(false);
                LoggerHelper.Info($"CDK 过期时间戳：{cdkExpiredTime}");
            }

            if (showResponse)
            {
                // 记录从 mirror 返回的关键信息
                LoggerHelper.Info($"镜像返回信息摘要：长度={jsonResponse.Length}");
                LoggerHelper.Info($"更新类型：类型={updateType}，是否全量更新={isFull}");
            }

            if (IsNewVersionAvailable(latestVersion, currentVersion) && saveAnnouncement)
            {
                if (onlyCheck && !isUI && data != null)
                {
                    SaveRelease(data, "release_note");
                }
                if (!onlyCheck && !isUI && data != null)
                {
                    SaveChangelog(data, "release_note");
                }
            }
            if (exception != null)
                throw exception;

            return (url, latestVersion, sha256, isFull);
        }
        catch (HttpRequestException ex)
        {
            throw new Exception($"NetworkError: {ex.Message}".ToLocalization(), ex);
        }
    }

    #region 错误处理逻辑

    private static Exception HandleHttpError(HttpStatusCode statusCode, JObject responseData)
    {
        var errorMsg = responseData["msg"]?.ToString() ?? LangKeys.UnknownError.ToLocalization();

        switch (statusCode)
        {
            case HttpStatusCode.BadRequest: // 400
                return new Exception($"InvalidRequest: {errorMsg}".ToLocalization());

            case HttpStatusCode.Forbidden: // 403
                return new Exception($"AccessDenied: {errorMsg}".ToLocalization());

            case HttpStatusCode.NotFound: // 404
                return new Exception($"ResourceNotFound: {errorMsg}".ToLocalization());

            default:
                return new Exception($"ServerError: [{(int)statusCode}] {errorMsg}".ToLocalization());
        }
    }

    private static void HandleBusinessError(int code, JObject responseData)
    {
        var errorMsg = responseData["msg"]?.ToString() ?? LangKeys.UndefinedError.ToLocalization();

        switch (code)
        {
            // 参数错误系列 (400)
            case 1001:
                throw new Exception($"InvalidParams: {errorMsg}".ToLocalization());

            // CDK 相关错误 (403)
            case 7001:
                throw new Exception("MirrorCdkExpired".ToLocalization());
            case 7002:
                throw new Exception("MirrorCdkInvalid".ToLocalization());
            case 7003:
                throw new Exception("MirrorUseLimitReached".ToLocalization());
            case 7004:
                throw new Exception("MirrorCdkMismatch".ToLocalization());
            case 7005:
                throw new Exception("MirrorCDKBanned".ToLocalization());
            // 资源相关错误 (404)
            case 8001:
                throw new Exception("CurrentResourcesNotSupportMirror".ToLocalization());

            // 参数校验错误 (400)
            case 8002:
                throw new Exception($"InvalidOS: {errorMsg}".ToLocalization());
            case 8003:
                throw new Exception($"InvalidArch: {errorMsg}".ToLocalization());
            case 8004:
                throw new Exception($"InvalidChannel: {errorMsg}".ToLocalization());

            // 未分类错误
            case 1:
                throw new Exception($"BusinessError: {errorMsg}".ToLocalization());

            default:
                throw new Exception($"UnknownErrorCode: [{code}] {errorMsg}".ToLocalization());
        }
    }

    #endregion

    private static string GetLocalVersion()
    {
        return RootViewModel.Version;
    }

    private static string GetResourceVersion()
    {
        return Instances.VersionUpdateSettingsUserControlModel.ResourceVersion;
    }


    private static string GetResourceID()
    {
        return MaaProcessor.Interface?.RID ?? string.Empty;
    }

    private static string GetMaxVersion()
    {
        return MaaProcessor.Interface?.MFAMaxVersion ?? string.Empty;
    }

    private static string GetMinVersion()
    {
        return MaaProcessor.Interface?.MFAMinVersion ?? string.Empty;
    }

    private static bool IsNewVersionAvailable(string latestVersion, string localVersion)
    {
        if (string.IsNullOrEmpty(latestVersion) || string.IsNullOrEmpty(localVersion))
            return false;
        try
        {
            var normalizedLatest = ParseAndNormalizeVersion(latestVersion);
            var normalizedLocal = ParseAndNormalizeVersion(localVersion);
            return normalizedLatest.ComparePrecedenceTo(normalizedLocal) > 0;
        }
        catch (Exception ex)
        {
            LoggerHelper.Error($"比较版本号失败：latest={latestVersion}, local={localVersion}, reason={ex.Message}", ex);
            return false;
        }
    }

    private static SemVersion ParseAndNormalizeVersion(string version)
    {
        if (!version.StartsWith("v", StringComparison.OrdinalIgnoreCase))
            version = $"v{version}";
        var pattern = @"^[vV]?(?<major>\d+)(\.(?<minor>\d+))?(\.(?<patch>\d+))?(?:-(?<prerelease>[0-9a-zA-Z\-\.]+))?(?:\+(?<build>[0-9a-zA-Z\-\.]+))?$";
        var match = Regex.Match(version.Trim(), pattern);

        var major = match.Groups["major"].Success ? int.Parse(match.Groups["major"].Value) : 0;
        var minor = match.Groups["minor"].Success ? int.Parse(match.Groups["minor"].Value) : 0;
        var patch = match.Groups["patch"].Success ? int.Parse(match.Groups["patch"].Value) : 0;
        var prerelease = match.Groups["prerelease"].Success
            ? match.Groups["prerelease"].Value.Split('.')
            : null;

        var build = match.Groups["build"].Success
            ? match.Groups["build"].Value.Split('.')
            : null;

        return new SemVersion(new BigInteger(major), new BigInteger(minor), new BigInteger(patch), prerelease, build);
    }
}
