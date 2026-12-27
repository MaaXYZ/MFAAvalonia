using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Notifications;
using Avalonia.Input;
using Avalonia.Platform;
using Avalonia.Platform.Storage;
using MFAAvalonia;
using System.Collections.Generic;
using Avalonia.Media;
using Avalonia.Threading;
using MFAAvalonia.Configuration;
using MFAAvalonia.Extensions;
using MFAAvalonia.Extensions.MaaFW;
using MFAAvalonia.Helper;
using MFAAvalonia.Helper.ValueType;
using MFAAvalonia.ViewModels.Pages;
using MFAAvalonia.ViewModels.Windows;
using SukiUI.Controls;
using SukiUI.Dialogs;
using SukiUI.MessageBox;
using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace MFAAvalonia.Views.Windows;

public partial class RootView : SukiWindow
{
    private readonly long _windowConstructionMs = StartupDiagnostics.ElapsedMilliseconds;

    // Migration has finished. Overlap read-only JSON validation with shell construction.
    private readonly Task<Dictionary<string, string?>> _instanceScan = Task.Run(MaaProcessorManager.ScanAllInstanceFiles);

    public RootView()
    {
        // 添加初始化标志
        _isInitializing = true;

        // 先从配置中加载窗口大小和位置，在窗口显示前设置
        LoadWindowSizeAndPosition();

        // 初始化组件
        InitializeComponent();

        // 设置事件处理
        PropertyChanged += (_, e) =>
        {
            if (e.Property == WindowStateProperty)
            {
                HandleWindowStateChange();
            }
        };

        _windowPlacementSaveTimer.Tick += (_, _) =>
        {
            _windowPlacementSaveTimer.Stop();
            ExecuteActualSave();
        };

        // 为窗口大小变化添加监听，保存窗口大小
        SizeChanged += SaveWindowSizeOnChange;
        // 为窗口位置变化添加监听，保存窗口位置
        PositionChanged += SaveWindowPositionOnChange;

        // 修改Loaded事件处理
        Loaded += (_, _) =>
        {
            LoggerHelper.Info("界面初始化开始");
            _ = InitializeAfterLoadedAsync();
        };
    }


    private bool _isInitializing = true;
    private int _loadedInitializationStarted;
    private bool _exitConfirmed;
    private bool _exitConfirmationInProgress;
    private int _beforeClosed;
    private CancellationTokenSource? _attentionAnimationCancellation;
    private int _resourcePackageDropInProgress;
    // 缓存最后一个有效的窗口位置和大小
    private PixelPoint? _lastValidPosition;
    private double _lastValidWidth;
    private double _lastValidHeight;
    private bool _lastWindowMaximized;
    private bool _startupFrameChecked;
    private bool _windowPlacementCapturePending;
    private bool _windowPlacementSavedOnClose;

    private readonly DispatcherTimer _windowPlacementSaveTimer = new() { Interval = TimeSpan.FromMilliseconds(500) };

    private void HandleWindowStateChange()
    {
        if (ConfigurationManager.Current.GetValue(ConfigurationKeys.ShouldMinimizeToTray, false))
        {
            Instances.RootViewModel.IsWindowVisible = WindowState != WindowState.Minimized;
        }

        SaveWindowSizeAndPosition();
    }

    private void OnResourcePackageDragOver(object? sender, DragEventArgs e)
    {
        var files = e.DataTransfer.TryGetFiles()?.ToList();
        var packagePath = files is { Count: 1 } ? files[0].TryGetLocalPath() : null;
        e.DragEffects = !Instances.RootViewModel.IsRunning
                        && !Instances.RootViewModel.IsUpdating
                        && packagePath != null
                        && VersionChecker.IsSupportedLocalResourcePackage(packagePath)
            ? DragDropEffects.Copy
            : DragDropEffects.None;
        e.Handled = true;
    }

