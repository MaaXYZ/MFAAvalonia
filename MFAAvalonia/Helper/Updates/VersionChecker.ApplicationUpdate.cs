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
    public async static Task UpdateMFA(bool isGithub, bool noDialog = false)
    {
        Instances.RootViewModel.SetUpdating(true);
        ProgressBar? progress = null;
        TextBlock? textBlock = null;
        ISukiToast? sukiToast = null;

        // 初始化进度UI
        DispatcherHelper.PostOnMainThread(() =>
        {
            progress = new ProgressBar
            {
                Value = 0,
                Margin = new Thickness(0, 5),
                ShowProgressText = true
            };
            textBlock = new TextBlock
            {
                Text = LangKeys.GettingLatestSoftware.ToLocalization()
            };

            var stackPanel = new StackPanel();
            stackPanel.Children.Add(textBlock);
            stackPanel.Children.Add(progress);

            sukiToast = Instances.ToastManager.CreateToast()
                .WithTitle(LangKeys.SoftwareUpdate.ToLocalization())
                .WithContent(stackPanel)
                .Queue();
        });

        try
        {
            SetProgress(progress, 10);

            // 获取版本信息
            string downloadUrl, latestVersion, sha256;
            try
            {
                if (isGithub)
                {
                    var result = await GetLatestVersionAndDownloadUrlFromGithubAsync().ConfigureAwait(false);
                    downloadUrl = result.url;
                    latestVersion = result.latestVersion;
                    sha256 = result.sha256;
                }
                else
                    GetDownloadUrlFromMirror(GetLocalVersion(), "MFAAvalonia", CDK(), out downloadUrl, out latestVersion, out sha256, out _, isUI: true);
            }
            catch (Exception ex)
            {
                Dismiss(sukiToast);
                ToastHelper.Warn($"{LangKeys.FailToGetLatestVersionInfo.ToLocalization()}", ex.Message);
                LoggerHelper.Error($"获取 MFA 下载信息失败：source={(isGithub ? "GitHub" : "Mirror")}, reason={ex.Message}", ex);
                Instances.RootViewModel.SetUpdating(false);
                return;
            }

            // 版本验证
            SetProgress(progress, 50);
            var mirrocS = false;
            if (IsNewVersionAvailable(latestVersion, GetMaxVersion()))
            {
                latestVersion = GetMaxVersion();
                if (isGithub)
                {
                    var result = await GetLatestVersionAndDownloadUrlFromGithubAsync(targetVersion: latestVersion).ConfigureAwait(false);
                    downloadUrl = result.url;
                    sha256 = result.sha256;
                }
                else
                {
                    mirrocS = true;
                }
            }

            if (!IsNewVersionAvailable(latestVersion, GetLocalVersion()))
            {
                Dismiss(sukiToast);
                ToastHelper.Info(LangKeys.MFAIsLatestVersion.ToLocalization());
                Instances.RootViewModel.SetUpdating(false);
                return;
            }
            else if (mirrocS)
            {
                Dismiss(sukiToast);
                ToastHelper.Warn(LangKeys.Warning.ToLocalization(), LangKeys.SwitchUiUpdateSourceToGithub.ToLocalization());
                Instances.RootViewModel.SetUpdating(false);
                return;
            }


            // 准备临时目录
            var tempPath = AppPaths.TempMfaDirectory;
            Directory.CreateDirectory(tempPath);

            // 下载更新包
            SetText(textBlock, LangKeys.Downloading.ToLocalization());
            SetProgress(progress, 0);
            var tempZip = Path.Combine(tempPath, $"mfa_{latestVersion}{(OperatingSystem.IsAndroid() ? ".apk" : ".zip")}");
            (var downloadStatus, tempZip) = await DownloadWithRetry(downloadUrl, tempZip, progress, 3);
            if (!downloadStatus)
            {
                Dismiss(sukiToast);
                ToastHelper.Warn(LangKeys.Warning.ToLocalization(), LangKeys.DownloadFailed.ToLocalization());
                Instances.RootViewModel.SetUpdating(false);
                return;
            }

            // 解压文件
            SetProgress(progress, 20);
            var extractDir = Path.Combine(tempPath, $"mfa_{latestVersion}_extracted");
            if (Directory.Exists(extractDir))
                Directory.Delete(extractDir, true);
            SetText(textBlock, LangKeys.Verifying.ToLocalization());
            var sha256Verified = true;
            if (string.IsNullOrWhiteSpace(sha256))
            {
                LoggerHelper.Warning($"已跳过 SHA256 校验：文件={tempZip}，原因=未提供校验值");
            }
            else
            {
                sha256Verified = await VerifyFileSha256Async(tempZip, sha256);
                LoggerHelper.Info($"SHA256 校验结果：文件={tempZip}，通过={sha256Verified}");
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
                if (!downloadUrl.EndsWith(".apk", StringComparison.OrdinalIgnoreCase) ||
                    string.IsNullOrWhiteSpace(sha256) || !sha256Verified ||
                    PlatformApplicationRestart.InstallApkAsync == null)
                {
                    Dismiss(sukiToast);
                    ToastHelper.Warn(LangKeys.Warning.ToLocalization(), "Android Mirror 更新必须提供 APK 和有效 SHA256 校验值。", -1);
                    Instances.RootViewModel.SetUpdating(false);
                    return;
                }
                SetText(textBlock, LangKeys.ApplyingUpdate.ToLocalization());
                SetProgress(progress, 100);
                Instances.RootViewModel.SetUpdating(false);
                Dismiss(sukiToast);
                await PlatformApplicationRestart.InstallApkAsync(tempZip);
                return;
            }
            SetText(textBlock, LangKeys.Extracting.ToLocalization());
            UniversalExtractor.Extract(tempZip, extractDir);

            SetText(textBlock, LangKeys.ApplyingUpdate.ToLocalization());
            // 执行更新
            SetProgress(progress, 40);

            // 准备备份目录
            var backupDir = Path.Combine(AppPaths.BackupDirectory, DateTime.Now.ToString("yyyyMMddHHmmss"));
            Directory.CreateDirectory(backupDir);

            // 执行文件替换
            SetProgress(progress, 60);
            await ReplaceFilesWithRetry(extractDir, backupDir);

            SetProgress(progress, 100);

            // 获取当前可执行文件名以重启
            string exeName = Process.GetCurrentProcess().MainModule?.FileName ?? string.Empty;
            if (string.IsNullOrEmpty(exeName) || !File.Exists(exeName))
            {
                // 如果获取失败，尝试构建默认路径
                var processName = Process.GetCurrentProcess().ProcessName;
                var extension = RuntimeInformation.IsOSPlatform(OSPlatform.Windows) ? ".exe" : "";
                exeName = Path.Combine(AppContext.BaseDirectory, processName + extension);
            }

            // 在重启前给一点时间
            await Task.Delay(500);

            await RestartApplicationAsync(exeName);
        }
        finally
        {
            Instances.RootViewModel.SetUpdating(false);
            Dismiss(sukiToast);
            if (shouldShowToast)
            {
                DispatcherHelper.PostOnMainThread(() =>
                {
                    Instances.DialogManager.CreateDialog().WithContent(LangKeys.GameResourceUpdated.ToLocalization()).WithActionButton(LangKeys.Yes.ToLocalization(), _ =>
                        {
                            Process.Start(Process.GetCurrentProcess().MainModule?.FileName ?? string.Empty);
                            Instances.ShutdownApplication();
                        }, dismissOnClick: true, "Flat", "Accent")
                        .WithActionButton(LangKeys.No.ToLocalization(), _ =>
                        {
                            Dismiss(sukiToast);
                        }, dismissOnClick: true).TryShow();
                });
                shouldShowToast = false;
            }
        }
    }

    [Obsolete("旧的外部更新器探测逻辑，已废弃；不要在新的本地二合一更新链路中使用。")]
    private static string GetVersionFromCommand(string filePath)
    {
        try
        {
            LoggerHelper.Info($"目标更新器路径：文件={filePath}，存在={File.Exists(filePath)}");
            using var process = Process.Start(new ProcessStartInfo
            {
                WorkingDirectory = AppContext.BaseDirectory,
                FileName = filePath,
                Arguments = "--version",
                RedirectStandardOutput = true,
                UseShellExecute = false,
                CreateNoWindow = true
            });

            if (process != null)
            {
                process.WaitForExit();
                var output = process.StandardOutput.ReadToEnd().Trim();
                LoggerHelper.Info("获取到的版本信息: " + output);
                return Version.TryParse(output, out var version) ? version.ToString() : "";
            }
            return "";
        }
        catch
        {
            return "";
        }
    }

    private static string BuildArguments(string source, string target, string oldName, string newName)
    {
        var args = new List<string>
        {
            EscapeArgument(source),
            EscapeArgument(target)
        };

        if (!string.IsNullOrWhiteSpace(oldName))
            args.Add(EscapeArgument(oldName));

        if (!string.IsNullOrWhiteSpace(newName))
            args.Add(EscapeArgument(newName));

        return string.Join(" ", args);
    }

    // 处理含空格的参数
    private static string EscapeArgument(string arg) => $"\"{arg.Replace("\"", "\\\"")}\"";

    [Obsolete("旧的外部更新器链路，已废弃；新的本地二合一更新不应再调用此方法。")]
    async private static Task ApplySecureUpdate(string source, string target, string oldName = "", string newName = "")
    {
        source = Path.GetFullPath(source).Replace('\\', Path.DirectorySeparatorChar);
        target = Path.GetFullPath(target).Replace('\\', Path.DirectorySeparatorChar);

        target = target.TrimEnd('\\', '/');
        source = source.TrimEnd('\\', '/');

        string updaterPath = FindUpdaterExecutablePath(AppContext.BaseDirectory);

        if (!File.Exists(updaterPath))
        {
            LoggerHelper.Error($"更新器文件不存在：目录={AppContext.BaseDirectory}");
            throw new FileNotFoundException("更新程序源文件未找到");
        }

        // 仅执行一次chmod（修复重复执行问题）
        if (!RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
        {
            var chmodProcess = Process.Start("/bin/chmod", $"+x {updaterPath}");
            // 增强错误处理：检查进程是否启动成功
            if (chmodProcess == null)
            {
                LoggerHelper.Error("无法启动 chmod 进程，可能缺少权限。");
                throw new InvalidOperationException("设置更新器执行权限失败");
            }
            await chmodProcess.WaitForExitAsync();
            if (chmodProcess.ExitCode != 0)
            {
                LoggerHelper.Error($"chmod 执行失败：退出码={chmodProcess.ExitCode}");
                throw new InvalidOperationException("设置更新器执行权限失败");
            }
        }

        // 获取当前进程PID，传递给更新器（关键修改）
        var currentProcessId = Process.GetCurrentProcess().Id;

        // 构建命令参数
        var arguments = $"{BuildArguments(source, target, oldName, newName)} {EscapeArgument(currentProcessId.ToString())}";

        LoggerHelper.Info($"准备启动更新器：文件={updaterPath}，参数={arguments}");

        try
        {
            // 专门针对macOS系统的特殊处理
            if (RuntimeInformation.IsOSPlatform(OSPlatform.OSX))
            {
                // macOS: 使用nohup启动完全独立的后台进程
                var psi = new ProcessStartInfo
                {
                    FileName = "/bin/sh",
                    Arguments = $"-c \"cd '{AppContext.BaseDirectory}' && nohup '{updaterPath}' {arguments} > /dev/null 2>&1 &\"",
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = false,
                    RedirectStandardError = false
                };

                LoggerHelper.Info($"macOS shell 启动命令：/bin/sh \"cd '{AppContext.BaseDirectory}' && nohup '{updaterPath}' {arguments} > /dev/null 2>&1 &\"");

                using var shellProcess = Process.Start(psi);
                if (shellProcess?.HasExited == false)
                {
                    LoggerHelper.Info($"更新器已通过 macOS shell 启动：方式=nohup，进程ID={shellProcess.Id}");
                }
            }
            else
            {
                // 其他系统：保持原有逻辑

                var psi = new ProcessStartInfo
                {
                    WorkingDirectory = AppContext.BaseDirectory,
                    FileName = updaterPath, // 使用完整路径
                    Arguments = $"{BuildArguments(source, target, oldName, newName)} {EscapeArgument(currentProcessId.ToString())}",
                    CreateNoWindow = true,
                    WindowStyle = ProcessWindowStyle.Hidden
                };

                LoggerHelper.Info($"更新器启动命令：{updaterPath} {BuildArguments(source, target, oldName, newName)} {EscapeArgument(currentProcessId.ToString())}");

                using var updaterProcess = Process.Start(psi);
                if (updaterProcess?.HasExited == false)
                {
                    LoggerHelper.Info($"更新器已启动：进程ID={updaterProcess.Id}");
                }
            }
        }
        catch (Exception ex)
        {
            LoggerHelper.Error($"启动更新器失败：原因={ex.Message}", ex);
            throw;
        }
        finally
        {
            // 给更新器一些时间启动
            await Task.Delay(1000);
            DispatcherHelper.PostOnMainThread(Instances.RootView.BeforeClosed);
            Instances.ShutdownApplication();
        }
    }


    private static string CreateVersionBackup(string dir)
    {
        var backupPath = Path.Combine(AppContext.BaseDirectory, dir);

        Directory.CreateDirectory(backupPath);
        return backupPath;
    }

    async private static Task ReplaceFilesWithRetry(string sourceDir, string backupDir, int maxRetry = 3)
    {
        foreach (var file in Directory.EnumerateFiles(sourceDir, "*", SearchOption.AllDirectories))
        {
            var relativePath = Path.GetRelativePath(sourceDir, file);
            var targetPath = Path.Combine(AppContext.BaseDirectory, relativePath);
            var backupPath = Path.Combine(backupDir, relativePath);

            for (int i = 0; i < maxRetry; i++)
            {
                try
                {
                    if (File.Exists(targetPath))
                    {
                        Directory.CreateDirectory(Path.GetDirectoryName(backupPath));
                        File.Move(targetPath, backupPath, overwrite: true);
                    }
                    // 确保目标目录存在
                    var destDir = Path.GetDirectoryName(targetPath);
                    if (!Directory.Exists(destDir)) Directory.CreateDirectory(destDir);

                    File.Move(file, targetPath, overwrite: true);
                    break;
                }
                catch (IOException ex) when (i < maxRetry - 1)
                {
                    await Task.Delay(1000 * (i + 1));
                    LoggerHelper.Warning($"文件替换重试: {ex.Message}");
                }
            }
        }
    }

    public async static Task UpdateMaaFw()
    {
        Instances.RootViewModel.SetUpdating(true);
        ProgressBar? progress = null;
        TextBlock? textBlock = null;
        ISukiToast? sukiToast = null;

        // UI初始化（与原有逻辑保持一致）
        DispatcherHelper.PostOnMainThread(() =>
        {
            progress = new ProgressBar
            {
                Value = 0,
                Margin = new Thickness(0, 5),
                ShowProgressText = true
            };
            textBlock = new TextBlock
            {
                Text = LangKeys.GettingLatestMaaFW.ToLocalization()
            };
            var stackPanel = new StackPanel();
            stackPanel.Children.Add(textBlock);
            stackPanel.Children.Add(progress);
            sukiToast = Instances.ToastManager.CreateToast()
                .WithTitle(LangKeys.UpdateMaaFW.ToLocalization())
                .WithContent(stackPanel).Queue();
        });

        try
        {
            // 版本信息获取（保持原有逻辑）
            SetProgress(progress, 10);
            var resId = "MaaFramework";
            var currentVersion = MaaUtility.MaaVersion();
            string downloadUrl = string.Empty, latestVersion = string.Empty, sha256 = string.Empty;
            try
            {
                GetDownloadUrlFromMirror(currentVersion, resId, CDK(), out downloadUrl, out latestVersion, out sha256, out _, "MFA", true);
            }
            catch (Exception ex)
            {
                Dismiss(sukiToast);
                ToastHelper.Warn($"{LangKeys.FailToGetLatestVersionInfo.ToLocalization()}", ex.Message, -1);
                LoggerHelper.Error($"获取资源更新地址失败：来源=Mirror，资源ID={resId}，当前版本={currentVersion}，原因={ex.Message}", ex);
                Instances.RootViewModel.SetUpdating(false);
                return;
            }
            // 版本校验（保持原有逻辑）
            SetProgress(progress, 50);
            if (!IsNewVersionAvailable(latestVersion, currentVersion))
            {
                Dismiss(sukiToast);
                ToastHelper.Info(LangKeys.MaaFwIsLatestVersion.ToLocalization());
                Instances.RootViewModel.SetUpdating(false);
                return;
            }

            // 下载与解压（优化为使用DownloadWithRetry）
            var tempPath = AppPaths.TempMaaFwDirectory;
            Directory.CreateDirectory(tempPath);
            var tempZip = Path.Combine(tempPath, $"maafw_{latestVersion}.zip");
            SetText(textBlock, LangKeys.Downloading.ToLocalization());
            (var downloadStatus, tempZip) = await DownloadWithRetry(downloadUrl, tempZip, progress, 3);
            if (!downloadStatus)
            {
                Dismiss(sukiToast);
                ToastHelper.Warn(LangKeys.Warning.ToLocalization(), LangKeys.DownloadFailed.ToLocalization());
                Instances.RootViewModel.SetUpdating(false);
                return;
            }

            SetText(textBlock, LangKeys.ApplyingUpdate.ToLocalization());
            // 文件替换（复用ReplaceFilesWithRetry）
            SetProgress(progress, 0);
            var extractDir = Path.Combine(tempPath, $"maafw_{latestVersion}_extracted");
            if (Directory.Exists(extractDir))
                Directory.Delete(extractDir, true);
            ZipFile.ExtractToDirectory(tempZip, extractDir);
            SetProgress(progress, 20);

            var utf8Bytes = Encoding.UTF8.GetBytes(AppContext.BaseDirectory);
            var utf8BaseDirectory = Encoding.UTF8.GetString(utf8Bytes);
            var sourceBytes = Encoding.UTF8.GetBytes(Path.Combine(extractDir, "bin"));
            var sourceDirectory = Encoding.UTF8.GetString(sourceBytes);
            SetProgress(progress, 100);

            // 清理与重启（复用ApplySecureUpdate）
            await ApplySecureUpdate(sourceDirectory, utf8BaseDirectory, Process.GetCurrentProcess().MainModule.ModuleName);
        }
        finally
        {
            Instances.RootViewModel.SetUpdating(false);
            Dismiss(sukiToast);
        }
    }

    async private static Task ExecuteTasksAsync()
    {
        try
        {
            while (Queue.TryDequeue(out var task))
            {
                await _queueLock.WaitAsync();
                try
                {
                    LoggerHelper.Info($"开始执行更新任务：名称={task.Name}");
                    await task.Action();
                    LoggerHelper.Info($"更新任务完成：名称={task.Name}");
                }
                finally
                {
                    _queueLock.Release();
                }
            }
        }
        finally
        {
            Instances.RootViewModel.SetUpdating(false);
        }
    }
}
