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
    private static bool shouldShowToast = false;
    private const string ResourceUpdateDebugEnv = "MFA_DEBUG_UPDATE_RESOURCE";
    private const string ResourceUpdateDryRunEnv = "MFA_DEBUG_UPDATE_RESOURCE_DRY_RUN";
    private const string ResourceUpdateKeepArtifactsEnv = "MFA_DEBUG_UPDATE_RESOURCE_KEEP";

    public enum VersionType
    {
        Alpha = 0,
        Beta = 1,
        Stable = 2
    }

    private static readonly ConcurrentQueue<ValueType.MFATask> Queue = new();
    private static readonly SemaphoreSlim CheckExecutionLock = new(1, 1);
    private static readonly object StartupCheckLock = new();
    private static Task? _startupCheckTask;
    private static int _restartPending;
    private static int _restartStarted;
    private static ISukiToast? _activeResourceUpdateToast;

    public static bool IsRestartPending => Volatile.Read(ref _restartPending) != 0;

    public static void Check()
    {
        _ = CheckAsync();
    }

    /// <summary>
    /// 主窗口首次就绪后执行一次启动更新检查。后续调用复用同一个任务，
    /// 避免窗口重复 Loaded 或多个实例初始化导致重复请求与重复更新。
    /// </summary>
    public static Task CheckOnStartupAsync(bool autoRun = false)
    {
        lock (StartupCheckLock)
        {
            var autoUpdate = ConfigurationManager.Current.GetValue(ConfigurationKeys.EnableAutoUpdateResource, false);
            var timeout = !autoUpdate ? TimeSpan.Zero : autoRun ? TimeSpan.FromSeconds(2) : Timeout.InfiniteTimeSpan;
            return _startupCheckTask ??= RunStartupCheckAsync(timeout, claim => CheckCoreAsync(true, claim));
        }
    }

    // 仅检查版本时不阻塞启动。自动运行时给版本查询有限的等待时间；
    // 更新一旦进入安装阶段必须等它结束，若启动先放行则本轮只允许通知。
    internal static async Task RunStartupCheckAsync(TimeSpan timeout, Func<Func<bool>, Task> check)
    {
        var claimed = 0;
        bool TryClaim() => Interlocked.CompareExchange(ref claimed, 1, 0) == 0;
        async Task ObserveAsync()
        {
            try { await check(TryClaim); }
            catch (Exception ex) { LoggerHelper.Error($"启动更新检测失败：{ex.Message}", ex); }
        }

        if (timeout == TimeSpan.Zero) TryClaim();
        var checking = ObserveAsync();
        if (timeout == TimeSpan.Zero) return;
        if (timeout != Timeout.InfiniteTimeSpan && await Task.WhenAny(checking, Task.Delay(timeout)) != checking
            && TryClaim()) return;
        await checking;
    }

    public static Task CheckAsync(bool isStartup = false) => CheckCoreAsync(isStartup, null);

    private static async Task CheckCoreAsync(bool isStartup, Func<bool>? claimUpdate)
    {
        await CheckExecutionLock.WaitAsync();
        try
        {
            var config = new
            {
                AutoUpdateResource = ConfigurationManager.Current.GetValue(ConfigurationKeys.EnableAutoUpdateResource, false),
                CheckVersion = ConfigurationManager.Current.GetValue(ConfigurationKeys.EnableCheckVersion, true),
            };
            var resourceVersion = GetResourceVersion();

            if ((!config.AutoUpdateResource && !config.CheckVersion)
                || resourceVersion.Contains("debug", StringComparison.OrdinalIgnoreCase))
            {
                LoggerHelper.Info("已按更新设置或调试资源版本跳过启动更新检测。");
                return;
            }

            AddCDKCheckTask();

            if (config.AutoUpdateResource)
            {
                AddResourceUpdateTask(claimUpdate);
            }
            else if (config.CheckVersion)
            {
                AddResourceCheckTask(notifyWhenUpToDate: !isStartup, notifyOnError: !isStartup);
            }

        // if (config.AutoUpdateMFA)
        // {
        //     AddMFAUpdateTask();
        // }
        // else if (config.CheckVersion)
        // {
        //     AddMFACheckTask();
        // }

            await TaskManager.RunTaskAsync(() => isStartup ? Task.Run(ExecuteTasksAsync) : ExecuteTasksAsync(),
                () => ToastNotification.Show("自动更新时发生错误！"), isStartup ? "启动更新检测" : "更新检测");
        }
        finally
        {
            CheckExecutionLock.Release();
        }
    }

    public static void CheckCDKAsync() => TaskManager.RunTaskAsync(() => CheckForCdkAsync(Instances.VersionUpdateSettingsUserControlModel.DownloadSourceIndex == 0), name: "查询CDK剩余时间");
    public static void CheckMFAVersionAsync() => TaskManager.RunTaskAsync(async () => await CheckForMFAUpdatesAsync(Instances.VersionUpdateSettingsUserControlModel.DownloadSourceIndex == 0), name: "检测MFA版本");
    public static void CheckResourceVersionAsync() => TaskManager.RunTaskAsync(async () => await CheckForResourceUpdatesAsync(Instances.VersionUpdateSettingsUserControlModel.DownloadSourceIndex == 0), name: "检测资源版本");
    public static void UpdateResourceAsync(string
        currentVersion = "") => TaskManager.RunTaskAsync(() => UpdateResource(Instances.VersionUpdateSettingsUserControlModel.DownloadSourceIndex == 0, currentVersion: currentVersion), name: "更新资源");
    public static void UpdateResourceFromLocalPackageAsync(string packagePath, string currentVersion = "") =>
        TaskManager.RunTaskAsync(
            () => Task.Run(() => UpdateResourceFromLocalPackageCoreAsync(packagePath, currentVersion)),
            name: "本地更新包更新");
    public static void UpdateMFAAsync() => TaskManager.RunTaskAsync(() => UpdateMFA(Instances.VersionUpdateSettingsUserControlModel.DownloadSourceIndex == 0), name: "更新软件");

    public static void UpdateMaaFwAsync() => TaskManager.RunTaskAsync(() => UpdateMaaFw(), name: "更新MaaFw");

    private static void AddResourceCheckTask(bool notifyWhenUpToDate = true, bool notifyOnError = true)
    {
        Queue.Enqueue(new ValueType.MFATask
        {
            Action = async () => await CheckForResourceUpdatesAsync(
                Instances.VersionUpdateSettingsUserControlModel.DownloadSourceIndex == 0,
                notifyWhenUpToDate,
                notifyOnError),
            Name = "更新资源"
        });
    }

    private static void AddMFACheckTask()
    {
        Queue.Enqueue(new ValueType.MFATask
        {
            Action = async () => await CheckForMFAUpdatesAsync(Instances.VersionUpdateSettingsUserControlModel.DownloadSourceIndex == 0),
            Name = "更新软件"
        });
    }
    private static void AddCDKCheckTask()
    {
        Queue.Enqueue(new ValueType.MFATask
        {
            Action = () => CheckForCdkAsync(Instances.VersionUpdateSettingsUserControlModel.DownloadSourceIndex == 0),
            Name = "查询CDK"
        });
    }
    private static void AddResourceUpdateTask(Func<bool>? claimUpdate)
    {
        Queue.Enqueue(new ValueType.MFATask
        {
            Action = () => RunResourceUpdateAsync(
                Instances.VersionUpdateSettingsUserControlModel.DownloadSourceIndex == 0,
                closeDialog: true, noDialog: true, null, "", null, claimUpdate),
            Name = "更新资源"
        });
    }

    private static SemaphoreSlim _queueLock = new(1, 1);

    private static void AddMFAUpdateTask()
    {
        Queue.Enqueue(new ValueType.MFATask
        {

            Action = async () => UpdateMFA(Instances.VersionUpdateSettingsUserControlModel.DownloadSourceIndex == 0),
            Name = "更新软件"
        });
    }

    private static string[] GetRepoFromUrl(string githubUrl)
    {
        var pattern = @"^https://github\.com/(?<owner>[^/]+)/(?<repo>[^/]+)$";
        var match = Regex.Match(githubUrl, pattern);

        if (match.Success)
        {
            string owner = match.Groups["owner"].Value;
            string repo = match.Groups["repo"].Value;

            return
            [
                owner,
                repo
            ];
        }

        throw new FormatException("输入的 GitHub URL 格式不正确: " + githubUrl);
    }

    private static string CDK()
    {
        return Instances.VersionUpdateSettingsUserControlModel.CdkPassword;
    }

    private static void SetText(TextBlock? block, string text)
    {
        if (block == null)
            return;
        DispatcherHelper.PostOnMainThread(() => block.Text = text);
    }

    private static void SetStatusText(TextBlock? leftBlock, TextBlock? rightBlock, string text)
    {
        if (leftBlock == null && rightBlock == null)
            return;

        DispatcherHelper.PostOnMainThread(() =>
        {
            if (leftBlock != null)
                leftBlock.Text = text;
            if (rightBlock != null)
                rightBlock.Text = string.Empty;
        });
    }

    private static void SetDownloadInfo(
        TextBlock? downloadSizeTextBlock,
        TextBlock? downloadSpeedTextBlock,
        long downloadedBytes,
        long totalBytes,
        long bytesPerSecond)
    {
        if (downloadSizeTextBlock == null && downloadSpeedTextBlock == null)
            return;

        var sizeText = $"{MaaProcessor.FormatFileSize(downloadedBytes)}/{MaaProcessor.FormatFileSize(totalBytes)}";
        var speedText = MaaProcessor.FormatDownloadSpeed(bytesPerSecond);

        DispatcherHelper.PostOnMainThread(() =>
        {
            if (downloadSizeTextBlock != null)
                downloadSizeTextBlock.Text = sizeText;
            if (downloadSpeedTextBlock != null)
                downloadSpeedTextBlock.Text = speedText;
        });
    }

    private static void SetProgress(ProgressBar? bar, double percentage)
    {
        if (bar == null)
            return;
        DispatcherHelper.PostOnMainThread(() => bar.Value = percentage);
    }

    private static void Dismiss(ISukiToast? toast)
    {
        if (toast == null)
            return;

        try
        {
            if (toast is SukiToast sukiToast)
                DispatcherHelper.PostOnMainThread(() => sukiToast.Dismiss());
            else
                DispatcherHelper.PostOnMainThread(() => Instances.ToastManager.Dismiss(toast));
        }
        catch (Exception e)
        {
            LoggerHelper.Warning($"关闭更新提示 Toast 失败：原因={e.Message}");
        }
    }

    private static void CopyFolder(string sourceFolder, string destinationFolder)
    {
        if (!Directory.Exists(destinationFolder))
        {
            Directory.CreateDirectory(destinationFolder);
        }
        var files = Directory.GetFiles(sourceFolder);
        foreach (string file in files)
        {
            string fileName = Path.GetFileName(file);
            string destinationFile = Path.Combine(destinationFolder, fileName);
            File.Copy(file, destinationFile, true);
        }
        var subDirectories = Directory.GetDirectories(sourceFolder);
        foreach (string subDirectory in subDirectories)
        {
            string subDirectoryName = Path.GetFileName(subDirectory);
            string destinationSubDirectory = Path.Combine(destinationFolder, subDirectoryName);
            CopyFolder(subDirectory, destinationSubDirectory);
        }
    }

    private static void SaveRelease(JToken? releaseData, string from)
    {
        try
        {
            var bodyContent = releaseData?[from]?.ToString();
            if (!string.IsNullOrWhiteSpace(bodyContent) && bodyContent != "placeholder")
            {
                var resourceDirectory = AppPaths.ResourceDirectory;
                Directory.CreateDirectory(resourceDirectory);
                var filePath = Path.Combine(resourceDirectory, ChangelogViewModel.ReleaseFileName);
                File.WriteAllText(filePath, bodyContent);
                LoggerHelper.Info($"已保存发布说明文件：文件={filePath}，长度={bodyContent.Length}");
            }
        }
        catch (Exception ex)
        {
            LoggerHelper.Error($"保存发布说明文件失败：文件={ChangelogViewModel.ReleaseFileName}，原因={ex.Message}", ex);
        }
    }

    private static void SaveChangelog(JToken? releaseData, string from)
    {
        try
        {
            var bodyContent = releaseData?[from]?.ToString();
            if (!string.IsNullOrWhiteSpace(bodyContent) && bodyContent != "placeholder")
            {
                var resourceDirectory = AppPaths.ResourceDirectory;
                Directory.CreateDirectory(resourceDirectory);
                var filePath = Path.Combine(resourceDirectory, ChangelogViewModel.ChangelogFileName);
                File.WriteAllText(filePath, bodyContent);
                LoggerHelper.Info($"已保存更新日志文件：文件={filePath}，长度={bodyContent.Length}");
                GlobalConfiguration.SetValue(ConfigurationKeys.DoNotShowChangelogAgain, bool.FalseString);
            }
        }
        catch (Exception ex)
        {
            LoggerHelper.Error($"保存更新日志文件失败：文件={ChangelogViewModel.ChangelogFileName}，原因={ex.Message}", ex);
        }
    }

}