    private async void OnResourcePackageDrop(object? sender, DragEventArgs e)
    {
        e.Handled = true;
        var files = e.DataTransfer.TryGetFiles()?.ToList();
        var packagePath = files is { Count: 1 } ? files[0].TryGetLocalPath() : null;
        if (packagePath == null || !VersionChecker.IsSupportedLocalResourcePackage(packagePath))
            return;

        if (IsResourcePackageDropBlocked(showMessage: true))
            return;

        if (Interlocked.Exchange(ref _resourcePackageDropInProgress, 1) != 0)
            return;

        try
        {
            var inspection = await VersionChecker.InspectLocalResourcePackageAsync(packagePath);
            if (!inspection.HasInterface)
                return;

            if (IsResourcePackageDropBlocked(showMessage: true))
                return;

            if (!inspection.IsValid)
            {
                ToastHelper.Warn(LangKeys.Warning.ToLocalization(), inspection.ErrorMessage, -1);
                return;
            }

            var result = await SukiMessageBox.ShowDialog(new SukiMessageBoxHost
            {
                Content = LangKeys.DroppedResourceUpdateConfirm.ToLocalizationFormatted(
                    false,
                    inspection.ResourceName,
                    inspection.CurrentVersion,
                    inspection.PackageVersion),
                ActionButtonsPreset = SukiMessageBoxButtons.YesNo,
                IconPreset = SukiMessageBoxIcons.Information
            }, new SukiMessageBoxOptions
            {
                Title = LangKeys.UpdateResource.ToLocalization()
            });

            if (result.Equals(SukiMessageBoxResult.Yes))
            {
                if (IsResourcePackageDropBlocked(showMessage: true))
                    return;

                VersionChecker.UpdateResourceFromLocalPackageAsync(packagePath, inspection.CurrentVersion);
            }
        }
        catch (Exception ex)
        {
            LoggerHelper.Error($"处理拖拽资源包失败：文件={packagePath}，原因={ex.Message}", ex);
            ToastHelper.Warn(LangKeys.Warning.ToLocalization(),
                LangKeys.DroppedResourcePackageInvalid.ToLocalization(), -1);
        }
        finally
        {
            Interlocked.Exchange(ref _resourcePackageDropInProgress, 0);
        }
    }

    private static bool IsResourcePackageDropBlocked(bool showMessage)
    {
        if (Instances.RootViewModel.IsRunning)
        {
            if (showMessage)
            {
                ToastHelper.Warn(LangKeys.Warning.ToLocalization(),
                    LangKeys.StopTaskBeforeUpdateResource.ToLocalization());
            }

            return true;
        }

        if (!Instances.RootViewModel.IsUpdating)
            return false;

        if (showMessage)
        {
            ToastHelper.Warn(LangKeys.Warning.ToLocalization(),
                LangKeys.CurrentOtherUpdatingTask.ToLocalization());
        }

        return true;
    }

    public void ShowWindow()
    {
        Show();
        WindowState = WindowState.Normal;
        Activate();
    }

    private bool _homeReady;

    private void RegisterLaunchCommands()
    {
        AppRuntime.RegisterLaunchCommandHandler(command =>
        {
            var completion = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            DispatcherHelper.PostOnMainThread(() =>
            {
                try
                {
                    HandleForwardedLaunchCommand(command);
                    completion.TrySetResult(true);
                }
                catch (Exception e)
                {
                    LoggerHelper.Error($"处理转发启动命令失败：{e.Message}", e);
                    completion.TrySetResult(false);
                }
            });
            return completion.Task;
        });
    }

    private async Task<bool> YieldStartupFrameAsync()
    {
        // Post below render/input so the next phase never runs inside the animation callback.
        // A tray/minimized window may receive no callbacks at all.
        if (IsVisible && WindowState != WindowState.Minimized)
        {
            var frame = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            RequestAnimationFrame(_ => frame.TrySetResult());
            await Task.WhenAny(frame.Task, Task.Delay(200));
        }
        await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
        return Volatile.Read(ref _beforeClosed) == 0;
    }

    private void ShowCurrentInstance(Dictionary<string, string?> scannedNames)
    {
        MaaProcessorManager.Instance.LoadConfiguredInstances(scannedNames);
        Instances.RootViewModel.AttachCurrentInstance();
        ShellContent.ShowHome();
        _ = Instances.SettingsViewModel; // Register shortcuts without constructing the settings page.
        TrayIconManager.InitializeTrayIcon(Application.Current!, this, Instances.RootViewModel);
        DragDrop.SetAllowDrop(this, true);
        AddHandler(DragDrop.DragOverEvent, OnResourcePackageDragOver);
        AddHandler(DragDrop.DropEvent, OnResourcePackageDrop);
        _homeReady = true;
    }

