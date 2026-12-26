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
    private static bool IsEnvEnabled(string envName)
    {
        var value = Environment.GetEnvironmentVariable(envName);
        if (string.IsNullOrWhiteSpace(value))
            return false;
        return value == "1"
            || value.Equals("true", StringComparison.OrdinalIgnoreCase)
            || value.Equals("yes", StringComparison.OrdinalIgnoreCase)
            || value.Equals("on", StringComparison.OrdinalIgnoreCase);
    }

    private static void LogResourceUpdateDebugSummary(
        string stage,
        string latestVersion,
        string localVersion,
        string tempZipFilePath,
        string tempExtractDir,
        string originPath,
        string targetRoot,
        bool isGithub,
        bool isFull,
        bool isIncrementalPackage,
        bool debugEnabled,
        bool dryRun)
    {
        if (!debugEnabled)
            return;

        LoggerHelper.Info(
            $"[UpdateResourceDebug] stage={stage}, localVersion={localVersion}, latestVersion={latestVersion}, " +
            $"source={(isGithub ? "GitHub" : "Mirror")}, mode={(isFull ? "Full" : "Incremental")}, " +
            $"incrementalPackage={isIncrementalPackage}, dryRun={dryRun}, tempZip={tempZipFilePath}, " +
            $"tempExtractDir={tempExtractDir}, originPath={originPath}, targetRoot={targetRoot}");
    }

    private static void WriteResourceUpdateDebugManifest(
        string tempPath,
        string latestVersion,
        string localVersion,
        string downloadUrl,
        string tempZipFilePath,
        string tempExtractDir,
        string originPath,
        string interfacePath,
        bool isGithub,
        bool isFull,
        bool isIncrementalPackage,
        bool debugEnabled,
        bool dryRun)
    {
        if (!debugEnabled)
            return;

        try
        {
            var manifestPath = Path.Combine(tempPath, "update-resource-debug.json");
            var manifest = new
            {
                createdAt = DateTime.Now,
                localVersion,
                latestVersion,
                source = isGithub ? "GitHub" : "Mirror",
                mode = isFull ? "Full" : "Incremental",
                isIncrementalPackage,
                dryRun,
                dataRoot = AppPaths.DataRoot,
                resourceRoot = AppPaths.ResourceDirectory,
                agentRoot = AppPaths.AgentDirectory,
                downloadUrl,
                tempZipFilePath,
                tempExtractDir,
                originPath,
                interfacePath
            };

            File.WriteAllText(manifestPath, JsonConvert.SerializeObject(manifest, Formatting.Indented));
            LoggerHelper.Info($"[UpdateResourceDebug] 已写入调试清单：{manifestPath}");
        }
        catch (Exception ex)
        {
            LoggerHelper.Warning($"[UpdateResourceDebug] 写入调试清单失败：{ex.Message}");
        }
    }

    public static Task UpdateResource(bool isGithub = true, bool closeDialog = false, bool noDialog = false, Action action = null, string currentVersion = "", string? localPackagePath = null)
        => RunResourceUpdateAsync(isGithub, closeDialog, noDialog, action, currentVersion, localPackagePath, null);

    private static async Task RunResourceUpdateAsync(bool isGithub, bool closeDialog, bool noDialog, Action? action,
        string currentVersion, string? localPackagePath, Func<bool>? claimUpdate)
    {
        try
        {
            await UpdateResourceCore(isGithub, closeDialog, noDialog, action, currentVersion, localPackagePath, claimUpdate);
        }
        catch (Exception ex)
        {
            Dismiss(_activeResourceUpdateToast);
            _activeResourceUpdateToast = null;
            Instances.RootViewModel.SetUpdating(false);
            Instances.InstanceTabBarViewModel.ActiveTab?.TaskQueueViewModel.ClearDownloadProgress();
            ToastHelper.Error(LangKeys.Warning.ToLocalization(), $"资源更新失败：{ex.Message}", -1);
            LoggerHelper.Error($"资源更新失败：{ex.Message}", ex);
            throw;
        }
        finally
        {
            _activeResourceUpdateToast = null;
        }
    }

    private async static Task UpdateResourceCore(bool isGithub, bool closeDialog, bool noDialog, Action? action, string currentVersion, string? localPackagePath, Func<bool>? claimUpdate)
    {
        shouldShowToast = false;
        Instances.RootViewModel.SetUpdating(true);
        var debugEnabled = IsEnvEnabled(ResourceUpdateDebugEnv);
        var dryRun = debugEnabled && IsEnvEnabled(ResourceUpdateDryRunEnv);
        var keepArtifacts = debugEnabled || IsEnvEnabled(ResourceUpdateKeepArtifactsEnv);
        var isLocalPackage = !string.IsNullOrWhiteSpace(localPackagePath);
        ProgressBar? progress = null;
        TextBlock? textBlock = null;
        TextBlock? downloadSpeedTextBlock = null;
        ISukiToast? sukiToast = null;
        StackPanel stackPanel = await DispatcherHelper.RunOnMainThreadAsync(() =>
        {
            progress = new ProgressBar
            {
                Height = 10,
                Value = 0,
                Margin = new Thickness(0, 5),
                ShowProgressText = true
            };
            StackPanel stackPanel = new();
            textBlock = new TextBlock
            {
                Text = LangKeys.GettingLatestResources.ToLocalization(),
            };
            downloadSpeedTextBlock = new TextBlock
            {
                Text = string.Empty,
                HorizontalAlignment = HorizontalAlignment.Right
            };
            var infoGrid = new Grid
            {
                ColumnDefinitions = new ColumnDefinitions("*,Auto")
            };
            Grid.SetColumn(textBlock, 0);
            Grid.SetColumn(downloadSpeedTextBlock, 1);
            infoGrid.Children.Add(textBlock);
            infoGrid.Children.Add(downloadSpeedTextBlock);
            stackPanel.Children.Add(progress);
            stackPanel.Children.Add(infoGrid);
            return stackPanel;
        });

        sukiToast = await DispatcherHelper.RunOnMainThreadAsync(() =>
            Instances.ToastManager.CreateToast()
                .WithTitle(LangKeys.UpdateResource.ToLocalization())
                .WithContent(stackPanel).Queue()
        );
        _activeResourceUpdateToast = sukiToast;
        var localVersion = string.IsNullOrWhiteSpace(currentVersion) ? MaaProcessor.Interface?.Version ?? string.Empty : currentVersion;

        if (string.IsNullOrWhiteSpace(localVersion))
        {
            Dismiss(sukiToast);
            ToastHelper.Warn(LangKeys.FailToGetCurrentVersionInfo.ToLocalization());
            Instances.RootViewModel.SetUpdating(false);
            return;
        }

        SetProgress(progress, 10);
        string[] strings = [];
        if (isGithub)
        {
            var url = MaaProcessor.Interface?.Github ?? MaaProcessor.Interface?.Url ?? string.Empty;
            if (string.IsNullOrWhiteSpace(url))
            {
                Dismiss(sukiToast);
                ToastHelper.Warn(LangKeys.CurrentResourcesNotSupportGitHub.ToLocalization());
                Instances.RootViewModel.SetUpdating(false);
                return;
            }
            strings = GetRepoFromUrl(url);
        }
        string latestVersion = string.Empty;
        string downloadUrl = string.Empty;
        string sha256 = string.Empty;
        var isFull = true;
        if (isLocalPackage)
        {
            if (!File.Exists(localPackagePath))
            {
                Dismiss(sukiToast);
                ToastHelper.Warn(LangKeys.Warning.ToLocalization(), $"本地资源包不存在：{localPackagePath}");
                Instances.RootViewModel.SetUpdating(false);
                return;
            }

            latestVersion = Path.GetFileNameWithoutExtension(localPackagePath);
            downloadUrl = localPackagePath;
            LoggerHelper.Info($"已选择本地更新包：文件={localPackagePath}");
        }
        else
        {
            try
            {
                if (isGithub)
                {
                    var result = await GetLatestVersionAndDownloadUrlFromGithubAsync(strings[0], strings[1], false, "", localVersion).ConfigureAwait(false);
                    downloadUrl = result.url;
                    latestVersion = result.latestVersion;
                    sha256 = result.sha256;
                }
                else
                    GetDownloadUrlFromMirror(localVersion, GetResourceID(), CDK(), out downloadUrl, out latestVersion, out sha256, out isFull, currentVersion: localVersion);
            }
            catch (Exception ex)
            {
                Dismiss(sukiToast);
                ToastHelper.Warn($"{LangKeys.FailToGetLatestVersionInfo.ToLocalization()}", ex.Message, -1);
                Instances.RootViewModel.SetUpdating(false);
                LoggerHelper.Error($"获取资源包下载信息失败：来源={(isGithub ? "GitHub" : "Mirror")}，本地版本={localVersion}，原因={ex.Message}", ex);
                return;
            }
        }

        SetProgress(progress, 50);

        if (string.IsNullOrWhiteSpace(latestVersion))
        {
            Dismiss(sukiToast);
            ToastHelper.Warn(LangKeys.FailToGetLatestVersionInfo.ToLocalization());
            Instances.RootViewModel.SetUpdating(false);
            Instances.InstanceTabBarViewModel.ActiveTab?.TaskQueueViewModel.ClearDownloadProgress();
            return;
        }

        if (!isLocalPackage && !IsNewVersionAvailable(latestVersion, localVersion))
        {
            Dismiss(sukiToast);
            ToastHelper.Info(LangKeys.ResourcesAreLatestVersion.ToLocalization());
            Instances.RootViewModel.SetUpdating(false);
            Instances.InstanceTabBarViewModel.ActiveTab?.TaskQueueViewModel.ClearDownloadProgress();
            action?.Invoke();
            return;
        }

        SetProgress(progress, 100);

        if (!isLocalPackage && string.IsNullOrWhiteSpace(downloadUrl))
        {
            Dismiss(sukiToast);
            ToastHelper.Warn(LangKeys.FailToGetDownloadUrl.ToLocalization());
            Instances.RootViewModel.SetUpdating(false);
            Instances.InstanceTabBarViewModel.ActiveTab?.TaskQueueViewModel.ClearDownloadProgress();
            return;
        }
        if (OperatingSystem.IsAndroid() && !isLocalPackage && string.IsNullOrWhiteSpace(sha256))
        {
            Dismiss(sukiToast);
            ToastHelper.Warn(LangKeys.Warning.ToLocalization(), "Android APK Release 未提供 SHA256 digest，已拒绝下载。", -1);
            Instances.RootViewModel.SetUpdating(false);
            return;
        }
        // 必须先获得启动阶段的独占权，再重置 Tasker、停止任务或写入更新文件。
        if (claimUpdate != null && (!claimUpdate() || Instances.RootViewModel.IsRunning))
        {
            Dismiss(sukiToast);
            Instances.RootViewModel.SetUpdating(false);
            ToastHelper.Info(LangKeys.NewVersionAvailableLatestVersion.ToLocalization() + latestVersion);
            return;
        }
        MaaProcessorManager.Instance.Current.SetTasker();
        // 仅停止正在运行的任务，不 Dispose 处理器（避免界面变白/配置列表清空）
        // BeforeClosed 将在重启前调用
        DispatcherHelper.PostOnMainThread(() =>
        {
            if (Instances.RootViewModel.IsRunning)
            {
                foreach (var processor in MaaProcessor.Processors)
                {
                    processor.Stop(MFATask.MFATaskStatus.STOPPED);
                }
            }
        });
        var tempPath = AppPaths.TempResourceUpdateDirectory;
        Directory.CreateDirectory(tempPath);
        var debugSessionId = DateTime.Now.ToString("yyyyMMddHHmmss");
        string fileExtension = OperatingSystem.IsAndroid() ? ".apk" : GetFileExtensionFromUrl(downloadUrl);
        if (string.IsNullOrEmpty(fileExtension))
        {
            fileExtension = ".zip";
        }
        var tempZipFilePath = isLocalPackage
            ? localPackagePath!
            : Path.Combine(
                tempPath,
                keepArtifacts ? $"resource_{latestVersion}_{debugSessionId}{fileExtension}" : $"resource_{latestVersion}{fileExtension}");

        if (!isLocalPackage)
        {
            SetStatusText(textBlock, downloadSpeedTextBlock, LangKeys.Downloading.ToLocalization());
            SetProgress(progress, 0);
            (var downloadStatus, tempZipFilePath) = await DownloadWithRetry(downloadUrl, tempZipFilePath, progress, 3, textBlock, downloadSpeedTextBlock);
            if (!downloadStatus)
            {
                LoggerHelper.Warning($"资源包下载失败：文件={tempZipFilePath}");
                Dismiss(sukiToast);
                ToastHelper.Warn(LangKeys.Warning.ToLocalization(), LangKeys.DownloadFailed.ToLocalization());
                Instances.RootViewModel.SetUpdating(false);
                throw new IOException($"资源包下载失败：{tempZipFilePath}");
            }
            LoggerHelper.Info($"已下载更新包到临时文件：文件={tempZipFilePath}");
        }
        else
        {
            SetStatusText(textBlock, downloadSpeedTextBlock, $"使用本地更新包：{Path.GetFileName(localPackagePath)}");
            LoggerHelper.Info($"使用本地更新包执行更新：文件={tempZipFilePath}");
        }

        SetStatusText(textBlock, downloadSpeedTextBlock, LangKeys.Extracting.ToLocalization());
        SetProgress(progress, 0);

        var tempExtractDir = isLocalPackage
            ? GetLocalPackageExtractDirectory(localPackagePath!)
            : Path.Combine(
                tempPath,
                keepArtifacts ? $"resource_{latestVersion}_{debugSessionId}_extracted" : $"resource_{latestVersion}_extracted");
        if (Directory.Exists(tempExtractDir))
            Directory.Delete(tempExtractDir, true);
        if (!File.Exists(tempZipFilePath))
        {
            Dismiss(sukiToast);
            ToastHelper.Warn(LangKeys.Warning.ToLocalization(), LangKeys.DownloadFailed.ToLocalization());
            Instances.RootViewModel.SetUpdating(false);
            return;
        }
        SetStatusText(textBlock, downloadSpeedTextBlock, LangKeys.Verifying.ToLocalization());
        var sha256Verified = true;
        if (isLocalPackage)
        {
            LoggerHelper.Info($"本地更新包已跳过远程 SHA256 校验：文件={tempZipFilePath}");
        }
        else if (string.IsNullOrWhiteSpace(sha256))
        {
            LoggerHelper.Warning($"已跳过 SHA256 校验：文件={tempZipFilePath}，原因=未提供校验值");
        }
        else
        {
            sha256Verified = await VerifyFileSha256Async(tempZipFilePath, sha256);
            LoggerHelper.Info($"SHA256 校验结果：文件={tempZipFilePath}，期望值={sha256}，通过={sha256Verified}");
        }
        if (!string.IsNullOrWhiteSpace(sha256) && !sha256Verified)
        {
            Dismiss(sukiToast);
            ToastHelper.Warn(LangKeys.Warning.ToLocalization(), LangKeys.HashVerificationFailed.ToLocalization());
            Instances.RootViewModel.SetUpdating(false);
            return;
        }
        if (OperatingSystem.IsAndroid())
        {
            if (!tempZipFilePath.EndsWith(".apk", StringComparison.OrdinalIgnoreCase))
            {
                Dismiss(sukiToast);
                ToastHelper.Warn(LangKeys.Warning.ToLocalization(), "Android 更新资产不是 APK，已拒绝安装。", -1);
                Instances.RootViewModel.SetUpdating(false);
                return;
            }
            if (string.IsNullOrWhiteSpace(sha256) || !sha256Verified)
            {
                Dismiss(sukiToast);
                ToastHelper.Warn(LangKeys.Warning.ToLocalization(), "Android APK 缺少有效的 SHA256 校验值，已拒绝安装。", -1);
                Instances.RootViewModel.SetUpdating(false);
                return;
            }
            if (PlatformApplicationRestart.InstallApkAsync == null)
            {
                Dismiss(sukiToast);
                ToastHelper.Warn(LangKeys.Warning.ToLocalization(), LangKeys.PlatformNotSupportedOperation.ToLocalization());
                Instances.RootViewModel.SetUpdating(false);
                return;
            }

            SetStatusText(textBlock, downloadSpeedTextBlock, LangKeys.ApplyingUpdate.ToLocalization());
            SetProgress(progress, 100);
            Instances.RootViewModel.SetUpdating(false);
            Dismiss(sukiToast);
            await PlatformApplicationRestart.InstallApkAsync(tempZipFilePath);
            return;
        }
        SetStatusText(textBlock, downloadSpeedTextBlock, LangKeys.Extracting.ToLocalization());
        LoggerHelper.Info($"准备解压资源包：源文件={tempZipFilePath}，目标目录={tempExtractDir}");
        UniversalExtractor.Extract(tempZipFilePath, tempExtractDir);
        SetStatusText(textBlock, downloadSpeedTextBlock, LangKeys.ApplyingUpdate.ToLocalization());
        var changesPath = Path.Combine(tempExtractDir, "changes.json");
        var isIncrementalPackage = File.Exists(changesPath)
                                   && (isLocalPackage || !isGithub)
                                   && !currentVersion.Equals("v0.0.0", StringComparison.OrdinalIgnoreCase);
        if (!ValidateExtractedResourcePackage(tempExtractDir, isIncrementalPackage, out var originPath, out var interfacePath, out var resourceDirPath, out var validationMessage))
        {
            Dismiss(sukiToast);
            ToastHelper.Warn(LangKeys.Warning.ToLocalization(), validationMessage, -1);
            Instances.RootViewModel.SetUpdating(false);
            return;
        }

        var containsCoreApplicationFiles = ContainsCoreApplicationFiles(originPath);
        if (containsCoreApplicationFiles)
        {
            LoggerHelper.Warning($"更新包包含核心程序文件，将按二合一路径处理安装目录与数据目录：目录={originPath}");
        }

        if (File.Exists(interfacePath))
        {
            try
            {
                var interfaceJson = JObject.Parse(await File.ReadAllTextAsync(interfacePath));
                latestVersion = interfaceJson["version"]?.ToString() ?? latestVersion;
            }
            catch (Exception ex)
            {
                LoggerHelper.Warning($"读取本地资源包版本信息失败：文件={interfacePath}，原因={ex.Message}");
            }
        }

        var wpfDir = AppPaths.DataRoot;
        var resourcePath = AppPaths.ResourceDirectory;
        var agentPath = AppPaths.AgentDirectory;
        // 获取当前运行的可执行文件路径（最可靠的方式，即使用户重命名了文件也能正确获取）
        var exeName = Process.GetCurrentProcess().MainModule?.FileName ?? string.Empty;
        LoggerHelper.Info($"当前进程可执行文件：{exeName}");
        // 如果路径为空或文件不存在，尝试其他方式
        if (string.IsNullOrEmpty(exeName) || !File.Exists(exeName))
        {
            // 尝试使用 Environment.ProcessPath (.NET 6+)
            exeName = Environment.ProcessPath ?? string.Empty;
            LoggerHelper.Info($"已改用 Environment.ProcessPath 获取进程路径：{exeName}");
        }

        // 如果仍然为空或不存在，使用 AppContext.BaseDirectory + 当前进程名
        if (string.IsNullOrEmpty(exeName) || !File.Exists(exeName))
        {
            var processName = Process.GetCurrentProcess().ProcessName;
            var extension = RuntimeInformation.IsOSPlatform(OSPlatform.Windows) ? ".exe" : "";
            exeName = Path.Combine(AppContext.BaseDirectory, processName + extension);
            LoggerHelper.Info($"已回退为进程名推断可执行文件路径：{exeName}");
        }
        if (File.Exists(changesPath))
            isFull = false;
        else
            LoggerHelper.Error($"未找到 changes.json，无法执行增量更新：文件={changesPath}");
        LogResourceUpdateDebugSummary(
            "validated",
            latestVersion,
            localVersion,
            tempZipFilePath,
            tempExtractDir,
            originPath,
            wpfDir,
            isGithub,
            isFull,
            isIncrementalPackage,
            debugEnabled,
            dryRun);
        WriteResourceUpdateDebugManifest(
            tempPath,
            latestVersion,
            localVersion,
            downloadUrl,
            tempZipFilePath,
            tempExtractDir,
            originPath,
            interfacePath,
            isGithub,
            isFull,
            isIncrementalPackage,
            debugEnabled,
            dryRun);

        if (dryRun)
        {
            SetProgress(progress, 100);
            SetStatusText(textBlock, downloadSpeedTextBlock, "UpdateResource DryRun completed");
            LoggerHelper.Warning($"[UpdateResourceDebug] 已启用 DryRun，跳过实际覆盖与重启。tempExtractDir={tempExtractDir}");
            ToastHelper.Info("UpdateResource DryRun 已完成", tempExtractDir, 5000);
            Instances.RootViewModel.SetUpdating(false);
            if (closeDialog)
                Dismiss(sukiToast);
            action?.Invoke();
            return;
        }

        await StopTaskersAndAgentsForUpdateAsync();
        using var updateTransaction = new UpdateFileTransaction(tempPath);
        LoggerHelper.Info((isGithub || isFull || currentVersion.Equals("v0.0.0", StringComparison.OrdinalIgnoreCase)) ? "全量更新" : "增量更新");
        if (isGithub || isFull || currentVersion.Equals("v0.0.0", StringComparison.OrdinalIgnoreCase))
        {
            RemoveSupersededPythonMetadata(originPath, AppPaths.InstallRoot, updateTransaction);
            if (Directory.Exists(resourcePath))
            {
                foreach (var rfile in Directory.EnumerateFiles(resourcePath, "*", SearchOption.AllDirectories))
                {
                    var fileName = Path.GetFileName(rfile);
                    if (fileName.Equals(ChangelogViewModel.ChangelogFileName, StringComparison.OrdinalIgnoreCase) || fileName.Contains("interface.json", StringComparison.OrdinalIgnoreCase))
                        continue;

                    try
                    {
                        File.SetAttributes(rfile, FileAttributes.Normal);
                        LoggerHelper.Info($"准备删除旧文件：文件={rfile}");
                        updateTransaction.DeleteFile(rfile);
                    }
                    catch (Exception ex)
                    {
                        LoggerHelper.Error($"删除旧文件失败：文件={rfile}，原因={ex.Message}", ex);
                        throw;
                    }
                }
            }
            if (Directory.Exists(agentPath))
            {
                foreach (var rfile in Directory.EnumerateFiles(agentPath, "*", SearchOption.AllDirectories))
                {
                    var fileName = Path.GetFileName(rfile);
                    if (fileName.Equals(ChangelogViewModel.ChangelogFileName, StringComparison.OrdinalIgnoreCase) || fileName.Contains("interface.json", StringComparison.OrdinalIgnoreCase))
                        continue;

                    try
                    {
                        File.SetAttributes(rfile, FileAttributes.Normal);
                        LoggerHelper.Info($"准备删除旧文件：文件={rfile}");
                        updateTransaction.DeleteFile(rfile);
                    }
                    catch (Exception ex)
                    {
                        LoggerHelper.Error($"删除旧文件失败：文件={rfile}，原因={ex.Message}", ex);
                        throw;
                    }
                }
            }
        }
        else
        {
            if (File.Exists(changesPath))
            {
                var changes = await File.ReadAllTextAsync(changesPath);
                if (string.IsNullOrWhiteSpace(changes))
                {
                    LoggerHelper.Warning($"changes.json 为空，无法执行增量更新：文件={changesPath}");
                }
                else
                {
                    var stringBuilder = new StringBuilder(DateTime.Now.ToString("yyyy-MM-dd"));
                    stringBuilder.AppendLine(changes);
                    await File.WriteAllTextAsync(AppPaths.ChangesPath, stringBuilder.ToString());
                }
                try
                {
                    var changesJson = JsonConvert.DeserializeObject<MirrorChangesJson>(changes);
                    ApplyIncrementalDeletions(changesJson, updateTransaction);
                }
                catch (Exception e)
                {
                    LoggerHelper.Error($"处理增量更新文件列表失败：changes.json={changesPath}，原因={e.Message}", e);
                    throw;
                }
            }
        }


        SetProgress(progress, 1);

        var di = new DirectoryInfo(originPath);
        if (di.Exists)
        {
            await CopyUpdatePayload(originPath, progress, true, default, copyDataFiles: true, copyInstallFiles: !containsCoreApplicationFiles, updateTransaction: updateTransaction);
        }

        var restartExecutablePath = exeName;
        if (containsCoreApplicationFiles)
        {
            var packageExecutablePath = FindMFAExecutableInDirectory(originPath);
            if (!string.IsNullOrWhiteSpace(packageExecutablePath))
            {
                var packageExecutableRelativePath = Path.GetRelativePath(originPath, packageExecutablePath);
                restartExecutablePath = Path.Combine(AppPaths.InstallRoot, packageExecutableRelativePath);
                LoggerHelper.Info($"检测到更新包中的主程序入口：源文件={packageExecutablePath}，重启目标={restartExecutablePath}");

                if (HasExecutableFileNameChanged(exeName, restartExecutablePath))
                {
                    LoggerHelper.Info($"检测到主程序文件名变更，将在更新完成后尝试把旧主程序改名为 backupMFA：旧文件={exeName}，新文件={restartExecutablePath}");
                }
            }

            LoggerHelper.Info($"更新包包含程序文件，直接写入安装目录：目标目录={AppPaths.InstallRoot}");
            await CopyUpdatePayload(
                originPath,
                progress,
                false,
                default,
                copyDataFiles: false,
                copyInstallFiles: true,
                continueOnCopyFailure: false,
                skipRunningExecutable: true,
                updateTransaction: updateTransaction);

        }

        // 所有数据和安装文件成功写入后再提交版本元数据。
        var newInterfacePath = Path.Combine(wpfDir, "interface.json");
        if (File.Exists(interfacePath))
        {
            var jsonContent = await File.ReadAllTextAsync(interfacePath);
            var @interface = JObject.Parse(jsonContent);
            if (@interface != null)
            {
                @interface["github"] = MaaProcessor.Interface?.Github ?? MaaProcessor.Interface?.Url;
                @interface["version"] = latestVersion;
            }
            updateTransaction.WriteAllText(newInterfacePath, @interface.ToString(Formatting.Indented));
        }

        updateTransaction.Commit();

        // 更新完成后一次性检测（按项目+版本查完整记录，命中即跳过；原生扩展 + controller 方式）。
        // 解释器取自**新落盘的** interface.json（而非内存中的旧 Interface），与 AgentHelper 启动
        // Agent 时的 ChildExec 解析路径一致（ReplacePlaceholder + 相对路径）；PI V2 支持多 Agent
        // （object[]），协议未声明 agent/libs 原生扩展归属哪个 Agent，故按保守策略取首个解释器
        // 探测全部原生扩展（多探不误判），并在日志中注明（详见 AgentNativeGuard 头注释）。
        // 检测在 updateTransaction.Commit() 之后执行：任何异常只记日志，绝不回滚/影响已提交的更新。
        try
        {
            var guardHost = OperatingSystem.IsAndroid() ? "android"
                : OperatingSystem.IsWindows() ? "windows"
                : OperatingSystem.IsMacOS() ? "macos"
                : OperatingSystem.IsLinux() ? "linux" : "unknown";
            var guardInterpreter = string.Empty;
            var guardAgentCount = 0;
            if (File.Exists(newInterfacePath))
            {
                var updatedInterface = JObject.Parse(await File.ReadAllTextAsync(newInterfacePath));
                var agentToken = updatedInterface["agent"];
                var agentConfigs = agentToken switch
                {
                    JArray arr => arr.OfType<JObject>().ToList(),
                    JObject obj => [obj],
                    _ => [],
                };
                guardAgentCount = agentConfigs.Count;
                var rawExec = agentConfigs.FirstOrDefault()?["child_exec"]?.ToString() ?? string.Empty;
                if (!string.IsNullOrWhiteSpace(rawExec))
                {
                    guardInterpreter = MaaInterface.ReplacePlaceholder(rawExec, AppPaths.DataRoot, true) ?? string.Empty;
                    if (guardInterpreter.Contains('/') || guardInterpreter.Contains('\\'))
                        guardInterpreter = Path.GetFullPath(guardInterpreter, AppPaths.DataRoot);
                }
            }
            if (guardAgentCount > 1)
                LoggerHelper.Info($"检测到 {guardAgentCount} 个 PI Agent（多 Agent 场景）：原生扩展按首个解释器统一探测（保守超集）");

            AgentNativeGuard.RunAfterUpdate(
                guardInterpreter,
                AppPaths.AgentDirectory,
                newInterfacePath,
                Path.Combine(AppPaths.ConfigDirectory, AgentNativeGuard.RecordsFileName),
                latestVersion,
                guardHost,
                LoggerHelper.Info);
        }
        catch (Exception ex)
        {
            LoggerHelper.Warning($"更新后组件兼容性检测异常（不影响更新结果）：{ex.Message}");
        }


        if (containsCoreApplicationFiles && HasExecutableFileNameChanged(exeName, restartExecutablePath))
            TryRenameExecutableToBackup(exeName, allowCurrentProcessExecutable: true);

        SetProgress(progress, 100);
        SetStatusText(textBlock, downloadSpeedTextBlock, LangKeys.UpdateCompleted.ToLocalization());
        Instances.RootViewModel.SetUpdating(false);

        if (closeDialog)
            Dismiss(sukiToast);
        shouldShowToast = true;
        action?.Invoke();

        if (isLocalPackage)
            CleanupLocalPackageExtractDirectory(tempExtractDir);
        else if (!keepArtifacts)
        {
            try
            {
                if (File.Exists(tempZipFilePath))
                    File.Delete(tempZipFilePath);
                if (Directory.Exists(tempExtractDir))
                    Directory.Delete(tempExtractDir, true);
            }
            catch (Exception ex)
            {
                LoggerHelper.Warning($"清理资源更新暂存文件失败：{ex.Message}");
            }
        }

        // 重启前执行清理（保存配置、释放资源等）
        Interlocked.Exchange(ref _restartPending, 1);
        DispatcherHelper.PostOnMainThread(() => Instances.TryBeforeClosed(true, true));
        await RestartApplicationAsync(restartExecutablePath);
    }
}
