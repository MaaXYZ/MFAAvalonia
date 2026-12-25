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
    private static async Task StopTaskersAndAgentsForUpdateAsync()
    {
        LoggerHelper.Info("程序更新前开始停止所有 MaaTasker 和 Agent 进程。");
        await Task.Run(() =>
        {
            foreach (var processor in MaaProcessor.Processors.ToList())
            {
                try
                {
                    processor.SetTasker(requireAllStopped: true);
                }
                catch (Exception ex)
                {
                    LoggerHelper.Error($"程序更新前清理实例失败：实例ID={processor.InstanceId}，原因={ex.Message}", ex);
                    throw;
                }
            }
        });
        LoggerHelper.Info("程序更新前所有 MaaTasker 和 Agent 进程已停止。");
    }

    private static void ApplyIncrementalDeletions(MirrorChangesJson? changes, UpdateFileTransaction updateTransaction)
    {
        DeleteIncrementalFiles(changes?.Deleted, "Deleted", updateTransaction);
        DeleteIncrementalFiles(changes?.Modified, "Modified", updateTransaction);

        var directories = (changes?.DeletedDirectories ?? [])
            .Select(relativePath =>
            {
                if (!TryGetSafeUpdateTargetPath(relativePath, out var fullPath))
                    throw new InvalidDataException($"增量更新包含越界删除目录：{relativePath}");
                return (relativePath, fullPath);
            })
            .Where(item => Directory.Exists(item.fullPath))
            .OrderByDescending(item => item.fullPath.Count(c => c == Path.DirectorySeparatorChar || c == Path.AltDirectorySeparatorChar));

        foreach (var (relativePath, fullPath) in directories)
        {
            LoggerHelper.Info($"准备删除增量更新中标记为 deleted_dir 的目录：相对路径={relativePath}，目录={fullPath}");
            DeleteDirectoryForUpdate(relativePath, fullPath);
        }

        foreach (var relativePath in changes?.AddedDirectories ?? [])
        {
            if (!TryGetSafeUpdateTargetPath(relativePath, out var fullPath))
                throw new InvalidDataException($"增量更新包含越界新增目录：{relativePath}");

            LoggerHelper.Info($"准备创建增量更新中标记为 added_dir 的目录：相对路径={relativePath}，目录={fullPath}");
            Directory.CreateDirectory(fullPath);
        }
    }

    private static void DeleteIncrementalFiles(IEnumerable<string>? relativePaths, string changeType, UpdateFileTransaction updateTransaction)
    {
        foreach (var relativePath in relativePaths ?? [])
        {
            if (!TryGetSafeUpdateTargetPath(relativePath, out var fullPath))
                throw new InvalidDataException($"增量更新包含越界{changeType}路径：{relativePath}");
            if (!File.Exists(fullPath))
                continue;

            LoggerHelper.Info($"准备删除增量更新中标记为 {changeType} 的文件：文件={fullPath}");
            updateTransaction.DeleteFile(fullPath);
            if (File.Exists(fullPath))
                throw new IOException($"无法删除或备份增量更新文件：{fullPath}");
        }
    }

    private static void DeleteDirectoryForUpdate(string relativePath, string directoryPath)
    {
        const int maxRetries = 5;
        for (var attempt = 1; attempt <= maxRetries; attempt++)
        {
            try
            {
                // deleted_dir entries are processed deepest-first after their files are removed.
                // Refuse to recursively delete unexpected contents so an incomplete manifest
                // cannot remove user files or files written later in the same update.
                Directory.Delete(directoryPath, recursive: false);
                return;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                if (attempt == maxRetries)
                    break;
                LoggerHelper.Warning($"删除增量更新目录失败，准备重试：第 {attempt}/{maxRetries} 次，目录={directoryPath}，原因={ex.Message}");
                Thread.Sleep(500 * attempt);
            }
        }

        PendingUpdateDeletionHelper.EnqueueDirectory(relativePath);
        LoggerHelper.Warning($"删除增量更新目录失败，已加入下次启动待删除清单：相对路径={relativePath}，目录={directoryPath}");
    }

    /// <summary>
    /// 跨平台重启应用（仅 macOS 处理权限和启动逻辑，Windows/Linux 保留原有逻辑）
    /// </summary>
    /// <param name="exeName">应用可执行文件路径</param>
    public async static Task RestartApplicationAsync(string exeName)
    {
        // 本方法有两处调用点，若被重复触发，第二次会在锁已释放的情况下再拉起一个进程，
        // 那个进程必然拿不到单实例锁而弹窗。这里做一次单次化保护。
        if (Interlocked.Exchange(ref _restartStarted, 1) != 0)
        {
            LoggerHelper.Info("已存在重启请求，忽略本次重复调用");
            return;
        }

        LoggerHelper.Info($"准备重新启动应用：可执行文件={exeName}");
        LoggerHelper.Info("当前 MFA 进程即将退出。");
        // 日志句柄在各分支真正启动/退出前才释放，避免释放单实例锁阶段的告警写不进日志
        if (OperatingSystem.IsAndroid())
        {
            if (PlatformApplicationRestart.RestartAsync != null)
            {
                LoggerHelper.DisposeLogger();
                await PlatformApplicationRestart.RestartAsync();
            }
            else
            {
                LoggerHelper.DisposeLogger();
                Instances.ShutdownApplication(forceStop: true);
            }
            return;
        }

        if (OperatingSystem.IsMacOS())
        {
            // ==== 仅 macOS 执行专属逻辑 ====
            try
            {
                // 1. 自动赋予执行权限（解决 Permission denied）
                await GrantMacOSExecutePermissionAsync(exeName);

                // 2. macOS 专属启动方式
                LoggerHelper.DisposeLogger();
                StartMacOSApplication(exeName);
                // 3. 短暂延迟确保新进程启动，再关闭当前应用
                await Task.Delay(1000);
                Instances.ShutdownApplication();
            }
            catch (Exception ex)
            {
                Console.WriteLine($"macOS 启动应用失败：{ex.Message}");
                LoggerHelper.DisposeLogger();
                throw;
            }
        }
        else
        {
            // ==== Windows/Linux ====
            // 先在本进程侧释放单实例锁，再拉起新进程；否则新进程启动时本进程尚未退出，
            // 会拿到 isNewInstance=false 并弹出「同一路径下只能启动一个实例！」后自我关闭。
            // 顺序与 Instances.RestartApplication 的既有实现保持一致。
            if (!await AppRuntime.ReleaseMutexAsync())
            {
                // 锁没真正释放时继续启动，替代进程必然被判为第二实例，最终弹窗并自我关闭。
                // 直接强制退出，由操作系统在进程结束时回收互斥量，用户手动重开即可。
                LoggerHelper.Error("重启前释放单实例锁超时，改为强制退出，请手动重新启动应用");
                LoggerHelper.DisposeLogger();
                Instances.ShutdownApplication(forceStop: true);
                return;
            }

            try
            {
                Process.Start(exeName);
            }
            catch (Exception ex)
            {
                // 锁已释放但替代进程没能启动：不能继续留着，否则本进程会变成一个
                // 不持有单实例锁的实例，用户再次启动时就会出现双开。
                LoggerHelper.Error($"启动替代进程失败，准备关闭当前实例：{ex.Message}", ex);
                LoggerHelper.DisposeLogger();
                Instances.ShutdownApplication();
                return;
            }

            LoggerHelper.DisposeLogger();
            Instances.ShutdownApplication();
        }
    }

    /// <summary>
    /// macOS 专属：给文件赋予执行权限（chmod +x）
    /// </summary>
    async private static Task GrantMacOSExecutePermissionAsync(string filePath)
    {
        if (!File.Exists(filePath))
        {
            // 处理 .app 应用包（macOS 标准格式，无需赋予权限，直接用 open 启动）
            if (Directory.Exists(filePath) && Path.GetExtension(filePath).Equals(".app", StringComparison.OrdinalIgnoreCase))
            {
                return;
            }
            throw new FileNotFoundException("macOS 目标可执行文件不存在", filePath);
        }

        // 执行 chmod +x 命令（转义路径中的单引号，避免空格/特殊字符报错）
        string escapedPath = filePath.Replace("'", "\\'");
        ProcessStartInfo chmodInfo = new ProcessStartInfo
        {
            FileName = "/bin/bash",
            Arguments = $"-c \"chmod +x '{escapedPath}'\"",
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardError = true
        };

        using Process chmodProcess = Process.Start(chmodInfo)!;
        string error = await chmodProcess.StandardError.ReadToEndAsync();
        await chmodProcess.WaitForExitAsync();

        if (chmodProcess.ExitCode != 0)
        {
            throw new InvalidOperationException($"赋予 macOS 执行权限失败：{error}");
        }
    }

    /// <summary>
    /// macOS 专属：启动应用（兼容二进制文件和 .app 包）
    /// </summary>
    private static void StartMacOSApplication(string exePath)
    {
        ProcessStartInfo startInfo = new ProcessStartInfo();

        if (Directory.Exists(exePath) && Path.GetExtension(exePath).Equals(".app", StringComparison.OrdinalIgnoreCase))
        {
            // 启动 .app 应用包（使用系统 open 命令）
            startInfo.FileName = "/usr/bin/open";
            startInfo.Arguments = $"\"{exePath}\"";
        }
        else
        {
            // 启动普通二进制文件（已赋予执行权限，可直接启动）
            startInfo.FileName = exePath;
            startInfo.WorkingDirectory = Path.GetDirectoryName(exePath) ?? Environment.CurrentDirectory;
        }

        startInfo.UseShellExecute = false;
        startInfo.CreateNoWindow = true;
        Process.Start(startInfo);
    }

    /// <summary>
    /// 将源目录（newPath）的所有内容复制到目标目录（oldPath）
    /// 1. 缺失的目标目录自动创建
    /// 2. 目标文件已存在时，先调用 DeleteFileWithBackup 备份删除
    /// 3. 复制后设置目标文件为普通属性（Normal）
    /// 4. 支持进度显示、公告文件特殊处理、取消操作
    /// </summary>
    /// <param name="newPath">源目录路径（要复制的目录）</param>
    /// <param name="oldPath">目标目录路径（复制到的目录）</param>
    /// <param name="progressBar">进度条控件（用于显示复制进度）</param>
    /// <param name="saveAnnouncement">是否启用公告文件特殊处理</param>
    /// <param name="cancellationToken">取消令牌（用于中断复制操作）</param>
    public async static Task CopyAndDelete(
        string newPath,
        string oldPath,
        ProgressBar? progressBar = null,
        bool saveAnnouncement = false,
        CancellationToken cancellationToken = default,
        bool skipCoreApplicationFiles = false)
    {
        // 1. 参数合法性验证（保持原有逻辑，空路径/源目录不存在直接返回）
        if (string.IsNullOrWhiteSpace(newPath) || string.IsNullOrWhiteSpace(oldPath) || !Directory.Exists(newPath))
            return;

        // 2. 统计源目录总文件数（用于进度条初始化）
        int totalFileCount = Directory.EnumerateFiles(newPath, "*", SearchOption.AllDirectories)
            .Count(file => !skipCoreApplicationFiles
                           || !IsCoreApplicationFile(Path.GetRelativePath(newPath, file)));

        // 3. 初始化进度条（UI操作需通过 Invoke 确保线程安全）
        DispatcherHelper.PostOnMainThread(() =>
        {
            progressBar?.Maximum = 100;
            progressBar?.Value = 0;
            progressBar?.IsVisible = true;
        });

        // 4. 进度计数器（递归中共享进度状态，避免线程安全问题）
        var progressCounter = new ProgressCounter()
        {
            Total = totalFileCount
        };

        try
        {
            // 5. 递归复制目录（核心逻辑，异步支持）
            await CopyDirectoryRecursively(
                newPath, oldPath, newPath, progressBar, saveAnnouncement, cancellationToken, progressCounter, skipCoreApplicationFiles);
        }
        catch (OperationCanceledException)
        {
            // 取消操作时可添加日志或后续处理
            DispatcherHelper.PostOnMainThread(() => progressBar?.IsVisible = false);
            throw; // 如需上层处理取消异常，可抛出；否则直接捕获忽略
        }

        // 6. 复制完成隐藏进度条
        DispatcherHelper.PostOnMainThread(() => progressBar?.IsVisible = false);
    }

    private async static Task CopyUpdatePayload(
        string sourceRoot,
        ProgressBar? progressBar = null,
        bool saveAnnouncement = false,
        CancellationToken cancellationToken = default,
        bool copyDataFiles = true,
        bool copyInstallFiles = true,
        string? installTargetRootOverride = null,
        bool continueOnCopyFailure = false,
        bool skipRunningExecutable = false,
        UpdateFileTransaction? updateTransaction = null)
    {
        if (string.IsNullOrWhiteSpace(sourceRoot) || !Directory.Exists(sourceRoot))
            return;

        var files = Directory.EnumerateFiles(sourceRoot, "*", SearchOption.AllDirectories)
            .Select(file => new
            {
                SourceFile = file,
                RelativePath = Path.GetRelativePath(sourceRoot, file)
            })
            .Where(item =>
            {
                var isDataFile = IsDataRootRelativePath(item.RelativePath);
                return (copyDataFiles && isDataFile) || (copyInstallFiles && !isDataFile);
            })
            .ToList();

        DispatcherHelper.PostOnMainThread(() =>
        {
            progressBar?.Maximum = 100;
            progressBar?.Value = 0;
            progressBar?.IsVisible = true;
        });

        var progressCounter = new ProgressCounter
        {
            Total = files.Count
        };

        foreach (var item in files)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var isDataFile = IsDataRootRelativePath(item.RelativePath);
            var targetRoot = isDataFile
                ? AppPaths.DataRoot
                : installTargetRootOverride ?? AppPaths.InstallRoot;
            var targetFile = Path.Combine(targetRoot, item.RelativePath);
            var currentProcessPath = Process.GetCurrentProcess().MainModule?.FileName ?? string.Empty;
            if (skipRunningExecutable
                && !string.IsNullOrWhiteSpace(currentProcessPath)
                && string.Equals(
                    Path.GetFullPath(targetFile),
                    Path.GetFullPath(currentProcessPath),
                    StringComparison.OrdinalIgnoreCase))
            {
                var replacement = await TryReplaceRunningExecutableAsync(item.SourceFile, targetFile, cancellationToken);
                if (!replacement.replaced)
                {
                    if (!continueOnCopyFailure)
                        throw new IOException($"替换当前正在运行的同名主程序失败：{targetFile}");

                    LoggerHelper.Warning($"替换当前正在运行的同名主程序失败，已按继续模式跳过：文件={targetFile}");
                    progressCounter.Current++;
                    DispatcherHelper.PostOnMainThread(() =>
                    {
                        if (progressBar == null || progressCounter.Total <= 0)
                            return;

                        var percentage = Math.Round((progressCounter.Current * 100.0) / progressCounter.Total, 1);
                        progressBar.Value = Math.Min(percentage, 100);
                    });
                    continue;
                }

                if (updateTransaction != null && replacement.backupPath != null)
                    updateTransaction.TrackReplacement(targetFile, replacement.backupPath);

                progressCounter.Current++;
                DispatcherHelper.PostOnMainThread(() =>
                {
                    if (progressBar == null || progressCounter.Total <= 0)
                        return;

                    var percentage = Math.Round((progressCounter.Current * 100.0) / progressCounter.Total, 1);
                    progressBar.Value = Math.Min(percentage, 100);
                });
                continue;
            }

            var targetDir = Path.GetDirectoryName(targetFile);
            if (!string.IsNullOrWhiteSpace(targetDir) && !Directory.Exists(targetDir))
                Directory.CreateDirectory(targetDir);

            if (saveAnnouncement
                && targetFile.Contains(AnnouncementViewModel.AnnouncementFolder, StringComparison.OrdinalIgnoreCase)
                && Path.GetExtension(item.SourceFile).Equals(".md", StringComparison.OrdinalIgnoreCase))
            {
                await HandleAnnouncementFile(item.SourceFile, targetFile, cancellationToken);
            }

            var maxRetries = 5;
            var copySuccess = false;
            for (var i = 0; i < maxRetries; i++)
            {
                try
                {
                    await Task.Run(() =>
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        if (updateTransaction != null)
                        {
                            updateTransaction.ReplaceFile(item.SourceFile, targetFile, cancellationToken);
                        }
                        else
                        {
                            var tempTarget = targetFile + ".pending_update";
                            try
                            {
                                File.Copy(item.SourceFile, tempTarget, overwrite: true);
                            }
                            catch
                            {
                                if (File.Exists(tempTarget)) File.Delete(tempTarget);
                                throw;
                            }
                            if (File.Exists(targetFile))
                                DeleteFileWithBackup(targetFile);
                            File.Move(tempTarget, targetFile, overwrite: true);
                            RestoreUnixExecutablePermission(targetFile);
                        }
                    }, cancellationToken);

                    File.SetAttributes(targetFile, FileAttributes.Normal);
                    copySuccess = true;
                    break;
                }
                catch (IOException ex) when (!cancellationToken.IsCancellationRequested)
                {
                    LoggerHelper.Warning($"复制文件失败，准备重试：第 {i + 1}/{maxRetries} 次，源文件={item.SourceFile}，目标文件={targetFile}，原因={ex.Message}");
                    await Task.Delay(1000, cancellationToken);
                }
                catch (UnauthorizedAccessException ex)
                {
                    LoggerHelper.Warning($"复制文件被拒绝，准备重试：第 {i + 1}/{maxRetries} 次，源文件={item.SourceFile}，目标文件={targetFile}，原因={ex.Message}");
                    await Task.Delay(1000, cancellationToken);
                }
            }

            if (!copySuccess)
            {
                if (continueOnCopyFailure)
                {
                    LoggerHelper.Warning($"复制文件失败，已按继续模式跳过：源文件={item.SourceFile}，目标文件={targetFile}");
                    progressCounter.Current++;
                    DispatcherHelper.PostOnMainThread(() =>
                    {
                        if (progressBar == null || progressCounter.Total <= 0)
                            return;

                        var percentage = Math.Round((progressCounter.Current * 100.0) / progressCounter.Total, 1);
                        progressBar.Value = Math.Min(percentage, 100);
                    });
                    continue;
                }

                throw new IOException($"Failed to copy file after {maxRetries} attempts: {item.SourceFile} -> {targetFile}");
            }

            progressCounter.Current++;
            DispatcherHelper.PostOnMainThread(() =>
            {
                if (progressBar == null || progressCounter.Total <= 0)
                    return;

                var percentage = Math.Round((progressCounter.Current * 100.0) / progressCounter.Total, 1);
                progressBar.Value = Math.Min(percentage, 100);
            });
        }

        DispatcherHelper.PostOnMainThread(() => progressBar?.IsVisible = false);
    }

    /// <summary>
    /// 递归复制目录内容（核心异步逻辑）
    /// </summary>
    async private static Task CopyDirectoryRecursively(
        string sourceDir,
        string targetDir,
        string sourceRootDir,
        ProgressBar? progressBar,
        bool saveAnnouncement,
        CancellationToken cancellationToken,
        ProgressCounter progressCounter,
        bool skipCoreApplicationFiles)
    {
        // 响应取消请求
        cancellationToken.ThrowIfCancellationRequested();

        // 7. 自动创建目标目录（含所有父目录）
        if (!Directory.Exists(targetDir))
        {
            Directory.CreateDirectory(targetDir);
        }

        // 8. 遍历并复制当前目录下的所有文件
        foreach (string sourceFile in Directory.GetFiles(sourceDir))
        {
            cancellationToken.ThrowIfCancellationRequested();

            string fileName = Path.GetFileName(sourceFile);
            string relativePath = Path.GetRelativePath(sourceRootDir, sourceFile);
            if (skipCoreApplicationFiles && IsCoreApplicationFile(relativePath))
            {
                LoggerHelper.Warning($"已跳过复制核心程序文件到资源目录：相对路径={relativePath}");
                continue;
            }
            string targetFile = Path.Combine(targetDir, fileName);

            // 9. 公告文件特殊处理（仅当 saveAnnouncement 为 true 时执行）
            if (saveAnnouncement
                && targetFile.Contains(AnnouncementViewModel.AnnouncementFolder, StringComparison.OrdinalIgnoreCase)
                && Path.GetExtension(fileName).Equals(".md", StringComparison.OrdinalIgnoreCase))
            {
                await HandleAnnouncementFile(sourceFile, targetFile, cancellationToken);
            }

            // 10 & 11. 异步复制文件（含重试机制）
            int maxRetries = 5;
            bool copySuccess = false;
            for (int i = 0; i < maxRetries; i++)
            {
                try
                {
                    await Task.Run(() =>
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        var tempTarget = targetFile + ".pending_update";
                        try
                        {
                            File.Copy(sourceFile, tempTarget, overwrite: true);
                        }
                        catch
                        {
                            if (File.Exists(tempTarget)) File.Delete(tempTarget);
                            throw;
                        }
                        if (File.Exists(targetFile))
                            DeleteFileWithBackup(targetFile);
                        File.Move(tempTarget, targetFile, overwrite: true);
                        RestoreUnixExecutablePermission(targetFile);
                    }, cancellationToken);

                    // 12. 设置目标文件为普通属性（清除只读/隐藏等限制）
                    File.SetAttributes(targetFile, FileAttributes.Normal);
                    copySuccess = true;
                    break;
                }
                catch (IOException ex) when (!cancellationToken.IsCancellationRequested)
                {
                    // 文件被锁定时，记录警告并重试
                    LoggerHelper.Warning($"复制文件失败，准备重试：第 {i + 1}/{maxRetries} 次，源文件={sourceFile}，目标文件={targetFile}，原因={ex.Message}");
                    await Task.Delay(1000, cancellationToken);
                }
                catch (UnauthorizedAccessException ex)
                {
                    // 权限不足时，记录警告并重试
                    LoggerHelper.Warning($"复制文件被拒绝，准备重试：第 {i + 1}/{maxRetries} 次，源文件={sourceFile}，目标文件={targetFile}，原因={ex.Message}");
                    await Task.Delay(1000, cancellationToken);
                }
            }

            if (!copySuccess)
            {
                throw new IOException($"Failed to copy file after {maxRetries} attempts: {sourceFile} -> {targetFile}");
            }

            // 13. 更新进度条（线程安全）
            progressCounter.Current++;
            DispatcherHelper.PostOnMainThread(() =>
            {
                double percentage = Math.Round((progressCounter.Current * 100.0) / progressCounter.Total, 1);
                // 确保百分比不超过100（防止极端情况下的计算误差）
                progressBar.Value = Math.Min(percentage, 100);
            });
        }

        // 14. 递归处理所有子目录
        foreach (string sourceSubDir in Directory.GetDirectories(sourceDir))
        {
            cancellationToken.ThrowIfCancellationRequested();

            string subDirName = Path.GetFileName(sourceSubDir);
            string targetSubDir = Path.Combine(targetDir, subDirName);

            await CopyDirectoryRecursively(
                sourceSubDir, targetSubDir, sourceRootDir, progressBar, saveAnnouncement, cancellationToken, progressCounter, skipCoreApplicationFiles);
        }
    }

    /// <summary>
    /// 公告文件特殊处理（内容对比 + 配置更新）
    /// </summary>
    async private static Task HandleAnnouncementFile(
        string sourceFile,
        string targetFile,
        CancellationToken cancellationToken)
    {
        if (File.Exists(targetFile))
        {
            // 异步读取文件内容（避免IO阻塞）
            string sourceContent = await File.ReadAllTextAsync(sourceFile, cancellationToken);
            string destContent = await File.ReadAllTextAsync(targetFile, cancellationToken);

            // 内容不一致时，重置公告不显示配置
            if (!string.Equals(sourceContent, destContent, StringComparison.Ordinal))
            {
                GlobalConfiguration.SetValue(ConfigurationKeys.DoNotShowAnnouncementAgain, bool.FalseString);
            }
        }
        else
        {
            // 目标文件不存在，直接重置配置
            GlobalConfiguration.SetValue(ConfigurationKeys.DoNotShowAnnouncementAgain, bool.FalseString);
        }
    }

    /// <summary>
    /// 进度计数器（用于递归中共享进度状态）
    /// </summary>
    private class ProgressCounter
    {
        public int Current { get; set; } = 0;
        public int Total { get; set; } = 0;
    }

    private static void RestoreUnixExecutablePermission(string filePath)
    {
        if (OperatingSystem.IsWindows() || !File.Exists(filePath) || !IsLikelyExecutablePath(filePath))
            return;

        try
        {
            var mode = File.GetUnixFileMode(filePath);
            File.SetUnixFileMode(filePath, mode
                | UnixFileMode.UserExecute
                | UnixFileMode.GroupExecute
                | UnixFileMode.OtherExecute);
        }
        catch (Exception ex)
        {
            LoggerHelper.Warning($"恢复 Unix 执行权限失败：文件={filePath}，原因={ex.Message}");
        }
    }

    private static bool IsLikelyExecutablePath(string filePath)
    {
        var normalizedPath = filePath.Replace('\\', '/');
        if (normalizedPath.Contains("/python/bin/", StringComparison.OrdinalIgnoreCase)
            || (normalizedPath.Contains("/runtimes/", StringComparison.OrdinalIgnoreCase)
                && normalizedPath.Contains("/native/", StringComparison.OrdinalIgnoreCase))
            || normalizedPath.Contains("/libs/MaaAgentBinary/", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        var extension = Path.GetExtension(filePath);
        return string.IsNullOrEmpty(extension)
            || extension.Equals(".sh", StringComparison.OrdinalIgnoreCase)
            || extension.Equals(".command", StringComparison.OrdinalIgnoreCase);
    }

    private static void RemoveSupersededPythonMetadata(string sourceRoot, string targetRoot, UpdateFileTransaction transaction)
    {
        var sourcePython = Path.Combine(sourceRoot, "python");
        if (!Directory.Exists(sourcePython) || (File.GetAttributes(sourcePython) & FileAttributes.ReparsePoint) != 0)
            return;

        // Only replace metadata for distributions supplied by this package. A resource-only
        // update must not clear a user's Python environment or unrelated installed packages.
        var options = new EnumerationOptions
        {
            RecurseSubdirectories = true,
            AttributesToSkip = FileAttributes.ReparsePoint,
            IgnoreInaccessible = false
        };
        var incomingDirectories = Directory.EnumerateDirectories(sourcePython, "*.dist-info", options)
            .Where(path => string.Equals(Path.GetFileName(Path.GetDirectoryName(path)), "site-packages", StringComparison.OrdinalIgnoreCase))
            .GroupBy(Path.GetDirectoryName);
        foreach (var group in incomingDirectories)
        {
            var relativePath = Path.GetRelativePath(sourceRoot, group.Key!);
            var targetSitePackages = Path.Combine(targetRoot, relativePath);
            if (!Directory.Exists(targetSitePackages))
                continue;

            // Do not follow a user-managed environment linked outside the installation.
            var linked = false;
            for (var directory = new DirectoryInfo(targetSitePackages); directory != null; directory = directory.Parent)
            {
                if ((directory.Attributes & FileAttributes.ReparsePoint) != 0)
                {
                    linked = true;
                    break;
                }
                if (string.Equals(directory.FullName, Path.GetFullPath(targetRoot), StringComparison.OrdinalIgnoreCase))
                    break;
            }
            if (linked)
                continue;

            var incomingNames = group.Select(ReadPythonDistributionName).Where(name => name != null).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var incomingFolders = group.Select(Path.GetFileName).ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (var installed in Directory.EnumerateDirectories(targetSitePackages, "*.dist-info"))
            {
                if ((File.GetAttributes(installed) & FileAttributes.ReparsePoint) != 0
                    || incomingFolders.Contains(Path.GetFileName(installed)))
                    continue;
                var name = ReadPythonDistributionName(installed);
                if (name != null && incomingNames.Contains(name))
                {
                    // Move the whole directory, not just its files: even an empty dist-info
                    // directory can shadow the new version in importlib.metadata discovery.
                    LoggerHelper.Info($"移除更新包已替换的 Python 包元数据：{installed}");
                    transaction.DeleteDirectory(installed);
                }
            }
        }
    }

    private static string? ReadPythonDistributionName(string metadataDirectory)
    {
        var metadataPath = Path.Combine(metadataDirectory, "METADATA");
        if (!File.Exists(metadataPath) || (File.GetAttributes(metadataPath) & FileAttributes.ReparsePoint) != 0)
            return null;
        foreach (var line in File.ReadLines(metadataPath))
        {
            if (string.IsNullOrWhiteSpace(line))
                break;
            if (line.StartsWith("Name:", StringComparison.OrdinalIgnoreCase))
            {
                var name = line[5..].Trim();
                return name.Length == 0 ? null : Regex.Replace(name, "[-_.]+", "-").ToLowerInvariant();
            }
        }
        return null;
    }

    private sealed class UpdateFileTransaction : IDisposable
    {
        private sealed record FileChange(string TargetPath, string? BackupPath, bool IsDirectory = false);

        private readonly string _backupRoot;
        private readonly List<FileChange> _changes = [];
        private int _nextBackupId;
        private bool _committed;

        public UpdateFileTransaction(string tempRoot)
        {
            _backupRoot = Path.Combine(tempRoot, $"update_rollback_{Guid.NewGuid():N}");
            Directory.CreateDirectory(_backupRoot);
        }

        public void DeleteFile(string targetPath)
        {
            if (!File.Exists(targetPath))
                return;

            var backupPath = NextBackupPath();
            File.SetAttributes(targetPath, FileAttributes.Normal);
            File.Move(targetPath, backupPath);
            _changes.Add(new FileChange(targetPath, backupPath));
        }

        public void DeleteDirectory(string targetPath)
        {
            if (!Directory.Exists(targetPath))
                return;

            var backupPath = NextBackupPath();
            Directory.Move(targetPath, backupPath);
            _changes.Add(new FileChange(targetPath, backupPath, IsDirectory: true));
        }

        public void ReplaceFile(string sourcePath, string targetPath, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var targetDirectory = Path.GetDirectoryName(targetPath);
            if (!string.IsNullOrWhiteSpace(targetDirectory))
                Directory.CreateDirectory(targetDirectory);

            var pendingPath = targetPath + ".pending_update";
            try
            {
                File.Copy(sourcePath, pendingPath, overwrite: true);
                cancellationToken.ThrowIfCancellationRequested();

                string? backupPath = null;
                if (File.Exists(targetPath))
                {
                    backupPath = NextBackupPath();
                    File.SetAttributes(targetPath, FileAttributes.Normal);
                    File.Move(targetPath, backupPath);
                }

                // Record the change before publishing the new file so rollback also covers a
                // failure between moving the old target and moving the pending file into place.
                _changes.Add(new FileChange(targetPath, backupPath));
                File.Move(pendingPath, targetPath, overwrite: true);
                RestoreUnixExecutablePermission(targetPath);
            }
            catch
            {
                if (File.Exists(pendingPath))
                    File.Delete(pendingPath);
                throw;
            }
        }

        public void WriteAllText(string targetPath, string content)
        {
            var stagedPath = Path.Combine(_backupRoot, $"staged_{Guid.NewGuid():N}.tmp");
            File.WriteAllText(stagedPath, content);
            ReplaceFile(stagedPath, targetPath, CancellationToken.None);
        }

        public void TrackReplacement(string targetPath, string backupPath)
        {
            _changes.Add(new FileChange(targetPath, backupPath));
        }

        public void Commit()
        {
            _committed = true;
            TryDeleteBackupRoot();
        }

        public void Dispose()
        {
            if (!_committed)
            {
                if (Rollback())
                    TryDeleteBackupRoot();
                return;
            }

            TryDeleteBackupRoot();
        }

        private string NextBackupPath() =>
            Path.Combine(_backupRoot, $"{_nextBackupId++:D8}.bak");

        private bool Rollback()
        {
            var succeeded = true;
            LoggerHelper.Warning($"更新未完成，开始回滚已修改文件：数量={_changes.Count}");
            for (var index = _changes.Count - 1; index >= 0; index--)
            {
                var change = _changes[index];
                try
                {
                    if (change.IsDirectory)
                    {
                        Directory.CreateDirectory(Path.GetDirectoryName(change.TargetPath)!);
                        Directory.Move(change.BackupPath!, change.TargetPath);
                        continue;
                    }
                    if (File.Exists(change.TargetPath))
                    {
                        File.SetAttributes(change.TargetPath, FileAttributes.Normal);
                        File.Delete(change.TargetPath);
                    }

                    if (change.BackupPath != null && File.Exists(change.BackupPath))
                    {
                        var targetDirectory = Path.GetDirectoryName(change.TargetPath);
                        if (!string.IsNullOrWhiteSpace(targetDirectory))
                            Directory.CreateDirectory(targetDirectory);
                        File.Move(change.BackupPath, change.TargetPath, overwrite: true);
                    }
                }
                catch (Exception ex)
                {
                    succeeded = false;
                    LoggerHelper.Error($"回滚更新文件失败：目标={change.TargetPath}，备份={change.BackupPath}，原因={ex.Message}", ex);
                }
            }

            if (!succeeded)
                LoggerHelper.Error($"部分更新文件回滚失败，已保留回滚目录供手动恢复：目录={_backupRoot}");
            return succeeded;
        }

        private void TryDeleteBackupRoot()
        {
            try
            {
                if (Directory.Exists(_backupRoot))
                    Directory.Delete(_backupRoot, recursive: true);
            }
            catch (Exception ex)
            {
                LoggerHelper.Warning($"清理更新回滚目录失败：目录={_backupRoot}，原因={ex.Message}");
            }
        }
    }

    static void DeleteFileWithBackup(string filePath)
    {
        if (IsCurrentProcessExecutable(filePath))
        {
            LoggerHelper.Warning($"已阻止将当前正在运行的主程序文件改名为 backupMFA：文件={filePath}");
            return;
        }

        try
        {
            File.Delete(filePath);
        }
        catch (Exception e)
        {
            LoggerHelper.Error($"删除文件失败，准备尝试备份：文件={filePath}，原因={e.Message}");
            int index = 0;
            string currentDate = DateTime.Now.ToString("yyyyMMddHHmm");
            string backupFilePath = $"{filePath}.{currentDate}.{index}.backupMFA";

            while (File.Exists(backupFilePath))
            {
                index++;
                backupFilePath = $"{filePath}.{currentDate}.{index}.backupMFA";
            }

            try
            {
                File.Move(filePath, backupFilePath);
                LoggerHelper.Info($"文件备份成功：源文件={filePath}，备份文件={backupFilePath}");
            }
            catch (Exception e1)
            {
                // 文件被锁定时，记录错误但不抛出异常，让更新流程继续
                LoggerHelper.Warning($"移动文件到备份位置失败，已跳过该文件：源文件={filePath}，目标文件={backupFilePath}，原因={e1.Message}");
            }
        }
    }

    private static bool ContainsCoreApplicationFiles(string packageRoot)
    {
        if (string.IsNullOrWhiteSpace(packageRoot) || !Directory.Exists(packageRoot))
            return false;

        foreach (var file in Directory.EnumerateFiles(packageRoot, "*", SearchOption.AllDirectories))
        {
            var relativePath = Path.GetRelativePath(packageRoot, file);
            if (IsCoreApplicationFile(relativePath))
                return true;
        }

        return false;
    }

    private static bool IsDataRootRelativePath(string relativePath)
    {
        if (string.IsNullOrWhiteSpace(relativePath))
            return false;

        var normalized = relativePath.Replace('\\', '/').TrimStart('/');
        var fileName = Path.GetFileName(normalized);

        if (normalized.StartsWith("resource/", StringComparison.OrdinalIgnoreCase)
            || normalized.StartsWith("agent/", StringComparison.OrdinalIgnoreCase)
            || normalized.StartsWith("backup/", StringComparison.OrdinalIgnoreCase))
            return true;

        return fileName.Equals("interface.json", StringComparison.OrdinalIgnoreCase)
               || fileName.Equals("interface.jsonc", StringComparison.OrdinalIgnoreCase)
               || fileName.Equals("changes.json", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsCoreApplicationFile(string relativePath)
    {
        if (string.IsNullOrWhiteSpace(relativePath))
            return false;

        var normalized = relativePath.Replace('\\', '/').TrimStart('/');
        var fileName = Path.GetFileName(normalized);

        if (normalized.StartsWith("runtimes/", StringComparison.OrdinalIgnoreCase)
            || normalized.StartsWith("libs/", StringComparison.OrdinalIgnoreCase))
            return true;

        if (fileName.Equals("MFAAvalonia.dll", StringComparison.OrdinalIgnoreCase)
            || fileName.Equals("MFAAvalonia.deps.json", StringComparison.OrdinalIgnoreCase)
            || fileName.Equals("MFAAvalonia.runtimeconfig.json", StringComparison.OrdinalIgnoreCase)
            || IsCurrentProcessExecutableFileName(fileName)
            || fileName.Equals("MFAUpdater", StringComparison.OrdinalIgnoreCase)
            || fileName.Equals("MFAUpdater.exe", StringComparison.OrdinalIgnoreCase))
            return true;

        if (fileName.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
            && fileName.Contains("MFAAvalonia", StringComparison.OrdinalIgnoreCase))
            return true;

        return false;
    }

    private static bool IsCurrentProcessExecutableFileName(string fileName)
    {
        if (string.IsNullOrWhiteSpace(fileName))
            return false;

        try
        {
            var currentProcessPath = Process.GetCurrentProcess().MainModule?.FileName ?? string.Empty;
            if (string.IsNullOrWhiteSpace(currentProcessPath))
                currentProcessPath = Environment.ProcessPath ?? string.Empty;

            if (string.IsNullOrWhiteSpace(currentProcessPath))
                return false;

            return fileName.Equals(Path.GetFileName(currentProcessPath), StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }

    private static bool TryGetSafeUpdateTargetPath(string baseDirectory, string relativePath, out string fullPath)
    {
        fullPath = string.Empty;
        if (string.IsNullOrWhiteSpace(baseDirectory) || string.IsNullOrWhiteSpace(relativePath))
            return false;

        try
        {
            var normalizedBaseDirectory = Path.GetFullPath(baseDirectory)
                .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                + Path.DirectorySeparatorChar;
            fullPath = Path.GetFullPath(Path.Combine(baseDirectory, relativePath));
            return fullPath.StartsWith(normalizedBaseDirectory, StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            fullPath = string.Empty;
            return false;
        }
    }

    private static void TryRenameExecutableToBackup(string executablePath, bool allowCurrentProcessExecutable = false)
    {
        if (string.IsNullOrWhiteSpace(executablePath))
            return;

        if (!allowCurrentProcessExecutable && IsCurrentProcessExecutable(executablePath))
        {
            LoggerHelper.Warning($"已阻止将当前正在运行的主程序文件改名为 backupMFA：文件={executablePath}");
            return;
        }

        try
        {
            var fullExecutablePath = Path.GetFullPath(executablePath);
            if (!File.Exists(fullExecutablePath))
            {
                LoggerHelper.Warning($"准备将旧主程序改名为 backup 时未找到文件：文件={fullExecutablePath}");
                return;
            }

            var backupPath = fullExecutablePath + ".backupMFA";
            if (File.Exists(backupPath))
            {
                try
                {
                    File.SetAttributes(backupPath, FileAttributes.Normal);
                    File.Delete(backupPath);
                }
                catch (Exception ex)
                {
                    LoggerHelper.Warning($"删除已存在的旧主程序 backupMFA 失败：文件={backupPath}，原因={ex.Message}");
                    return;
                }
            }

            File.SetAttributes(fullExecutablePath, FileAttributes.Normal);
            File.Move(fullExecutablePath, backupPath);
            LoggerHelper.Info($"旧主程序已改名为 backupMFA：源文件={fullExecutablePath}，目标文件={backupPath}");
        }
        catch (Exception ex)
        {
            LoggerHelper.Warning($"将旧主程序改名为 backupMFA 失败：文件={executablePath}，原因={ex.Message}");
        }
    }

    private static string GetBackupMfaPath(string filePath)
    {
        int index = 0;
        string currentDate = DateTime.Now.ToString("yyyyMMddHHmm");
        string backupFilePath = $"{filePath}.{currentDate}.{index}.backupMFA";

        while (File.Exists(backupFilePath))
        {
            index++;
            backupFilePath = $"{filePath}.{currentDate}.{index}.backupMFA";
        }

        return backupFilePath;
    }

    private static async Task<(bool replaced, string? backupPath)> TryReplaceRunningExecutableAsync(
        string sourceFile,
        string targetFile,
        CancellationToken cancellationToken)
    {
        var maxRetries = 5;
        string? backupPath = null;
        void RestoreBackupAfterFailure()
        {
            if (backupPath == null || !File.Exists(backupPath) || File.Exists(targetFile))
                return;

            try
            {
                File.Move(backupPath, targetFile);
                backupPath = null;
            }
            catch (Exception ex)
            {
                LoggerHelper.Error($"恢复替换失败的主程序失败：目标={targetFile}，备份={backupPath}，原因={ex.Message}", ex);
            }
        }

        for (var i = 0; i < maxRetries; i++)
        {
            try
            {
                await Task.Run(() =>
                {
                    cancellationToken.ThrowIfCancellationRequested();

                    if (backupPath == null)
                    {
                        backupPath = GetBackupMfaPath(targetFile);
                        File.SetAttributes(targetFile, FileAttributes.Normal);
                        File.Move(targetFile, backupPath);
                        LoggerHelper.Info($"当前运行中的旧主程序已改名为 backupMFA：源文件={targetFile}，备份文件={backupPath}");
                    }

                    File.Copy(sourceFile, targetFile, overwrite: false);
                    File.SetAttributes(targetFile, FileAttributes.Normal);
                    RestoreUnixExecutablePermission(targetFile);
                    LoggerHelper.Info($"新的同名主程序已复制完成：源文件={sourceFile}，目标文件={targetFile}");
                }, cancellationToken);

                return (true, backupPath);
            }
            catch (IOException ex) when (!cancellationToken.IsCancellationRequested)
            {
                LoggerHelper.Warning($"替换当前运行中的同名主程序失败，准备重试：第 {i + 1}/{maxRetries} 次，源文件={sourceFile}，目标文件={targetFile}，原因={ex.Message}");
                try
                {
                    await Task.Delay(1000, cancellationToken);
                }
                catch
                {
                    RestoreBackupAfterFailure();
                    throw;
                }
            }
            catch (UnauthorizedAccessException ex)
            {
                LoggerHelper.Warning($"替换当前运行中的同名主程序被拒绝，准备重试：第 {i + 1}/{maxRetries} 次，源文件={sourceFile}，目标文件={targetFile}，原因={ex.Message}");
                try
                {
                    await Task.Delay(1000, cancellationToken);
                }
                catch
                {
                    RestoreBackupAfterFailure();
                    throw;
                }
            }
            catch
            {
                RestoreBackupAfterFailure();
                throw;
            }
        }

        RestoreBackupAfterFailure();

        return (false, backupPath);
    }

    private static bool HasExecutableFileNameChanged(string currentExecutablePath, string nextExecutablePath)
    {
        if (string.IsNullOrWhiteSpace(currentExecutablePath) || string.IsNullOrWhiteSpace(nextExecutablePath))
            return false;

        var currentFileName = Path.GetFileName(currentExecutablePath);
        var nextFileName = Path.GetFileName(nextExecutablePath);
        return !string.Equals(currentFileName, nextFileName, StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsCurrentProcessExecutable(string filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath))
            return false;

        try
        {
            var currentProcessPath = Process.GetCurrentProcess().MainModule?.FileName ?? string.Empty;
            if (string.IsNullOrWhiteSpace(currentProcessPath))
                currentProcessPath = Environment.ProcessPath ?? string.Empty;

            if (string.IsNullOrWhiteSpace(currentProcessPath))
                return false;

            return string.Equals(
                Path.GetFullPath(filePath),
                Path.GetFullPath(currentProcessPath),
                StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }

    [Obsolete("旧的外部更新器探测逻辑，已废弃；保留仅为兼容仍引用 ApplySecureUpdate 的旧流程。")]
    private static string FindUpdaterExecutablePath(string baseDirectory)
    {
        if (string.IsNullOrWhiteSpace(baseDirectory) || !Directory.Exists(baseDirectory))
            return string.Empty;

        var preferredNames = RuntimeInformation.IsOSPlatform(OSPlatform.Windows)
            ? new[] { "M9A.exe", "MFAUpdater.exe" }
            : new[] { "M9A", "MFAUpdater" };

        foreach (var preferredName in preferredNames)
        {
            var preferredPath = Path.Combine(baseDirectory, preferredName);
            if (File.Exists(preferredPath))
            {
                LoggerHelper.Info($"已按优先名称定位更新器：文件={preferredPath}");
                return preferredPath;
            }
        }

        try
        {
            var currentProcessPath = Process.GetCurrentProcess().MainModule?.FileName ?? string.Empty;
            var executableFiles = RuntimeInformation.IsOSPlatform(OSPlatform.Windows)
                ? Directory.EnumerateFiles(baseDirectory, "*.exe", SearchOption.TopDirectoryOnly)
                : Directory.EnumerateFiles(baseDirectory, "*", SearchOption.TopDirectoryOnly)
                    .Where(file => !Path.HasExtension(file) && IsExecutable(file));

            foreach (var executableFile in executableFiles)
            {
                if (!string.IsNullOrWhiteSpace(currentProcessPath)
                    && string.Equals(
                        Path.GetFullPath(executableFile),
                        Path.GetFullPath(currentProcessPath),
                        StringComparison.OrdinalIgnoreCase))
                    continue;

                try
                {
                    var versionInfo = FileVersionInfo.GetVersionInfo(executableFile);
                    var productName = versionInfo.ProductName ?? string.Empty;
                    var internalName = versionInfo.InternalName ?? string.Empty;
                    var originalFilename = versionInfo.OriginalFilename ?? string.Empty;
                    var fileDescription = versionInfo.FileDescription ?? string.Empty;

                    if (productName.Contains("MFAUpdater", StringComparison.OrdinalIgnoreCase)
                        || internalName.Contains("MFAUpdater", StringComparison.OrdinalIgnoreCase)
                        || originalFilename.Contains("MFAUpdater", StringComparison.OrdinalIgnoreCase)
                        || fileDescription.Contains("MFAUpdater", StringComparison.OrdinalIgnoreCase))
                    {
                        LoggerHelper.Info($"已按文件版本信息定位更新器：文件={executableFile}，OriginalFilename={originalFilename}");
                        return executableFile;
                    }
                }
                catch (Exception ex)
                {
                    LoggerHelper.Warning($"读取候选更新器版本信息失败：文件={executableFile}，原因={ex.Message}");
                }
            }
        }
        catch (Exception ex)
        {
            LoggerHelper.Warning($"扫描更新器失败：目录={baseDirectory}，原因={ex.Message}");
        }

        return string.Empty;
    }

    private static bool TryGetSafeUpdateTargetPath(string relativePath, out string fullPath)
    {
        var baseDirectory = IsDataRootRelativePath(relativePath) ? AppPaths.DataRoot : AppPaths.InstallRoot;
        return TryGetSafeUpdateTargetPath(baseDirectory, relativePath, out fullPath);
    }

    /// <summary>
    /// 跨平台检测目录中是否包含 MFAAvalonia 可执行文件。
    /// 根据当前系统查找 .exe（Windows）或无后缀可执行文件（Linux/macOS），
    /// 通过 --identify 参数询问可执行文件是否为 MFAAvalonia。
    /// </summary>
    private static string FindMFAExecutableByAssemblyName(string directory, string targetIdentity = "MFAAvalonia")
    {
        if (string.IsNullOrEmpty(directory) || !Directory.Exists(directory))
            return string.Empty;

        try
        {
            var exeFiles = RuntimeInformation.IsOSPlatform(OSPlatform.Windows)
                ? Directory.EnumerateFiles(directory, "*.exe", SearchOption.AllDirectories)
                : Directory.EnumerateFiles(directory, "*", SearchOption.AllDirectories)
                    .Where(f => !Path.HasExtension(f) && IsExecutable(f));

            var excludeNames = new[] { "MFAUpdater", "createdump", "MaaPiCli", "CONTACT", "LICENSE" };

            foreach (var exeFile in exeFiles)
            {
                var baseName = Path.GetFileNameWithoutExtension(exeFile);
                if (excludeNames.Any(e => baseName.Equals(e, StringComparison.OrdinalIgnoreCase)))
                    continue;

                try
                {
                    using var process = Process.Start(new ProcessStartInfo
                    {
                        FileName = exeFile,
                        Arguments = "--identify",
                        RedirectStandardOutput = true,
                        UseShellExecute = false,
                        CreateNoWindow = true
                    });

                    if (process == null) continue;
                    var outputTask = process.StandardOutput.ReadToEndAsync();
                    if (!process.WaitForExit(3000))
                    {
                        try { process.Kill(); } catch { }
                        LoggerHelper.Warning($"识别可执行文件超时：模式=--identify，文件={exeFile}，超时毫秒=3000");
                        continue;
                    }
                    outputTask.Wait(1000);
                    var output = outputTask.IsCompleted ? outputTask.Result.Trim() : string.Empty;

                    if (output.Equals(targetIdentity, StringComparison.OrdinalIgnoreCase))
                    {
                        LoggerHelper.Info($"已通过 --identify 识别到 MFAAvalonia 可执行文件：{exeFile}");
                        return exeFile;
                    }
                }
                catch (Exception ex)
                {
                    LoggerHelper.Warning($"识别可执行文件失败：文件={exeFile}，原因={ex.Message}");
                }
            }

            return string.Empty;
        }
        catch (Exception ex)
        {
            LoggerHelper.Error($"扫描 MFAAvalonia 可执行文件失败：根目录={directory}，原因={ex.Message}", ex);
            return string.Empty;
        }
    }

    /// <summary>
    /// 从目录中查找 MFAAvalonia 的可执行文件
    ///通过查找 MFAAvalonia.dll 或 MFAAvalonia.deps.json 来定位，因为这些文件名是固定的
    /// </summary>
    /// <param name="directory">要搜索的目录</param>
    /// <returns>找到的可执行文件路径，如果未找到则返回空字符串</returns>
    private static string FindMFAExecutableInDirectory(string directory)
    {
        if (string.IsNullOrEmpty(directory) || !Directory.Exists(directory))
            return string.Empty;

        try
        {
            // 方法1: 查找 MFAAvalonia.dll 所在目录，然后找同目录下的可执行文件
            var dllFiles = Directory.GetFiles(directory, "MFAAvalonia.dll", SearchOption.AllDirectories);
            if (dllFiles.Length > 0)
            {
                var dllDir = Path.GetDirectoryName(dllFiles[0]);
                if (!string.IsNullOrEmpty(dllDir))
                {
                    var exeFile = FindExecutableInSameDirectory(dllDir);
                    if (!string.IsNullOrEmpty(exeFile))
                    {
                        LoggerHelper.Info($"已通过 MFAAvalonia.dll 定位可执行文件：{exeFile}");
                        return exeFile;
                    }
                }
            }

            // 方法2: 查找 MFAAvalonia.deps.json 所在目录
            var depsFiles = Directory.GetFiles(directory, "MFAAvalonia.deps.json", SearchOption.AllDirectories);
            if (depsFiles.Length > 0)
            {
                var depsDir = Path.GetDirectoryName(depsFiles[0]);
                if (!string.IsNullOrEmpty(depsDir))
                {
                    var exeFile = FindExecutableInSameDirectory(depsDir);
                    if (!string.IsNullOrEmpty(exeFile))
                    {
                        LoggerHelper.Info($"已通过 MFAAvalonia.deps.json 定位可执行文件：{exeFile}");
                        return exeFile;
                    }
                }
            }

            // 方法3: 查找 MFAAvalonia.runtimeconfig.json 所在目录
            var runtimeConfigFiles = Directory.GetFiles(directory, "MFAAvalonia.runtimeconfig.json", SearchOption.AllDirectories);
            if (runtimeConfigFiles.Length > 0)
            {
                var configDir = Path.GetDirectoryName(runtimeConfigFiles[0]);
                if (!string.IsNullOrEmpty(configDir))
                {
                    var exeFile = FindExecutableInSameDirectory(configDir);
                    if (!string.IsNullOrEmpty(exeFile))
                    {
                        LoggerHelper.Info($"已通过 MFAAvalonia.runtimeconfig.json 定位可执行文件：{exeFile}");
                        return exeFile;
                    }
                }
            }

            LoggerHelper.Warning($"未在目录中找到 MFAAvalonia 可执行文件：目录={directory}");
            return string.Empty;
        }
        catch (Exception ex)
        {
            LoggerHelper.Error($"查找 MFAAvalonia 可执行文件失败：目录={directory}，原因={ex.Message}", ex);
            return string.Empty;
        }
    }

    /// <summary>
    /// 在指定目录中查找可执行文件（排除 MFAUpdater）
    /// </summary>
    private static string FindExecutableInSameDirectory(string directory)
    {
        if (string.IsNullOrEmpty(directory) || !Directory.Exists(directory))
            return string.Empty;

        // 获取目录中的所有可执行文件
        IEnumerable<string> exeFiles;
        if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
        {
            exeFiles = Directory.GetFiles(directory, "*.exe", SearchOption.TopDirectoryOnly);
        }
        else
        {
            exeFiles = Directory.GetFiles(directory, "*", SearchOption.TopDirectoryOnly)
                .Where(f => !Path.HasExtension(f) && IsExecutable(f));
        }

        // 排除 MFAUpdater 和其他已知的非主程序可执行文件
        var excludeNames = new[]
        {
            "MFAUpdater",
            "createdump"
        };

        foreach (var exeFile in exeFiles)
        {
            var fileName = Path.GetFileNameWithoutExtension(exeFile);
            if (excludeNames.Any(e => fileName.Equals(e, StringComparison.OrdinalIgnoreCase))) continue;

            // 检查是否有对应的 .dll 文件（.NET 应用的特征）
            var correspondingDll = Path.Combine(directory, fileName + ".dll");
            if (File.Exists(correspondingDll))
            {
                return exeFile;
            }
        }

        // 如果没有找到有对应 DLL 的可执行文件，返回第一个非排除的可执行文件
        foreach (var exeFile in exeFiles)
        {
            var fileName = Path.GetFileNameWithoutExtension(exeFile);
            if (!excludeNames.Any(e => fileName.Equals(e, StringComparison.OrdinalIgnoreCase)))
            {
                return exeFile;
            }
        }

        return string.Empty;
    }

    /// <summary>
    /// 检查文件是否为可执行文件（用于非 Windows 系统）
    /// </summary>
    private static bool IsExecutable(string filePath)
    {
        try
        {
            if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
                return filePath.EndsWith(".exe", StringComparison.OrdinalIgnoreCase);

            // 在 Unix 系统上，检查文件是否有执行权限或是 ELF/Mach-O 格式
            var fileInfo = new FileInfo(filePath);
            if (!fileInfo.Exists || fileInfo.Length < 4)
                return false;

            // 读取文件头来判断是否为可执行文件
            using var stream = File.OpenRead(filePath);
            var header = new byte[4];
            if (stream.Read(header, 0, 4) < 4)
                return false;

            // ELF 格式 (Linux)
            if (header[0] == 0x7F && header[1] == 'E' && header[2] == 'L' && header[3] == 'F')
                return true;

            // Mach-O 格式 (macOS)
            if ((header[0] == 0xCF && header[1] == 0xFA && header[2] == 0xED && header[3] == 0xFE)
                || // 64-bit
                (header[0] == 0xCE && header[1] == 0xFA && header[2] == 0xED && header[3] == 0xFE)
                || // 32-bit
                (header[0] == 0xFE && header[1] == 0xED && header[2] == 0xFA && header[3] == 0xCF)
                || // 64-bit reverse
                (header[0] == 0xFE && header[1] == 0xED && header[2] == 0xFA && header[3] == 0xCE)) // 32-bit reverse
                return true;

            return false;
        }
        catch
        {
            return false;
        }
    }
}