    private async Task InitializeAfterLoadedAsync()
    {
        if (Interlocked.Exchange(ref _loadedInitializationStarted, 1) != 0)
            return;

        // Loaded is also a readiness signal if the platform did not raise Opened.
        StartupDiagnostics.WindowOpened();
        _isInitializing = false;
        SaveWindowSizeAndPosition();

        try
        {
            if (!await YieldStartupFrameAsync()) return;
            var scannedNames = await _instanceScan;
            if (Volatile.Read(ref _beforeClosed) != 0) return;
            ShowCurrentInstance(scannedNames);
            LoggerHelper.Info($"[Startup] Home mounted: {StartupDiagnostics.ElapsedMilliseconds} ms");
            if (!await YieldStartupFrameAsync()) return;
            LoggerHelper.Info($"[Startup] Activating options and preview: {StartupDiagnostics.ElapsedMilliseconds} ms");
            Instances.GuiSettingsUserControlModel.EnableWallpaper();
            Instances.RootViewModel.PreviewReady = true;
        }
        catch (Exception ex)
        {
            App.ShowStartupErrorAndExit(ex, "Desktop startup");
            return;
        }

        var autoRun = AppRuntime.IsAutoStart;
        try
        {
            if (AppRuntime.IsNewInstance)
            {
                var settings = GlobalConfiguration.ReadSnapshot();
                var allowStartup = !Convert.ToBoolean(settings[ConfigurationKeys.NoAutoStart]);
                var globalStart = allowStartup && settings[ConfigurationKeys.GlobalStartEnabled] == bool.TrueString;
                autoRun = autoRun || globalStart || (allowStartup && ConfigurationManager.CurrentInstance
                    .GetValue(ConfigurationKeys.BeforeTask, "None").Contains("Startup", StringComparison.OrdinalIgnoreCase));
                if (!AppRuntime.IsAutoStart && !globalStart && Instances.InstanceTabBarViewModel.ActiveTab?.TaskQueueViewModel is { } vm
                    && !vm.Processor.IsV3)
                    ShowInitialOptions(vm);
            }
        }
        catch (Exception ex)
        {
            LoggerHelper.Error($"Initial task options failed: {ex.Message}", ex);
        }

        if (!await YieldStartupFrameAsync()) return;
        LoggerHelper.Info($"[Startup] Starting background work: {StartupDiagnostics.ElapsedMilliseconds} ms");
        // Keep accepting commands in the pipe queue until the first task view is ready.
        RegisterLaunchCommands();
        Instances.InstanceTabBarViewModel.CanPreparePages = true;
        App.StartMemoryMonitor();
        _ = MaaProcessorManager.Instance.StartLazyLoadingAsync();
        try { TelemetryService.InitializeFromInterface(); }
        catch (Exception ex) { LoggerHelper.Warning($"Telemetry initialization failed: {ex.Message}"); }
        try
        {
            if (AppRuntime.IsNewInstance)
            {
                _ = Task.Run(CleanupExpiredBackups);
                await VersionChecker.CheckOnStartupAsync(autoRun);
            }
        }
        catch (Exception ex)
        {
            LoggerHelper.Error($"启动更新检测失败：{ex.Message}", ex);
        }

        if (_beforeClosed == 0 && !VersionChecker.IsRestartPending)
        {
            LoadUI();
        }
    }

#pragma warning disable CS4014 // 由于此调用不会等待，因此在此调用完成之前将会继续执行当前方法。请考虑将 "await" 运算符应用于调用结果。
    protected override void OnClosing(WindowClosingEventArgs e)
    {
        if (Instances.RootViewModel.IsRunning && !_exitConfirmed)
        {
            e.Cancel = true;
            if (!_exitConfirmationInProgress)
                _ = ConfirmExitAndShutdownAsync();
            return;
        }

        Instances.EnsureShutdownWatchdogStarted();
        base.OnClosing(e);
        if (!e.Cancel)
            SaveWindowPlacementOnClose();
    }

    private async Task ConfirmExitAndShutdownAsync()
    {
        _exitConfirmationInProgress = true;
        try
        {
            if (!await ConfirmExit()) return;
            ShutdownAfterConfirmedExit();
        }
        finally
        {
            _exitConfirmationInProgress = false;
        }
    }

    public void ShutdownAfterConfirmedExit()
    {
        _exitConfirmed = true;
        Instances.ShutdownApplication();
    }

    protected override void OnClosed(EventArgs e)
    {
        BeforeClosed();
        base.OnClosed(e);
    }

    public void BeforeClosed(bool noLog, bool stopTask, bool forceStop = false)
    {
        if (Interlocked.Exchange(ref _beforeClosed, 1) != 0) return;

        // 强制退出可能是 UI 线程无响应后的回退路径。
        if (!forceStop || Dispatcher.UIThread.CheckAccess())
            SaveWindowPlacementOnClose();

        if (!GlobalHotkeyService.IsStopped)
        {
            if (Instances.RootViewModel.IsRunning)
            {
                if (stopTask)
                {
                    foreach (var processor in MaaProcessor.Processors)
                    {
                        processor.Stop(MFATask.MFATaskStatus.STOPPED);
                    }
                }
                else
                    DispatcherHelper.PostOnMainThread(() => Instances.RootViewModel.IsRunning = false);
            }
            // Save current instance tasks
            // 注意：必须用 .ToList() 物化最终结果，否则存入 Config 字典的是懒惰 IEnumerable，
            // 后续 GetValue<List<T>> 无法通过类型转换读取，会返回空列表
            var currentVM = _homeReady ? Instances.InstanceTabBarViewModel.ActiveTab?.TaskQueueViewModel : null;
            if (currentVM != null)
            {
                currentVM.PersistConfigurationState();
            }

            foreach (var processor in MaaProcessor.Processors.ToList())
            {
                processor.Dispose();
            }
            if (!noLog)
                LoggerHelper.Info("应用已关闭");
            TrayIconManager.DisposeTrayIcon(Application.Current);
            // Instances.TaskQueueViewModel.Processor.SetTasker(); // SetTasker on disposed/stopping processor? Maybe not needed or should be loop?
            // Assuming this was to clean up or reset. Dispose should be enough.
            foreach (var processor in MaaProcessor.Processors) processor.SetTasker();

            CustomClassLoader.Dispose();

            if (!noLog)
                LoggerHelper.DisposeLogger();
            GlobalHotkeyService.Shutdown();
            AppRuntime.ReleaseMutex();
        }
    }

