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
    async private static Task<(bool, string)> DownloadWithRetry(
        string url,
        string savePath,
        ProgressBar? progress,
        int retries,
        TextBlock? downloadSizeTextBlock = null,
        TextBlock? downloadSpeedTextBlock = null)
    {
        for (int i = 0; i < retries; i++)
        {
            try
            {
                var result = await DownloadFileAsync(url, savePath, progress, downloadSizeTextBlock, downloadSpeedTextBlock);
                if (result.Item1)
                    return result;

                if (File.Exists(result.Item2))
                    File.Delete(result.Item2);
                if (i < retries - 1)
                {
                    LoggerHelper.Warning($"下载失败，准备重试：第 {i + 1}/{retries} 次");
                    await Task.Delay(2000 * (i + 1));
                }
            }
            catch (Exception ex) when (i < retries - 1)
            {
                LoggerHelper.Warning($"下载失败，准备重试：第 {i + 1}/{retries} 次，原因={ex.Message}");
                await Task.Delay(2000 * (i + 1));
            }
        }
        return (false, savePath);
    }

    async private static Task<(bool, string)> DownloadFileAsync(
        string url,
        string filePath,
        ProgressBar? progressBar,
        TextBlock? downloadSizeTextBlock = null,
        TextBlock? downloadSpeedTextBlock = null)
    {
        var targetFilePath = filePath;
        try
        {
            using var httpClient = CreateHttpClientWithProxy(TimeSpan.FromMinutes(20));
            httpClient.DefaultRequestHeaders.UserAgent.ParseAdd("request");
            httpClient.DefaultRequestHeaders.Accept.Clear();
            httpClient.DefaultRequestHeaders.Accept.ParseAdd("*/*");

            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            if (IsGitHubReleaseAssetApiUrl(url))
            {
                request.Headers.Accept.Clear();
                request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/octet-stream"));
                request.Headers.TryAddWithoutValidation("X-GitHub-Api-Version", "2022-11-28");

                var gitHubToken = Instances.VersionUpdateSettingsUserControlModel.GitHubToken;
                if (!string.IsNullOrWhiteSpace(gitHubToken))
                {
                    request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", gitHubToken);
                }
            }

            using var response = await httpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead);
            response.EnsureSuccessStatusCode();

            if (response.Content.Headers.ContentDisposition != null)
            {
                var suggestedFileName = ParseFileNameFromContentDisposition(
                    response.Content.Headers.ContentDisposition.ToString());
                if (!string.IsNullOrEmpty(suggestedFileName))
                {
                    string dir = Path.GetDirectoryName(filePath)!;
                    string newFileName = Path.GetFileNameWithoutExtension(filePath) + Path.GetExtension(suggestedFileName);
                    targetFilePath = Path.Combine(dir, newFileName);
                }
            }

            var startTime = DateTime.Now;
            long totalBytesRead = 0;
            long bytesPerSecond = 0;
            long? totalBytes = response.Content.Headers.ContentLength;

            await using var contentStream = await response.Content.ReadAsStreamAsync();
            await using var fileStream = new FileStream(targetFilePath, FileMode.Create, FileAccess.Write);

            var stopwatch = Stopwatch.StartNew();
            var lastSpeedUpdateTime = startTime;
            long lastTotalBytesRead = 0;

            await DownloadStreamCopier.CopyAsync(contentStream, fileStream, totalBytes, TimeSpan.FromMinutes(2), downloaded =>
            {
                totalBytesRead = downloaded;
                var currentTime = DateTime.Now;


                var timeSinceLastUpdate = currentTime - lastSpeedUpdateTime;
                if (timeSinceLastUpdate.TotalSeconds >= 1)
                {
                    bytesPerSecond = (long)((totalBytesRead - lastTotalBytesRead) / timeSinceLastUpdate.TotalSeconds);
                    lastTotalBytesRead = totalBytesRead;
                    lastSpeedUpdateTime = currentTime;
                }


                double progressPercentage;
                if (totalBytes.HasValue && totalBytes.Value > 0)
                {
                    progressPercentage = Math.Min((double)totalBytesRead / totalBytes.Value * 100, 99);
                }
                else
                {
                    if (bytesPerSecond > 0)
                    {
                        double estimatedTotal = totalBytesRead + bytesPerSecond * 5;
                        progressPercentage = Math.Min((double)totalBytesRead / estimatedTotal * 100, 99);
                    }
                    else
                    {
                        progressPercentage = Math.Min((currentTime - startTime).TotalSeconds / 30 * 100, 99);
                    }
                }

                SetProgress(progressBar, progressPercentage);
                if (stopwatch.ElapsedMilliseconds >= 100)
                {
                    SetDownloadInfo(downloadSizeTextBlock, downloadSpeedTextBlock, totalBytesRead, totalBytes ?? totalBytesRead, bytesPerSecond);
                    stopwatch.Restart();
                }
            });

            SetProgress(progressBar, 100);
            SetDownloadInfo(downloadSizeTextBlock, downloadSpeedTextBlock, totalBytesRead, totalBytes ?? totalBytesRead, bytesPerSecond);
            DispatcherHelper.PostOnMainThread(() =>
                Instances.InstanceTabBarViewModel.ActiveTab?.TaskQueueViewModel.OutputDownloadProgress(
                    totalBytesRead,
                    totalBytes ?? totalBytesRead,
                    (int)bytesPerSecond,
                    (DateTime.Now - startTime).TotalSeconds
                ));

            return (true, targetFilePath);
        }
        catch (TimeoutException timeoutEx)
        {
            LoggerHelper.Error($"下载超时：原因={timeoutEx.Message}", timeoutEx);
            return (false, targetFilePath);
        }
        catch (HttpRequestException httpEx)
        {
            LoggerHelper.Error($"HTTP 请求失败：原因={httpEx.Message}", httpEx);
            return (false, targetFilePath);
        }
        catch (IOException ioEx)
        {
            LoggerHelper.Error($"文件操作失败：原因={ioEx.Message}", ioEx);
            return (false, targetFilePath);
        }
        catch (Exception ex)
        {
            LoggerHelper.Error($"下载文件时发生未知错误：原因={ex.Message}", ex);
            return (false, targetFilePath);
        }
    }

    private static bool IsGitHubReleaseAssetApiUrl(string url)
    {
        return Uri.TryCreate(url, UriKind.Absolute, out var uri)
            && uri.Host.Equals("api.github.com", StringComparison.OrdinalIgnoreCase)
            && uri.AbsolutePath.Contains("/releases/assets/", StringComparison.OrdinalIgnoreCase);
    }

    async private static Task<bool> VerifyFileSha256Async(string filePath, string expectedSha256)
    {
        if (string.IsNullOrEmpty(expectedSha256) || !File.Exists(filePath))
            return false;

        try
        {
            using var fileStream = File.OpenRead(filePath);
            using var sha256Algorithm = SHA256.Create();

            // 计算文件的SHA256哈希
            byte[] hashBytes = await sha256Algorithm.ComputeHashAsync(fileStream);
            string actualSha256 = BitConverter.ToString(hashBytes).Replace("-", "").ToLowerInvariant();

            // 比较计算结果与预期值
            return actualSha256.Equals(expectedSha256, StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex)
        {
            LoggerHelper.Error($"SHA256 校验失败：原因={ex.Message}", ex);
            return false;
        }
    }

    public static HttpClient CreateHttpClientWithProxy(TimeSpan? timeout = null)
    {
        bool disableSSL = File.Exists(Path.Combine(AppContext.BaseDirectory, "NO_SSL"));

        var _proxyAddress = Instances.VersionUpdateSettingsUserControlModel.ProxyAddress;
        NetworkCredential? credentials = null;

        // 创建带有 SSL 处理的 HttpClientHandler
        var handler = new HttpClientHandler
        {
            ServerCertificateCustomValidationCallback = (sender, cert, chain, errors) =>
            {
                // 如果禁用 SSL 验证，直接放行
                if (disableSSL)
                {
                    return true;
                }

                // 只在有错误时记录详细信息，避免日志冗余
                if (errors != SslPolicyErrors.None)
                {
                    LoggerHelper.Warning($"证书验证警告：证书主题={cert?.Subject ?? "null"}");
                    LoggerHelper.Warning($"证书错误类型：{errors}");

                    if (chain != null)
                    {
                        foreach (var status in chain.ChainStatus)
                        {
                            LoggerHelper.Warning($"证书链状态：状态={status.Status}，信息={status.StatusInformation}");
                        }
                    }
                }

                if (errors == SslPolicyErrors.RemoteCertificateChainErrors)
                {
                    bool onlyTimeError = (chain?.ChainStatus ?? []).All(s =>
                        s.Status == X509ChainStatusFlags.NotTimeValid || s.Status == X509ChainStatusFlags.NoError);

                    if (onlyTimeError)
                    {
                        LoggerHelper.Warning("证书时间无效，但已放行");
                        return true;
                    }
                }

                return errors == SslPolicyErrors.None;
            },
            UseCookies = false,
            SslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13
        };

        // 如果没有代理地址，直接返回带SSL 处理的 HttpClient
        if (string.IsNullOrWhiteSpace(_proxyAddress))
        {
            return new HttpClient(handler)
            {
                Timeout = timeout ?? TimeSpan.FromSeconds(60),
                DefaultRequestVersion = HttpVersion.Version11
            };
        }

        try
        {
            var userHostParts = _proxyAddress.Split('@');
            string endpointPart;
            if (userHostParts.Length == 2)
            {
                var credentialsPart = userHostParts[0];
                endpointPart = userHostParts[1];
                var creds = credentialsPart.Split(':');
                if (creds.Length != 2)
                    throw new FormatException("认证信息格式错误，应为 '<username>:<password>'");
                credentials = new NetworkCredential(creds[0], creds[1]);
            }
            else if (userHostParts.Length == 1)
            {
                endpointPart = userHostParts[0];
            }
            else
            {
                throw new FormatException("代理地址格式错误，应为 '[<username>:<password>@]<host>:<port>'");
            }
            var hostParts = endpointPart.Split(':');
            if (hostParts.Length != 2)
                throw new FormatException("主机部分格式错误，应为 '<host>:<port>'");

            switch (Instances.VersionUpdateSettingsUserControlModel.ProxyType)
            {
                case VersionUpdateSettingsUserControlModel.UpdateProxyType.Socks5:
                    handler.Proxy = new WebProxy($"socks5://{_proxyAddress}", false, null, credentials);
                    handler.UseProxy = true;
                    return new HttpClient(handler)
                    {
                        Timeout = timeout ?? TimeSpan.FromSeconds(60),
                        DefaultRequestVersion = HttpVersion.Version11
                    };
                default:
                    handler.Proxy = new WebProxy($"http://{_proxyAddress}", false, null, credentials);
                    handler.UseProxy = true;
                    return new HttpClient(handler)
                    {
                        Timeout = timeout ?? TimeSpan.FromSeconds(60),
                        DefaultRequestVersion = HttpVersion.Version11
                    };
            }
        }
        catch (Exception ex)
        {
            LoggerHelper.Error($"初始化网络代理失败：原因={ex.Message}", ex);
            return new HttpClient(handler)
            {
                Timeout = timeout ?? TimeSpan.FromSeconds(60),
                DefaultRequestVersion = HttpVersion.Version11
            };
        }

    }


    /// <summary>
    /// 从URL中提取文件扩展名
    /// </summary>
    private static string GetFileExtensionFromUrl(string url)
    {
        try
        {
            // 解析URL路径部分
            Uri uri = new Uri(url);
            string path = Uri.UnescapeDataString(uri.LocalPath);

            // 提取扩展名（自动处理带查询参数的情况）
            return Path.GetExtension(path);
        }
        catch (Exception ex)
        {
            LoggerHelper.Warning($"解析 URL 扩展名失败：原因={ex.Message}");
            return string.Empty;
        }
    }

    /// <summary>
    /// 从Content-Disposition头解析文件名（可选增强）
    /// </summary>
    private static string? ParseFileNameFromContentDisposition(string contentDisposition)
    {
        // 示例格式: "attachment; filename=resource.tar.gz"
        const string filenamePrefix = "filename=";
        int index = contentDisposition.IndexOf(filenamePrefix, StringComparison.OrdinalIgnoreCase);
        if (index >= 0)
        {
            string filename = contentDisposition.Substring(index + filenamePrefix.Length);
            // 移除引号
            if (filename.StartsWith("\"") && filename.EndsWith("\""))
            {
                filename = filename[1..^1];
            }
            return filename;
        }
        return null;
    }
}