    public void BeforeClosed()
    {
        BeforeClosed(false, true);
    }

    public async Task<bool> ConfirmExit()
    {
        if (!Instances.RootViewModel.IsRunning)
            return true;

        // SukiMessageBox uses the desktop main window as its owner. A tray exit can
        // arrive while that window is hidden, which Avalonia rejects as a dialog owner.
        if (!IsVisible)
        {
            Show();
            Instances.RootViewModel.IsWindowVisible = true;
        }
        if (WindowState == WindowState.Minimized)
            WindowState = WindowState.Normal;
        Activate();

        var result = await SukiMessageBox.ShowDialog(new SukiMessageBoxHost
        {
            Content = LangKeys.ConfirmExitText.ToLocalization(),
            ActionButtonsPreset = SukiMessageBoxButtons.YesNo,
            IconPreset = SukiMessageBoxIcons.Warning,
        }, new SukiMessageBoxOptions()
        {
            Title = LangKeys.ConfirmExitTitle.ToLocalization(),
        });

        if (result is SukiMessageBoxResult.Yes)
            return true;
        return false;
    }


#pragma warning  disable CS4014 // 由于此调用不会等待，因此在此调用完成之前将会继续执行当前方法。请考虑将 "await" 运算符应用于调用结果。
    private static void ShowInitialOptions(TaskQueueViewModel vm)
    {
        if (vm != Instances.InstanceTabBarViewModel.ActiveTab?.TaskQueueViewModel || vm.IsRunning
            || vm.TaskItemViewModels.Any(task => task.EnableSetting)) return;

        var first = vm.TaskItemViewModels.FirstOrDefault(task =>
            (task.IsResourceOptionItem && task.ResourceItem?.SelectOptions is { Count: > 0 })
            || task.InterfaceItem?.Advanced is { Count: > 0 }
            || task.InterfaceItem?.Option is { Count: > 0 }
            || !string.IsNullOrWhiteSpace(task.InterfaceItem?.Description)
            || task.InterfaceItem?.Document != null
            || task.InterfaceItem?.Repeatable == true);
        if (first != null) first.EnableSetting = true;
    }

    private static void CleanupExpiredBackups()
    {
        try
        {
            App.CleanupExecutableBackups();
            foreach (var rfile in Directory.EnumerateFiles(AppPaths.DataRoot, "*.backupMFA", SearchOption.AllDirectories))
            {
                try
                {
                    var lastWriteTime = File.GetLastWriteTimeUtc(rfile);
                    if (lastWriteTime > DateTime.UtcNow.AddDays(-7))
                    {
                        LoggerHelper.Info("保留最近的备份文件：" + rfile);
                        continue;
                    }
                    File.SetAttributes(rfile, FileAttributes.Normal);
                    LoggerHelper.Info("正在删除文件：" + rfile);
                    File.Delete(rfile);
                }
                catch (Exception ex)
                {
                    LoggerHelper.Error($"文件删除失败：{rfile}", ex);
                }
            }
        }
        catch (Exception ex)
        {
            LoggerHelper.Warning($"Backup cleanup skipped: {ex.Message}");
        }
    }

    public void LoadUI()
    {
        if (AppRuntime.IsNewInstance)
        {
            var vm = Instances.InstanceTabBarViewModel.ActiveTab?.TaskQueueViewModel;
            if (vm == null) return;

            if (AppRuntime.IsAutoStart)
            {
                StartCommandLineAutoRun(vm, AppRuntime.QuitAfterRun, AppRuntime.ForceStart);
                return;
            }

            // 全局启动设置：启动所有模拟器并执行所有实例任务
            var globalStartEnabled = GlobalConfiguration.GetValue(ConfigurationKeys.GlobalStartEnabled, bool.FalseString) == bool.TrueString;
            if (globalStartEnabled && !Convert.ToBoolean(GlobalConfiguration.GetValue(ConfigurationKeys.NoAutoStart, bool.FalseString)))
            {
                DispatcherHelper.RunOnMainThread((Action)(async () =>
                {
                    await Task.Delay(500);
                    await StartAllGlobalEmulatorsAndTasks();
                }));
                return;
            }

            if (!vm.Processor.IsV3)
            {
                DispatcherHelper.PostOnMainThread(async () =>
                {
                    if ((MaaProcessor.Interface?.Controller?.Count ?? 0) == 1 || !ConfigurationManager.CurrentInstance.ContainsKey(ConfigurationKeys.CurrentController))
                        vm.CurrentController = vm.SelectedController?.ControllerType ?? vm.CurrentController;
                    var beforeTask = ConfigurationManager.CurrentInstance.GetValue(ConfigurationKeys.BeforeTask, "None");
                    var startupScriptOnly = beforeTask.Equals("StartupScriptOnly", StringComparison.OrdinalIgnoreCase);
                    var delayFingerprintMatching = beforeTask.Contains("StartupSoftware", StringComparison.OrdinalIgnoreCase);
                    if (!Convert.ToBoolean(GlobalConfiguration.GetValue(ConfigurationKeys.NoAutoStart, bool.FalseString))
                        && (beforeTask.Contains("Startup", StringComparison.OrdinalIgnoreCase) || startupScriptOnly))
                    {
                        // 只有当不是 StartupScriptOnly 时才启动游戏
                        if (!startupScriptOnly)
                        {
                            vm.Processor.TaskQueue.Enqueue(new MFATask
                            {
                                Name = "启动前",
                                Type = MFATask.MFATaskType.MFA,
                                Action = async () => await vm.Processor.WaitSoftware(),
                                OwnerViewModel = vm,
                            });
                        }
                        // StartupScriptOnly 或 StartupSoftwareAndScript 时启动脚本 (onlyStart = false)
                        // StartupSoftware 时只启动游戏不启动脚本 (onlyStart = true)
                        var controllerType = vm.CurrentController;
                        if (controllerType == MaaControllerTypes.PlayCover)
                        {
                            vm.TryReadPlayCoverConfig();
                        }
                        else if (ConfigurationManager.CurrentInstance.GetValue(ConfigurationKeys.RememberAdb, true) && !delayFingerprintMatching)
                        {
                            await Task.Run(() => vm.TryReadAdbDeviceFromConfig(false, false));
                        }
                        var onlyStart = beforeTask.Equals("StartupSoftware", StringComparison.OrdinalIgnoreCase);
                        vm.Processor.Start(onlyStart, checkUpdate: false);
                    }
                    else if (vm.CurrentController is not (MaaControllerTypes.Custom or MaaControllerTypes.None)
                             && vm.SelectedController?.DeferredBinding != true)
                    {
                        var controllerType = vm.CurrentController;
                        var controllerKey = controllerType switch
                        {
                            MaaControllerTypes.Adb => "Emulator",
                            MaaControllerTypes.Win32 => "Window",
                            MaaControllerTypes.MacOS => "Window",
                            MaaControllerTypes.PlayCover => "TabPlayCover",
                            _ => "Window"
                        };

                        vm.AddLogByKey("ConnectingTo", (IBrush?)null, true, true, controllerKey);

                        if (controllerType == MaaControllerTypes.PlayCover)
                        {
                            vm.TryReadPlayCoverConfig();
                        }
                        else
                        {
                            vm.TryReadAdbDeviceFromConfig();
                        }

                        vm.Processor.TaskQueue.Enqueue(new MFATask
                        {
                            Name = "连接检测",
                            Type = MFATask.MFATaskType.MFA,
                            Action = async () => await vm.Processor.TestConnecting(),
                            OwnerViewModel = vm,
                        });
                        vm.Processor.Start(true, checkUpdate: false);
                    }

                    GlobalConfiguration.SetValue(ConfigurationKeys.NoAutoStart, bool.FalseString);

                    if (!string.IsNullOrWhiteSpace(MaaProcessor.Interface?.Message))
                    {
                        ToastHelper.Info(MaaProcessor.Interface.Message);
                    }

                    await AnnouncementViewModel.SetWelcomeAnnouncementsAsync(
                        MaaProcessor.Interface?.Welcome,
                        AppPaths.DataRoot);
                }, DispatcherPriority.Background);


                TaskManager.RunTaskAsync(async () =>
                {
                    await Task.Delay(1000);
                    DispatcherHelper.RunOnMainThread(() =>
                    {
                        VersionChecker.CheckMinVersion();
                        if (ConfigurationManager.Current.GetValue(ConfigurationKeys.AutoMinimize, false))
                        {
                            WindowState = WindowState.Minimized;
                        }
                        if (ConfigurationManager.Current.GetValue(ConfigurationKeys.AutoHide, false))
                        {
                            Hide();
                        }
                    });

                    await Task.Delay(300);
                    await AnnouncementViewModel.CheckAnnouncement();
                }, name: "公告和最新版本检测");
            }
            else
            {
                DispatcherHelper.RunOnMainThread(async () =>
                {
                    await Task.Delay(1000);
                    Instances.DialogManager.CreateDialog().OfType(NotificationType.Error).WithContent(LangKeys.UiDoesNotSupportCurrentResource.ToLocalization())
                        .WithActionButton(LangKeys.Ok.ToLocalization(), _ => { Instances.ShutdownApplication(); }, true).TryShow();
                });
            }
        }
        else
        {
            DispatcherHelper.RunOnMainThread(async () =>
            {
                await Task.Delay(1000);
                Instances.DialogManager.CreateDialog().OfType(NotificationType.Warning).WithContent(LangKeys.MultiInstanceUnderSamePath.ToLocalization())
                    .WithActionButton(LangKeys.Ok.ToLocalization(), dialog => { Instances.ShutdownApplication(); }, true).TryShow();
            });
        }
    }


    public void ClearTasks(Action? action = null)
    {
        DispatcherHelper.RunOnMainThread(() =>
        {
            var vm = Instances.InstanceTabBarViewModel.ActiveTab?.TaskQueueViewModel;
            if (vm != null)
            {
                vm.TaskItemViewModels = new();
            }
            action?.Invoke();
        });
    }

    /// <summary>
    /// 加载窗口大小和位置
    /// </summary>
    private void LoadWindowSizeAndPosition()
    {
        WindowStartupLocation = WindowStartupLocation.CenterScreen;

        try
        {
            var config = ConfigurationManager.Current;
            var widthStr = config.GetValue(ConfigurationKeys.MainWindowWidth, "");
            var heightStr = config.GetValue(ConfigurationKeys.MainWindowHeight, "");
            if (double.TryParse(widthStr, out var width) && IsValidWindowDimension(width) &&
                double.TryParse(heightStr, out var height) && IsValidWindowDimension(height))
            {
                _lastValidWidth = Width = width;
                _lastValidHeight = Height = height;
            }

            var positionX = config.GetValue(ConfigurationKeys.MainWindowPositionX, "");
            var positionY = config.GetValue(ConfigurationKeys.MainWindowPositionY, "");
            var screens = Screens;
            var savedPosition = int.TryParse(positionX, out var x) && int.TryParse(positionY, out var y)
                ? new PixelPoint(x, y)
                : (PixelPoint?)null;
            var savedScreen = savedPosition is { } point ? FindPlacementScreen(point, Width) : null;
            var startupScreen = savedScreen ?? screens?.ScreenFromPoint(Position) ?? screens?.Primary;

            if (startupScreen is not null)
            {
                var position = savedScreen is null ? null : savedPosition;
                FitWindowToWorkingArea(startupScreen, position);
                if (position.HasValue)
                    WindowStartupLocation = WindowStartupLocation.Manual;
            }

            if (savedPosition is { } invalidPosition && savedScreen is null)
                LoggerHelper.Info($"保存的窗口位置 {invalidPosition} 不在有效屏幕范围内，使用默认居中位置");

            if (bool.TryParse(config.GetValue(ConfigurationKeys.MainWindowMaximized, "false"), out var maximized)
                && maximized)
            {
                _lastWindowMaximized = true;
                WindowState = WindowState.Maximized;
            }
        }
        catch (Exception ex)
        {
            LoggerHelper.Error($"加载窗口大小和位置失败：{ex.Message}");
        }
    }

    protected override void OnOpened(EventArgs e)
    {
        // IsVisible can open the window while CreateView is still assigning DataContext.
        StartupDiagnostics.WindowOpened();
        if (!_startupFrameChecked)
        {
            _startupFrameChecked = true;
            var openedMs = StartupDiagnostics.ElapsedMilliseconds;
            RequestAnimationFrame(_ =>
            {
                var frameMs = StartupDiagnostics.ElapsedMilliseconds;
                Dispatcher.UIThread.Post(() => LoggerHelper.Info(
                    $"[Startup] Main entry to window construction: {_windowConstructionMs} ms, opened: {openedMs} ms, first animation callback: {frameMs} ms"),
                    DispatcherPriority.Background);
            });
            // Avalonia 在首次显示时填充 FrameSize。用最终窗框复核启动边界。
            if (WindowState == WindowState.Normal && FrameSize.HasValue && Screens is { } screens)
            {
                var screen = screens.ScreenFromWindow(this) ?? screens.ScreenFromPoint(Position);
                if (screen is not null)
                    FitWindowToWorkingArea(screen, Position);
            }
        }

        base.OnOpened(e);
    }

    private void FitWindowToWorkingArea(Screen screen, PixelPoint? position)
    {
        var area = screen.WorkingArea;
        var scaling = screen.Scaling;
        var client = ClientSize;
        var frame = FrameSize ?? client;
        var extraWidth = Math.Max(0, frame.Width - client.Width);
        var extraHeight = Math.Max(0, frame.Height - client.Height);
        if (IsValidWindowDimension(Width))
            _lastValidWidth = Width = Math.Min(Width, Math.Max(1, area.Width / scaling - extraWidth));
        if (IsValidWindowDimension(Height))
            _lastValidHeight = Height = Math.Min(Height, Math.Max(1, area.Height / scaling - extraHeight));

        if (position is not { } point)
            return;

        var frameWidth = ((double.IsFinite(Width) ? Width : client.Width) + extraWidth) * scaling;
        var frameHeight = ((double.IsFinite(Height) ? Height : client.Height) + extraHeight) * scaling;
        var restoredPosition = new PixelPoint(
            Math.Clamp(point.X, area.X, area.Right - (int)Math.Ceiling(Math.Clamp(frameWidth, 0, area.Width))),
            Math.Clamp(point.Y, area.Y, area.Bottom - (int)Math.Ceiling(Math.Clamp(frameHeight, 0, area.Height))));
        if (Position != restoredPosition)
            Position = restoredPosition;
        _lastValidPosition = restoredPosition;
    }

    private static bool IsValidWindowDimension(double value) => double.IsFinite(value) && value > 100;

    private Screen? FindPlacementScreen(PixelPoint position, double width)
    {
        // Windows NT 沿用的最小化窗口停放坐标，属于历史实现细节。
        // https://devblogs.microsoft.com/oldnewthing/20041028-00/?p=37453/
        // 仅排除这对已知坐标，其他负坐标可能属于副屏。
        if (OperatingSystem.IsWindows() && position == new PixelPoint(-32000, -32000))
            return null;

        var screens = Screens?.All;
        var screenAtPosition = screens?.FirstOrDefault(screen => screen.WorkingArea.ContainsExclusive(position));
        if (screenAtPosition is not null || !IsValidWindowDimension(width))
            return screenAtPosition;

        // 窗口左上角可能在屏幕外，保留标题栏仍有一部分可见的摆放方式。
        const int visiblePixels = 50;
        return screens?.FirstOrDefault(screen =>
        {
            var area = screen.WorkingArea;
            return position.Y > area.Y - visiblePixels && position.Y < area.Bottom &&
                   position.X <= area.Right - visiblePixels &&
                   position.X + width * screen.Scaling >= area.X + visiblePixels;
        });
    }

    private void SaveWindowSizeOnChange(object? sender, SizeChangedEventArgs e) => SaveWindowSizeAndPosition();

    private void SaveWindowPositionOnChange(object? sender, PixelPointEventArgs e) => SaveWindowSizeAndPosition();

    public void SaveWindowSizeAndPosition()
    {
        if (_isInitializing || _windowPlacementCapturePending || _windowPlacementSavedOnClose)
            return;

        // Win32 的移动通知可能先于窗口状态通知。两者处理完成后再读取几何信息。
        _windowPlacementCapturePending = true;
        Dispatcher.UIThread.Post(() =>
        {
            _windowPlacementCapturePending = false;
            if (_windowPlacementSavedOnClose)
                return;

            UpdateCachedWindowState();
            _windowPlacementSaveTimer.Stop();
            _windowPlacementSaveTimer.Start();
        }, DispatcherPriority.Background);
    }

    private void UpdateCachedWindowState()
    {
        if (PlatformImpl is null)
            return;

        if (WindowState == WindowState.Maximized)
        {
            _lastWindowMaximized = true;
            return;
        }

        if (WindowState != WindowState.Normal || !IsVisible)
            return;

        _lastWindowMaximized = false;
        try
        {
            var position = Position;
            if (FindPlacementScreen(position, Width) is null)
                return;

            _lastValidPosition = position;
            if (IsValidWindowDimension(Width) && IsValidWindowDimension(Height))
            {
                _lastValidWidth = Width;
                _lastValidHeight = Height;
            }
        }
        catch (Exception ex)
        {
            LoggerHelper.Error($"更新缓存窗口状态失败：{ex.Message}");
        }
    }

    private void ExecuteActualSave()
    {
        try
        {
            var values = new Dictionary<string, object>
            {
                [ConfigurationKeys.MainWindowMaximized] = _lastWindowMaximized ? "true" : "false"
            };
            if (IsValidWindowDimension(_lastValidWidth) && IsValidWindowDimension(_lastValidHeight))
            {
                values[ConfigurationKeys.MainWindowWidth] = _lastValidWidth.ToString();
                values[ConfigurationKeys.MainWindowHeight] = _lastValidHeight.ToString();
            }

            if (_lastValidPosition is { } position)
            {
                values[ConfigurationKeys.MainWindowPositionX] = position.X.ToString();
                values[ConfigurationKeys.MainWindowPositionY] = position.Y.ToString();
            }

            ConfigurationManager.Current.SetValues(values);
        }
        catch (Exception ex)
        {
            LoggerHelper.Error($"保存窗口大小和位置失败：{ex.Message}");
        }
    }

    private void SaveWindowPlacementOnClose()
    {
        if (_windowPlacementSavedOnClose)
            return;

        DispatcherHelper.RunOnMainThread(() =>
        {
            if (_windowPlacementSavedOnClose)
                return;

            _windowPlacementSavedOnClose = true;
            _windowPlacementSaveTimer.Stop();
            UpdateCachedWindowState();
            ExecuteActualSave();
        });
    }

    private void ResourceInfo_OnPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        Instances.RootViewModel.TempResourceUpdateAction?.Invoke();
    }

    private async Task StartAllGlobalEmulatorsAndTasks()
    {
        await GlobalStartManager.StartAllAndRunTasks();
    }

    private void HandleForwardedLaunchCommand(AppRuntime.LaunchCommand command)
    {
        var wasActive = IsActive && IsVisible && WindowState != WindowState.Minimized;

        if (WindowState == WindowState.Minimized)
        {
            WindowState = PreviousVisibleWindowState == WindowState.Minimized
                ? WindowState.Normal
                : PreviousVisibleWindowState;
        }

        Show();
        if (wasActive)
        {
            _ = PlayAlreadyActiveAttentionAnimationAsync();
        }
        else
        {
            _ = BringToForegroundAsync();
        }

        if (string.IsNullOrWhiteSpace(command.InstanceSelector) && !command.AutoStart)
            return;

        var manager = MaaProcessorManager.Instance;
        var targetId = string.IsNullOrWhiteSpace(command.InstanceSelector)
            ? manager.Current.InstanceId
            : manager.ResolveInstanceId(command.InstanceSelector);

        if (targetId == null)
        {
            LoggerHelper.Warning($"转发启动命令未找到实例：{command.InstanceSelector}");
            return;
        }

        manager.EnsureInstanceLoaded(targetId);
        Instances.InstanceTabBarViewModel.ReloadTabs();
        Instances.InstanceTabBarViewModel.SwitchToInstanceById(targetId);

        if (!command.AutoStart) return;

        var viewModel = manager.GetViewModel(targetId);
        if (viewModel != null)
            StartCommandLineAutoRun(viewModel, command.QuitAfterRun, command.ForceStart);
    }

    private async Task BringToForegroundAsync()
    {
        var wasTopmost = Topmost;
        try
        {
            if (!wasTopmost)
                Topmost = true;
            Activate();
            await Task.Delay(120);
        }
        finally
        {
            if (!wasTopmost)
                Topmost = false;
        }
    }

    private async Task PlayAlreadyActiveAttentionAnimationAsync()
    {
        _attentionAnimationCancellation?.Cancel();
        var cancellation = new CancellationTokenSource();
        _attentionAnimationCancellation = cancellation;

        try
        {
            if (WindowState == WindowState.Normal)
            {
                var originalPosition = Position;
                int[] offsets = [8, -8, 6, -6, 3, -3, 0];
                try
                {
                    foreach (var offset in offsets)
                    {
                        cancellation.Token.ThrowIfCancellationRequested();
                        Position = new PixelPoint(originalPosition.X + offset, originalPosition.Y);
                        await Task.Delay(35, cancellation.Token);
                    }
                }
                finally
                {
                    if (WindowState == WindowState.Normal)
                        Position = originalPosition;
                }
            }
            else
            {
                var originalOpacity = Opacity;
                try
                {
                    foreach (var opacity in new[] { 0.92, 1.0, 0.92, 1.0 })
                    {
                        cancellation.Token.ThrowIfCancellationRequested();
                        Opacity = opacity;
                        await Task.Delay(55, cancellation.Token);
                    }
                }
                finally
                {
                    Opacity = originalOpacity;
                }
            }
        }
        catch (OperationCanceledException)
        {
        }
        finally
        {
            if (ReferenceEquals(_attentionAnimationCancellation, cancellation))
                _attentionAnimationCancellation = null;
            cancellation.Dispose();
        }
    }

    private static void StartCommandLineAutoRun(
        TaskQueueViewModel viewModel,
        bool quitAfterRun,
        bool forceStart = false)
    {
        if (viewModel.IsRunning)
        {
            if (!forceStart)
            {
                LoggerHelper.Info($"命令行自动启动已跳过：实例 {viewModel.Processor.InstanceId} 正在运行");
                return;
            }

            LoggerHelper.Info($"命令行强制启动：正在停止实例 {viewModel.Processor.InstanceId} 的现有任务");
            viewModel.StopTask(() => DispatcherHelper.PostOnMainThread(async () =>
            {
                await Task.Delay(100);
                StartCommandLineAutoRun(viewModel, quitAfterRun);
            }));
            return;
        }

        var hasStarted = viewModel.IsRunning;
        System.ComponentModel.PropertyChangedEventHandler? handler = null;

        if (quitAfterRun)
        {
            handler = (_, args) =>
            {
                if (args.PropertyName != nameof(TaskQueueViewModel.IsRunning)) return;

                if (viewModel.IsRunning)
                {
                    hasStarted = true;
                }
                else if (hasStarted)
                {
                    viewModel.PropertyChanged -= handler;
                    Instances.ShutdownApplication();
                }
            };
            viewModel.PropertyChanged += handler;
        }

        DispatcherHelper.RunOnMainThread(async () =>
        {
            await Task.Delay(500);
            viewModel.StartTask();
            hasStarted |= viewModel.IsRunning;
        });
    }
}
