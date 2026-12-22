using Avalonia.Controls;
using Avalonia.Controls.Notifications;
using Avalonia.Media;
using MaaFramework.Binding;
using MaaFramework.Binding.Buffers;
using MaaFramework.Binding.Notification;
using MaaFramework.Binding.Custom;
using MFAAvalonia.Configuration;
using MFAAvalonia.Helper;
using MFAAvalonia.Helper.ValueType;
using MFAAvalonia.Helper.Converters;
using MFAAvalonia.ViewModels.Other;
using MFAAvalonia.ViewModels.Pages;
using MFAAvalonia.Views.Windows;
using Microsoft.WindowsAPICodePack.Taskbar;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using SukiUI.Dialogs;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.Versioning;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using Bitmap = Avalonia.Media.Imaging.Bitmap;
using Brushes = Avalonia.Media.Brushes;
using MaaController = MaaFramework.Binding.MaaController;
using MaaGlobal = MaaFramework.Binding.MaaGlobal;
using MaaResource = MaaFramework.Binding.MaaResource;
using MaaTasker = MaaFramework.Binding.MaaTasker;
using MaaToolkit = MaaFramework.Binding.MaaToolkit;

namespace MFAAvalonia.Extensions.MaaFW;
#pragma warning  disable CS4014 // 由于此调用不会等待，因此在此调用完成之前将会继续执行当前方法.
#pragma warning  disable CS1998 // 此异步方法缺少 "await" 运算符，将以同步方式运行。
#pragma warning disable CA1416 //  可在 'linux', 'macOS/OSX', 'windows' 上访问此调用站点。
public class MaaProcessor
{
    #region 属性

    public const string ConnectionFailedAfterAllRetriesMessage = "Connection failed after all retries";

    private static readonly Random Random = new();
    private int _taskQueueTotal;
    private readonly TaskRunGate _taskRunGate = new();
    private readonly BlockingCollection<Func<Task>> _commandQueue = new();
    private readonly object _commandThreadLock = new();
    private readonly CancellationTokenSource _commandThreadCts = new();
    private Thread? _commandThread;
    public static string Resource => AppPaths.ResourceDirectory;
    public static string ResourceBase => Path.Combine(Resource, "base");
    public static ObservableCollection<MaaProcessor> Processors { get; } = new();
    // Android processes start with "/" as Environment.CurrentDirectory. Passing the
    // application data root explicitly prevents MaaToolkit from probing /config/maa_option.json,
    // which throws an uncaught native std::filesystem exception and aborts the process.
    public static MaaToolkit Toolkit { get; } = new(true, AppPaths.DataRoot);
    public static MaaGlobal Global { get; } = new();
    public string InstanceId { get; }
    public InstanceConfiguration InstanceConfiguration { get; }
    public MaaFWConfiguration Config { get; } = new();
    private readonly ConditionalWeakTable<IMaaController, AdbControllerSnapshot> _adbControllerSnapshots = new();
    public TaskQueueViewModel? ViewModel => MaaProcessorManager.Instance.GetViewModel(InstanceId);

    // public Dictionary<string, MaaNode> BaseNodes = new();
    //
    // public Dictionary<string, MaaNode> NodeDictionary = new();
    public ObservableQueue<MFATask> TaskQueue { get; } = new();
    public bool IsV3 = false;

    private const int MaxLogCount = 150;
    private const int LogCleanupBatchSize = 30;
    public DisposableObservableCollection<LogItemViewModel> LogItemViewModels { get; } = new();
    private readonly List<LogEntryRecord> _logHistory = [];
    // LogItemViewModels 中的日志项与 _logHistory 中 ViewModel 不为空的记录一一对应且顺序一致

    public readonly record struct ParsedLogEntry(
        bool MatchedPrefix,
        UiLogLevel Level,
        string CleanContent,
        IBrush Brush,
        IBrush BackgroundBrush,
        bool LockColor);

    private sealed record LogEntryRecord(
        UiLogLevel Level,
        string Content,
        string Time,
        IBrush Brush,
        IBrush BackgroundBrush,
        string Weight,
        bool ChangeColor,
        bool ShowTime,
        bool UseMarkdown,
        bool UseKey,
        bool TransformKey,
        string[]? FormatArgsKeys,
        long Timestamp)
    {
        /// <summary>
        /// 该记录当前在面板中显示的日志项；为 null 表示未显示。
        /// 仍在显示的记录不会被历史淘汰，这样同一阈值下按历史重建可见列表前后的内容一致。
        /// </summary>
        public LogItemViewModel? ViewModel { get; set; }
    }

    public const string INFO = "info:";
    public static readonly string[] ERROR = ["err:", "error:"];
    public static readonly string[] WARNING = ["warn:", "warning:"];
    public const string TRACE = "trace:";
    public const string DEBUG = "debug:";
    public const string CRITICAL = "critical:";
    public const string SUCCESS = "success:";

    public void ClearLogs()
    {
        _logHistory.Clear();
        LogItemViewModels.Clear();
        PlatformRunProgress.ClearLogs?.Invoke(InstanceId);
    }

    private void PublishPlatformLog(LogEntryRecord record, LogItemViewModel log)
    {
        static uint ToArgb(IBrush? brush, uint fallback)
        {
            if (brush is not ISolidColorBrush solid)
                return fallback;
            var color = solid.Color;
            return ((uint)color.A << 24) | ((uint)color.R << 16) | ((uint)color.G << 8) | color.B;
        }

        PlatformRunProgress.Log?.Invoke(new RunLogEntry(
            InstanceId,
            log.Time,
            log.Content,
            log.UseMarkdown,
            log.ShowTime,
            ToArgb(log.Color, 0xffffffff),
            ToArgb(log.BackgroundColor, 0x00000000),
            record.Timestamp));
    }

    private IDisposable BeginInstanceLogScope(string operation, string source = "Runtime")
    {
        return LoggerHelper.PushContext(
            source: source,
            operation: operation,
            instanceId: InstanceId,
            instanceName: MaaProcessorManager.Instance.GetInstanceName(InstanceId));
    }

    private void TrimExcessLogs()
    {
        if (LogItemViewModels.Count > MaxLogCount)
        {
            var removeCount = Math.Min(LogCleanupBatchSize, LogItemViewModels.Count - MaxLogCount + LogCleanupBatchSize);
            RemoveOldestDisplayedLogs(removeCount);

            try
            {
                FontService.Instance.ClearFontCache();
                LoggerHelper.Info("[内存优化] 已清理字体缓存");
            }
            catch (Exception ex)
            {
                LoggerHelper.Warning($"清理字体缓存失败: {ex.Message}");
            }
        }

        // 低于显示等级的隐藏记录单独占用一份配额：面板占满时它们仍有保留空间，降低显示等级后可以找回
        var hiddenCount = _logHistory.Count - LogItemViewModels.Count;
        if (hiddenCount <= MaxLogCount) return;

        // 超出的部分连同一批最旧的隐藏记录一起淘汰，避免每来一条就淘汰一次
        var historyRemoveCount = hiddenCount - MaxLogCount + LogCleanupBatchSize;
        for (var i = 0; i < _logHistory.Count && historyRemoveCount > 0;)
        {
            if (_logHistory[i].ViewModel != null)
            {
                i++;
                continue;
            }

            _logHistory.RemoveAt(i);
            historyRemoveCount--;
        }
    }

    /// <summary>
    /// 从面板和历史中移除最旧的 <paramref name="count"/> 条已显示记录。
    /// 移出面板的记录不再保留在历史里，否则降低显示等级后它们会重新出现。
    /// </summary>
    private void RemoveOldestDisplayedLogs(int count)
    {
        // 面板中的日志项与历史中的已显示记录顺序一致，最旧的 count 条即历史中靠前的 count 条已显示记录
        for (int i = 0, removed = 0; i < _logHistory.Count && removed < count;)
        {
            if (_logHistory[i].ViewModel == null)
            {
                i++;
                continue;
            }

            _logHistory.RemoveAt(i);
            removed++;
        }

        LogItemViewModels.RemoveRange(0, count);
    }

    public static UiLogLevel GetEffectiveMinLogLevel()
    {
        var userSetting = ConfigurationManager.Current.GetValue(
            ConfigurationKeys.MinLogLevel,
            UiLogLevelFilterSetting.FollowDefault,
            UiLogLevelFilterSetting.FollowDefault,
            new UniversalEnumConverter<UiLogLevelFilterSetting>());
        var isDebugMode = Instances.IsResolved<ViewModels.Windows.RootViewModel>() && Instances.RootViewModel.IsDebugMode;
        return UiLogLevelHelper.ResolveEffectiveMinLevel(userSetting, Interface?.DefaultLogLevel, isDebugMode);
    }

    public static void RefreshAllVisibleLogs()
    {
        DispatcherHelper.PostOnMainThread(() =>
        {
            foreach (var processor in Processors)
            {
                processor.RefreshVisibleLogs();
            }
        });
    }

    public void RefreshVisibleLogs()
    {
        var minLevel = GetEffectiveMinLogLevel();
        // DisposableObservableCollection 在 Clear 时会释放其中的日志项，取消它们的事件订阅
        LogItemViewModels.Clear();
        foreach (var record in _logHistory)
        {
            record.ViewModel = null;
        }

        PlatformRunProgress.ClearLogs?.Invoke(InstanceId);

        // 降低显示等级后符合条件的记录可能超过面板上限，此时只保留最新的 MaxLogCount 条
        var shown = 0;
        for (var i = _logHistory.Count - 1; i >= 0; i--)
        {
            if (!UiLogLevelHelper.ShouldDisplay(_logHistory[i].Level, minLevel))
                continue;

            if (++shown > MaxLogCount)
                _logHistory.RemoveAt(i);
        }

        foreach (var record in _logHistory)
        {
            if (UiLogLevelHelper.ShouldDisplay(record.Level, minLevel))
                ShowLogRecord(record);
        }

        // 提高显示等级后，原先显示的记录会转为隐藏记录，可能超出隐藏记录的配额
        TrimExcessLogs();
    }

    private void ShowLogRecord(LogEntryRecord record)
    {
        var log = CreateLogItemViewModel(record);
        record.ViewModel = log;
        LogItemViewModels.Add(log);
        PublishPlatformLog(record, log);
    }

    private static LogItemViewModel CreateLogItemViewModel(LogEntryRecord record)
    {
        var log = record.UseKey
            ? new LogItemViewModel(
                record.Content,
                record.Brush,
                record.Weight,
                useKey: true,
                dateFormat: "HH':'mm':'ss",
                changeColor: record.ChangeColor,
                showTime: record.ShowTime,
                transformKey: record.TransformKey,
                record.FormatArgsKeys ?? [])
            : new LogItemViewModel(
                record.Content,
                record.Brush,
                record.Weight,
                "HH':'mm':'ss",
                showTime: record.ShowTime,
                changeColor: record.ChangeColor);

        log.Time = record.Time;
        log.BackgroundColor = record.BackgroundBrush;
        log.UseMarkdown = record.UseMarkdown;
        return log;
    }

    private void AppendLogRecord(LogEntryRecord record)
    {
        _logHistory.Add(record);
        if (UiLogLevelHelper.ShouldDisplay(record.Level, GetEffectiveMinLogLevel()))
            ShowLogRecord(record);

        TrimExcessLogs();
    }

    private static void WriteRecordToFile(UiLogLevel level, string content, string operation = "MonitorLog")
    {
        var message = operation == "MonitorLog" ? $"[Record] {content}" : content;
        switch (level)
        {
            case UiLogLevel.Trace:
                LoggerHelper.Trace(message);
                break;
            case UiLogLevel.Debug:
                LoggerHelper.Debug(message);
                break;
            case UiLogLevel.Warning:
                LoggerHelper.Warning(message);
                break;
            case UiLogLevel.Error:
            case UiLogLevel.Critical:
                LoggerHelper.Error(message);
                break;
            default:
                LoggerHelper.Info(message);
                break;
        }
    }

    public static string FormatFileSize(long size)
    {
        string unit;
        double value;
        if (size >= 1024L * 1024 * 1024 * 1024)
        {
            value = (double)size / (1024L * 1024 * 1024 * 1024);
            unit = "TB";
        }
        else if (size >= 1024 * 1024 * 1024)
        {
            value = (double)size / (1024 * 1024 * 1024);
            unit = "GB";
        }
        else if (size >= 1024 * 1024)
        {
            value = (double)size / (1024 * 1024);
            unit = "MB";
        }
        else if (size >= 1024)
        {
            value = (double)size / 1024;
            unit = "KB";
        }
        else
        {
            value = size;
            unit = "B";
        }

        return $"{value:F} {unit}";
    }

    public static string FormatDownloadSpeed(double speed)
    {
        string unit;
        double value = speed;
        if (value >= 1024L * 1024 * 1024 * 1024)
        {
            value /= 1024L * 1024 * 1024 * 1024;
            unit = "TB/s";
        }
        else if (value >= 1024L * 1024 * 1024)
        {
            value /= 1024L * 1024 * 1024;
            unit = "GB/s";
        }
        else if (value >= 1024 * 1024)
        {
            value /= 1024 * 1024;
            unit = "MB/s";
        }
        else if (value >= 1024)
        {
            value /= 1024;
            unit = "KB/s";
        }
        else
        {
            unit = "B/s";
        }

        return $"{value:F} {unit}";
    }

    public void OutputDownloadProgress(long value = 0, long maximum = 1, int len = 0, double ts = 1)
    {
        string sizeValueStr = FormatFileSize(value);
        string maxSizeValueStr = FormatFileSize(maximum);
        string speedValueStr = FormatDownloadSpeed(len / ts);

        string progressInfo = $"[{sizeValueStr}/{maxSizeValueStr}({100 * value / maximum}%) {speedValueStr}]";
        OutputDownloadProgress(progressInfo);
    }

    public void ClearDownloadProgress()
    {
        DispatcherHelper.RunOnMainThread(() =>
        {
            if (LogItemViewModels.Count > 0 && LogItemViewModels[0].IsDownloading)
            {
                LogItemViewModels.RemoveAt(0);
            }
        });
    }

    public void OutputDownloadProgress(string output, bool downloading = true)
    {
        // DispatcherHelper.RunOnMainThread(() =>
        // {
        //     var log = new LogItemViewModel(downloading ? LangKeys.NewVersionFoundDescDownloading.ToLocalization() + "\n" + output : output, Instances.RootView.FindResource("SukiAccentColor") as IBrush,
        //         dateFormat: "HH':'mm':'ss")
        //     {
        //         IsDownloading = true,
        //     };
        //     if (LogItemViewModels.Count > 0 && LogItemViewModels[0].IsDownloading)
        //     {
        //         if (!string.IsNullOrEmpty(output))
        //         {
        //             LogItemViewModels[0] = log;
        //         }
        //         else
        //         {
        //             LogItemViewModels.RemoveAt(0);
        //         }
        //     }
        //     else if (!string.IsNullOrEmpty(output))
        //     {
        //         LogItemViewModels.Insert(0, log);
        //     }
        // });
    }

    /// <summary>
    /// 按固定顺序逐层剥离日志前缀，后匹配到的前缀决定等级和颜色，例如 info:error:x 按 Error 处理。
    /// trace/debug/success/warning/error 前缀使用固定颜色，此时 <see cref="ParsedLogEntry.LockColor"/> 为 true。
    /// </summary>
    public static ParsedLogEntry ParseLogEntry(string content, IBrush? defaultBrush = null)
    {
        var brush = defaultBrush ?? Brushes.Black;
        var backGroundBrush = Brushes.Transparent;
        var level = UiLogLevel.Info;
        var matchedPrefix = false;
        var lockColor = false;
        const StringComparison comparison = StringComparison.Ordinal;

        if (content.StartsWith(TRACE, comparison))
        {
            level = UiLogLevel.Trace;
            brush = Brushes.MediumAquamarine;
            content = content.Substring(TRACE.Length).TrimStart();
            matchedPrefix = true;
            lockColor = true;
        }

        if (content.StartsWith(DEBUG, comparison))
        {
            level = UiLogLevel.Debug;
            brush = Brushes.DeepSkyBlue;
            content = content.Substring(DEBUG.Length).TrimStart();
            matchedPrefix = true;
            lockColor = true;
        }

        if (content.StartsWith(SUCCESS, comparison))
        {
            level = UiLogLevel.Success;
            brush = Brushes.LimeGreen;
            content = content.Substring(SUCCESS.Length).TrimStart();
            matchedPrefix = true;
            lockColor = true;
        }

        if (content.StartsWith(INFO, comparison))
        {
            // info: 本身不指定颜色，剥离后继续匹配 warning:/error: 等前缀
            level = UiLogLevel.Info;
            content = content.Substring(INFO.Length).TrimStart();
            matchedPrefix = true;
        }

        var warnPrefix = WARNING.FirstOrDefault(prefix =>
            !string.IsNullOrEmpty(prefix) && content.StartsWith(prefix, comparison)
        );
        if (warnPrefix != null)
        {
            level = UiLogLevel.Warning;
            brush = Brushes.Orange;
            content = content.Substring(warnPrefix.Length).TrimStart();
            matchedPrefix = true;
            lockColor = true;
        }

        var errorPrefix = ERROR.FirstOrDefault(prefix =>
            !string.IsNullOrEmpty(prefix) && content.StartsWith(prefix, comparison)
        );
        if (errorPrefix != null)
        {
            level = UiLogLevel.Error;
            brush = Brushes.OrangeRed;
            content = content.Substring(errorPrefix.Length).TrimStart();
            matchedPrefix = true;
            lockColor = true;
        }

        if (content.StartsWith(CRITICAL, comparison))
        {
            var color = DispatcherHelper.RunOnMainThread(() => MFAExtensions.FindSukiUiResource<Color>(
                "SukiLightBorderBrush"
            ));
            brush = color != null
                ? DispatcherHelper.RunOnMainThread(() => new SolidColorBrush(color.Value))
                : Brushes.White;
            backGroundBrush = Brushes.OrangeRed;
            level = UiLogLevel.Critical;
            content = content.Substring(CRITICAL.Length).TrimStart();
            matchedPrefix = true;
        }

        return new ParsedLogEntry(matchedPrefix, level, content, brush, backGroundBrush, lockColor);
    }

    /// <summary>
    /// 判断文本是否带有受支持的日志前缀。只做字符串判断，不解析颜色：
    /// 该方法会在 Agent 输出读取等后台线程上调用，不能同步等待 UI 线程。
    /// </summary>
    public static bool CheckShouldLog(string content)
    {
        const StringComparison comparison = StringComparison.Ordinal;
        return content.StartsWith(TRACE, comparison)
               || content.StartsWith(DEBUG, comparison)
               || content.StartsWith(SUCCESS, comparison)
               || content.StartsWith(INFO, comparison)
               || WARNING.Any(prefix => !string.IsNullOrEmpty(prefix) && content.StartsWith(prefix, comparison))
               || ERROR.Any(prefix => !string.IsNullOrEmpty(prefix) && content.StartsWith(prefix, comparison))
               || content.StartsWith(CRITICAL, comparison);
    }

    public void AddLog(string content,
        IBrush? brush,
        string weight = "Regular",
        bool changeColor = true,
        bool showTime = true,
        bool useMarkdown = false)
    {
        AddLog(content, UiLogLevel.Info, brush, weight, changeColor, showTime, useMarkdown);
    }

    /// <summary>
    /// 按指定等级添加日志。文本自带 info: / error: 等前缀时以前缀的等级为准，否则使用 <paramref name="level"/>。
    /// </summary>
    public void AddLog(string content,
        UiLogLevel level,
        IBrush? brush,
        string weight = "Regular",
        bool changeColor = true,
        bool showTime = true,
        bool useMarkdown = false)
    {
        var parsed = ParseLogEntry(content, brush);
        if (parsed.LockColor)
            changeColor = false;

        var recordTime = DateTime.Now;
        var record = new LogEntryRecord(
            parsed.MatchedPrefix ? parsed.Level : level,
            parsed.CleanContent,
            recordTime.ToString("HH':'mm':'ss"),
            parsed.Brush,
            parsed.BackgroundBrush,
            weight,
            changeColor,
            showTime,
            useMarkdown,
            UseKey: false,
            TransformKey: true,
            FormatArgsKeys: null,
            Timestamp: recordTime.Ticks);

        DispatcherHelper.PostOnMainThread(() =>
        {
            AppendLogRecord(record);
            using var logScope = BeginInstanceLogScope("MonitorLog", "Monitor");
            WriteRecordToFile(record.Level, parsed.CleanContent);
        });
    }

    public void AddLog(string content,
        string color = "",
        string weight = "Regular",
        bool changeColor = true,
        bool showTime = true,
        bool useMarkdown = false)
    {
        var brush = BrushHelper.ConvertToBrush(color, Brushes.Black);
        AddLog(content, brush, weight, changeColor, showTime, useMarkdown);
    }

    public void AddLogByKey(string key, IBrush? brush = null, bool changeColor = true, bool transformKey = true, params string[] formatArgsKeys)
    {
        AddLogByKey(key, UiLogLevel.Info, brush, changeColor, transformKey, formatArgsKeys);
    }

    /// <summary>
    /// 按指定等级添加键值日志。失败类提示应传入 <see cref="UiLogLevel.Error"/>，避免最低显示等级较高时被过滤掉。
    /// </summary>
    public void AddLogByKey(string key, UiLogLevel level, IBrush? brush = null, bool changeColor = true, bool transformKey = true, params string[] formatArgsKeys)
    {
        brush ??= Brushes.Black;
        Task.Run(() =>
        {
            DispatcherHelper.PostOnMainThread(() =>
            {
                var recordTime = DateTime.Now;
                var record = new LogEntryRecord(
                    level,
                    key,
                    recordTime.ToString("HH':'mm':'ss"),
                    brush,
                    Brushes.Transparent,
                    "Regular",
                    changeColor,
                    ShowTime: true,
                    UseMarkdown: false,
                    UseKey: true,
                    TransformKey: transformKey,
                    FormatArgsKeys: formatArgsKeys,
                    Timestamp: recordTime.Ticks);

                AppendLogRecord(record);
                using var logScope = BeginInstanceLogScope("MonitorLog", "Monitor");
                // 只为渲染写入文件的文本而创建，用完即释放，避免遗留事件订阅
                using var fileLog = CreateLogItemViewModel(record);
                WriteRecordToFile(level, fileLog.Content, "MonitorKeyLog");
            });
        });
    }

    public void AddLogByKey(string key, string color = "", bool changeColor = true, bool transformKey = true, params string[] formatArgsKeys)
    {
        var brush = BrushHelper.ConvertToBrush(color, Brushes.Black);
        AddLogByKey(key, brush, changeColor, transformKey, formatArgsKeys);
    }

    public void AddMarkdown(string key, IBrush? brush = null, bool changeColor = true, bool transformKey = true, params string[] formatArgsKeys)
    {
        AddMarkdown(key, UiLogLevel.Info, brush, changeColor, transformKey, formatArgsKeys);
    }

    /// <summary>
    /// 按指定等级添加 Markdown 日志，等级含义与 <see cref="AddLogByKey(string, UiLogLevel, IBrush?, bool, bool, string[])"/> 相同。
    /// </summary>
    public void AddMarkdown(string key, UiLogLevel level, IBrush? brush = null, bool changeColor = true, bool transformKey = true, params string[] formatArgsKeys)
    {
        brush ??= Brushes.Black;
        Task.Run(() =>
        {
            DispatcherHelper.PostOnMainThread(() =>
            {
                var recordTime = DateTime.Now;
                var record = new LogEntryRecord(
                    level,
                    key,
                    recordTime.ToString("HH':'mm':'ss"),
                    brush,
                    Brushes.Transparent,
                    "Regular",
                    changeColor,
                    ShowTime: true,
                    UseMarkdown: true,
                    UseKey: true,
                    TransformKey: transformKey,
                    FormatArgsKeys: formatArgsKeys,
                    Timestamp: recordTime.Ticks);

                AppendLogRecord(record);
                using var logScope = BeginInstanceLogScope("MonitorMarkdown", "Monitor");
                // 只为渲染写入文件的文本而创建，用完即释放，避免遗留事件订阅
                using var fileLog = CreateLogItemViewModel(record);
                WriteRecordToFile(level, fileLog.Content, "MonitorMarkdown");
            });
        });
    }

    /// <summary>
    /// JSON 加载设置，忽略注释（支持 JSONC 格式）
    /// </summary>
    private static readonly JsonLoadSettings JsoncLoadSettings = new()
    {
        CommentHandling = CommentHandling.Ignore
    };

    /// <summary>
    /// 获取 interface 文件路径，优先返回 .jsonc，其次 .json
    /// </summary>
    public static string? GetInterfaceFilePath()
    {
        var jsoncPath = AppPaths.InterfaceJsoncPath;
        if (File.Exists(jsoncPath))
            return jsoncPath;

        var jsonPath = AppPaths.InterfaceJsonPath;
        if (File.Exists(jsonPath))
            return jsonPath;

        return null;
    }

    private static readonly object InterfacePreloadLock = new();
    private static Task<MaaInterface>? _interfacePreloadTask;

    public MaaProcessor(string instanceId)
    {
        InstanceId = instanceId;
        InstanceConfiguration = new InstanceConfiguration(instanceId);
        DispatcherHelper.RunOnMainThread(() => Processors.Add(this));

        TaskQueue.CountChanged += (_, args) =>
        {
            DispatcherHelper.PostOnMainThread(() =>
            {
                Instances.RootViewModel.IsRunning = Processors.Any(p => p.TaskQueue.Count > 0);
            });

            if (_taskQueueTotal <= 0)
            {
                ClearTaskbarProgress();
                return;
            }

            var completed = _taskQueueTotal - args.NewValue;
            SetTaskbarProgress(completed, _taskQueueTotal);

            if (args.NewValue <= 0)
            {
                ClearTaskbarProgress();
                _taskQueueTotal = 0;
            }
        };

        // 这里只读取预加载数据的协议版本，不应用 Interface。
        // MaaProcessorManager 的 Lazy 构造完成后，LoadInstanceConfig 才会在主线程应用完整数据。
        IsV3 = GetPreloadedInterfaceVersion() >= 3;
    }
    private bool _isClosed = false;
    public bool IsClosed => _isClosed;

    /// <summary>
    /// modal 弹窗等待标志：FocusHandler 触发 modal 时设为 true，用户确认后设为 false
    /// </summary>
    private volatile bool _isWaitingForModal = false;

    /// <summary>
    /// 设置 modal 等待状态（由 FocusHandler 调用）
    /// </summary>
    public void SetWaitingForModal(bool waiting) => _isWaitingForModal = waiting;

    public void Dispose()
    {
        _isClosed = true;
        // 关闭后正在阻塞的占位立即退出，之后也不会再投递。
        _queueHold.Close();
        // 让仍在执行的任务链尽快退出，避免其在已关闭的处理器上继续初始化新 tasker。
        CancellationTokenSource.SafeCancel();
        _emulatorCancellationTokenSource?.SafeCancel();
        SetTasker();
        DetachScreenshotTasker(requireStopped: true);
        _detachedScreenshotCleanupCancellationTokenSource?.Cancel();
        _detachedScreenshotCleanupCancellationTokenSource?.Dispose();
        _detachedScreenshotCleanupCancellationTokenSource = null;

        // DetachScreenshotTasker 在停止超时等情况下会把句柄重新排队，等清理循环处理。
        // 这里紧接着取消循环并清空列表，若不兜底释放，这些原生句柄将再无机会释放。
        // 放到后台回收，避免在 UI 线程上再等一次停止超时。
        List<DetachedScreenshotTaskerRecord> leftovers;
        lock (_detachedScreenshotTaskersLock)
        {
            leftovers = _detachedScreenshotTaskers.ToList();
            _detachedScreenshotTaskers.Clear();
        }
        if (leftovers.Count > 0)
        {
            // 事件来自实例关闭路径，进程余下寿命足够完成一次有界回收尝试。
            _ = Task.Run(() =>
            {
                foreach (var record in leftovers)
                {
                    if (StopAndDisposeScreenshotTasker(record.Tasker))
                        continue;
                    LoggerHelper.Warning($"关闭实例时未能回收旧截图任务执行器：attempts={record.Attempts}");
                }
            });
        }

        // 实例不再使用，同时清除它在平台端（Android 悬浮面板）的日志，避免已删除实例的日志一直留着
        PlatformRunProgress.ClearLogs?.Invoke(InstanceId);
        DispatcherHelper.RunOnMainThread(() => Processors.Remove(this));
        StopCommandThread();
    }

    public static MaaInterface? Interface
    {
        get => field;
        private set
        {
            // 释放旧 Preset 的事件订阅，防止 LanguageChanged 泄漏
            field?.Preset?.ForEach(p => p.Dispose());
            field = value;

            foreach (var customResource in value?.Resource ?? Enumerable.Empty<MaaInterface.MaaInterfaceResource>())
            {
                var nameKey = customResource.Name?.Trim() ?? string.Empty;
                var paths = MaaInterface.ReplacePlaceholder(customResource.Path ?? new(), AppPaths.DataRoot);
                customResource.ResolvedPath = paths;
                value!.Resources[nameKey] = customResource;
            }

            // 为 Option 字典中的每个项设置 Name（因为 Name 是 JsonIgnore 的）
            if (value?.Option != null)
            {
                foreach (var kvp in value.Option)
                {
                    kvp.Value.Name = kvp.Key;
                }
            }

            // 为 Advanced 字典中的每个项设置 Name（因为 Name 是 JsonIgnore 的）
            if (value?.Advanced != null)
            {
                foreach (var kvp in value.Advanced)
                {
                    kvp.Value.Name = kvp.Key;
                }
            }

            if (value != null)
            {
                if (Instances.IsResolved<SettingsViewModel>())
                {
                    Instances.SettingsViewModel.ApplyInterfaceMetadata(value);
                }

                // 加载多语言配置
                if (value.Languages is { Count: > 0 })
                {
                    LanguageHelper.LoadLanguagesFromInterface(value.Languages, AppPaths.DataRoot);
                }

                if (MaaProcessorManager.IsInstanceCreated)
                {
                    DispatcherHelper.PostOnMainThread(() =>
                    {
                        foreach (var processor in Processors)
                        {
                            processor.ViewModel?.InitializeControllerOptions();
                            processor.ViewModel?.RefreshPresets();
                        }
                        Instances.InstanceTabBarViewModel.RefreshInstancePresets();
                    });
                }

                // 异步加载 Contact 和 Description 内容
                _ = LoadContactAndDescriptionAsync(value);
            }

        }
    }

    /// <summary>
    /// 异步加载 Contact 和 Description 内容
    /// </summary>
    async private static Task LoadContactAndDescriptionAsync(MaaInterface maaInterface)
    {
        var projectDir = AppPaths.DataRoot;

        if (!Instances.IsResolved<SettingsViewModel>())
        {
            return;
        }

        var settingsViewModel = Instances.SettingsViewModel;

        // 加载 Description
        if (!string.IsNullOrWhiteSpace(maaInterface.Description))
        {
            var description = await maaInterface.Description.ResolveContentAsync(projectDir);
            settingsViewModel.ResourceDescription = description;
            settingsViewModel.HasResourceDescription = !string.IsNullOrWhiteSpace(description);
        }
        else
        {
            settingsViewModel.ResourceDescription = string.Empty;
            settingsViewModel.HasResourceDescription = false;
        }

        // 加载 Contact
        if (!string.IsNullOrWhiteSpace(maaInterface.Contact))
        {
            var contact = await maaInterface.Contact.ResolveContentAsync(projectDir);
            settingsViewModel.ResourceContact = contact;
            settingsViewModel.HasResourceContact = !string.IsNullOrWhiteSpace(contact);
        }
        else
        {
            settingsViewModel.ResourceContact = string.Empty;
            settingsViewModel.HasResourceContact = false;
        }

        // 加载 License
        if (!string.IsNullOrWhiteSpace(maaInterface.License))
        {
            var license = await maaInterface.License.ResolveContentAsync(projectDir);
            settingsViewModel.ResourceLicense = license;
            settingsViewModel.HasResourceLicense = !string.IsNullOrWhiteSpace(license);
        }
        else
        {
            settingsViewModel.ResourceLicense = string.Empty;
            settingsViewModel.HasResourceLicense = false;
        }
    }

    private volatile MainTaskerSession<MaaTasker>? _mainSession;
    // Accessed under _mainTaskerInitLock. Keep at most one detached session per instance.
    private MainTaskerSession<MaaTasker>? _retiringSession;
    public MaaTasker? MaaTasker => _mainSession?.Tasker;
    private MaaTasker? _screenshotTasker;
    private Task<MaaTasker?>? _screenshotTaskerInitTask;
    private long _screenshotTaskerGeneration;
    private long _screenshotTaskerInitGeneration;
    private readonly Lock _screenshotTaskerInitLock = new();

    private sealed class DetachedScreenshotTaskerRecord
    {
        public MaaTasker Tasker { get; init; } = null!;
        public DateTime DetachedAtUtc { get; set; } = DateTime.UtcNow;
        public DateTime NextCleanupAttemptUtc { get; set; } = DateTime.UtcNow.AddSeconds(15);
        public int Attempts { get; set; }
    }

    private readonly List<DetachedScreenshotTaskerRecord> _detachedScreenshotTaskers = [];
    private readonly Lock _detachedScreenshotTaskersLock = new();
    private CancellationTokenSource? _detachedScreenshotCleanupCancellationTokenSource;
    private Task? _detachedScreenshotCleanupTask;
    public MaaTasker? ScreenshotTasker => _screenshotTasker;
    private readonly SemaphoreSlim _mainTaskerConnectionGate = new(1, 1);
    private readonly Lock _mainTaskerInitLock = new();
    private CancellationTokenSource? _mainTaskerInitCancellation;
    private Task? _mainTaskerInitCancelTask;

    public void SetTasker(MaaTasker? maaTasker = null, bool requireAllStopped = false)
    {
        lock (_mainTaskerInitLock)
        {
            if (maaTasker != null && (_isClosed || _mainTaskerInitCancellation != null))
                throw new InvalidOperationException("实例已关闭或正在初始化，无法替换任务执行器。");
            if (maaTasker == null && _mainTaskerInitCancellation is { } initializing)
            {
                // The initializer still owns its Agent handshake and will clean up on cancellation.
                _mainTaskerInitCancelTask ??= initializing.CancelAsync();
                if (requireAllStopped)
                    throw new InvalidOperationException("主任务执行器仍在初始化，暂时无法确认 Agent 已停止。");

                DetachScreenshotTasker();
                return;
            }

            SetTaskerCore(maaTasker, requireAllStopped);
        }
    }

    private void SetTaskerCore(MaaTasker? maaTasker, bool requireAllStopped)
    {
        ResetActionFailedCount();
        if (maaTasker == null)
        {
            _retiringSession ??= _mainSession;
            _mainSession = null;
            // Release the hold before Stop waits for the queue to exit.
            _queueHold.ReleaseAll();
            _queueHoldTasker = null;
            _agents.Detach();
            var stopped = DrainMainSession();
            ViewModel?.SetConnected(false);
            var screenshotTaskerStopped = DetachScreenshotTasker(requireAllStopped);

            if (requireAllStopped && (!stopped || !screenshotTaskerStopped))
                throw new InvalidOperationException("未能停止所有 MaaTasker、截图 Tasker 或 Agent 进程。");
        }
        else if (maaTasker != null)
        {
            if (!ReferenceEquals(MaaTasker, maaTasker))
            {
                if (MaaTasker != null)
                {
                    SetTaskerCore(null, true);
                }
                if (_retiringSession != null)
                    throw new InvalidOperationException("旧任务执行器尚未回收。");
                _mainSession = CreateMainSession(maaTasker, _agents);
                _queueHold.ReleaseAll();
            }
            DetachScreenshotTasker();
            ResetScreencapFailureLogFlags();
        }
    }

    private bool DetachScreenshotTasker(bool requireStopped = false)
    {
        MaaTasker? screenshotTasker;
        Task<MaaTasker?>? initTask;
        lock (_screenshotTaskerInitLock)
        {
            _screenshotTaskerGeneration++;
            screenshotTasker = _screenshotTasker;
            _screenshotTasker = null;
            initTask = _screenshotTaskerInitTask;
            _screenshotTaskerInitTask = null;

            // Publish the new generation and drop the old job under the same job
            // lock used by PostScreencapPipelined to prevent republishing a stale job.
            lock (_liveViewScreencapJobLock)
            {
                _liveViewScreencapJob = null;
            }
        }

        if (!requireStopped)
        {
            QueueDetachedScreenshotTasker(screenshotTasker);
            return true;
        }

        var taskersToStop = new List<MaaTasker>();
        AddUniqueScreenshotTasker(taskersToStop, screenshotTasker);

        List<DetachedScreenshotTaskerRecord> detachedSnapshot;
        lock (_detachedScreenshotTaskersLock)
        {
            detachedSnapshot = _detachedScreenshotTaskers.ToList();
            _detachedScreenshotTaskers.Clear();
        }
        foreach (var record in detachedSnapshot)
            AddUniqueScreenshotTasker(taskersToStop, record.Tasker);

        var allStopped = true;
        if (initTask != null)
        {
            try
            {
                if (!initTask.Wait(TimeSpan.FromSeconds(5)))
                {
                    allStopped = false;
                    LoggerHelper.Warning("等待截图 Tasker 初始化结束超时：已等待 5 秒。");
                }
                else if (initTask.Status == TaskStatus.RanToCompletion)
                {
                    AddUniqueScreenshotTasker(taskersToStop, initTask.Result);
                }
                else if (initTask.IsFaulted)
                {
                    LoggerHelper.Warning($"截图 Tasker 初始化失败：{initTask.Exception?.GetBaseException().Message}");
                }
            }
            catch (Exception ex)
            {
                allStopped = false;
                LoggerHelper.Warning($"等待截图 Tasker 初始化结束失败：{ex.Message}");
            }
        }

        foreach (var tasker in taskersToStop)
        {
            if (StopAndDisposeScreenshotTasker(tasker)) continue;
            allStopped = false;
            QueueDetachedScreenshotTasker(tasker);
        }

        return allStopped;
    }

    private static void AddUniqueScreenshotTasker(List<MaaTasker> taskers, MaaTasker? tasker)
    {
        if (tasker != null && taskers.All(existing => !ReferenceEquals(existing, tasker)))
            taskers.Add(tasker);
    }

    private void QueueDetachedScreenshotTasker(MaaTasker? screenshotTasker)
    {
        if (screenshotTasker == null)
            return;

        // 关闭后不再有清理循环接手。放到后台有界回收，避免阻塞调用方（可能正处在 UI 线程）。
        if (_isClosed)
        {
            _ = Task.Run(() =>
            {
                if (!StopAndDisposeScreenshotTasker(screenshotTasker))
                    LoggerHelper.Warning("处理器已关闭，旧截图任务执行器未能回收。");
            });
            return;
        }

        lock (_detachedScreenshotTaskersLock)
        {
            if (_detachedScreenshotTaskers.Any(record => ReferenceEquals(record.Tasker, screenshotTasker)))
                return;
            _detachedScreenshotTaskers.Add(new DetachedScreenshotTaskerRecord
            {
                Tasker = screenshotTasker
            });
        }
        EnsureDetachedScreenshotTaskerCleanupLoop();
        LoggerHelper.Warning("主连接上下文已变化，旧截图任务执行器已脱钩，等待按新连接重建。");
    }

    private bool StopAndDisposeScreenshotTasker(MaaTasker screenshotTasker)
    {
        try
        {
            var stopTask = Task.Run(() =>
            {
                if (screenshotTasker.IsStopping)
                    throw new InvalidOperationException("截图 Tasker 仍处于停止过程中。");
                if (screenshotTasker.IsRunning && !screenshotTasker.IsStopping)
                    screenshotTasker.Stop().Wait();
            });
            if (!stopTask.Wait(TimeSpan.FromSeconds(5)))
            {
                LoggerHelper.Warning("停止截图 Tasker 超时：已等待 5 秒。");
                return false;
            }
            if (stopTask.IsFaulted)
            {
                LoggerHelper.Warning($"停止截图 Tasker 失败：{stopTask.Exception?.GetBaseException().Message}");
                return false;
            }

            screenshotTasker.Dispose();
            return true;
        }
        catch (ObjectDisposedException)
        {
            return true;
        }
        catch (Exception ex)
        {
            LoggerHelper.Warning($"停止或释放截图 Tasker 失败：{ex.Message}");
            return false;
        }
    }

    private void EnsureDetachedScreenshotTaskerCleanupLoop()
    {
        lock (_detachedScreenshotTaskersLock)
        {
            if (_detachedScreenshotCleanupTask is { IsCompleted: false })
                return;

            _detachedScreenshotCleanupCancellationTokenSource?.Cancel();
            _detachedScreenshotCleanupCancellationTokenSource?.Dispose();
            _detachedScreenshotCleanupCancellationTokenSource = new CancellationTokenSource();
            var token = _detachedScreenshotCleanupCancellationTokenSource.Token;
            _detachedScreenshotCleanupTask = Task.Run(() => CleanupDetachedScreenshotTaskersLoopAsync(token), token);
        }
    }

    private async Task CleanupDetachedScreenshotTaskersLoopAsync(CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            List<DetachedScreenshotTaskerRecord> snapshot;
            lock (_detachedScreenshotTaskersLock)
            {
                snapshot = _detachedScreenshotTaskers.ToList();
            }

            if (snapshot.Count == 0)
                return;

            var nowUtc = DateTime.UtcNow;
            foreach (var record in snapshot)
            {
                token.ThrowIfCancellationRequested();
                if (record.NextCleanupAttemptUtc > nowUtc)
                    continue;

                if (TryDisposeDetachedScreenshotTasker(record))
                {
                    lock (_detachedScreenshotTaskersLock)
                    {
                        _detachedScreenshotTaskers.Remove(record);
                    }
                }
                else
                {
                    record.Attempts++;
                    var delaySeconds = Math.Min(60, 15 + record.Attempts * 10);
                    record.NextCleanupAttemptUtc = DateTime.UtcNow.AddSeconds(delaySeconds);
                }
            }

            await Task.Delay(TimeSpan.FromSeconds(5), token);
        }
    }

    private bool TryDisposeDetachedScreenshotTasker(DetachedScreenshotTaskerRecord record)
    {
        var screenshotTasker = record.Tasker;

        try
        {
            if (screenshotTasker.IsStopping)
                return false;

            if (screenshotTasker.IsRunning)
            {
                LoggerHelper.Info("延迟回收旧截图任务执行器：检测到仍在运行，尝试停止后稍后重试。");
                screenshotTasker.Stop();
                return false;
            }
        }
        catch (ObjectDisposedException)
        {
            return true;
        }
        catch (Exception ex)
        {
            LoggerHelper.Warning($"检查旧截图任务执行器状态失败：{ex.Message}");
            return false;
        }

        try
        {
            screenshotTasker.Dispose();
            LoggerHelper.Info("延迟回收旧截图任务执行器成功。");
            return true;
        }
        catch (ObjectDisposedException)
        {
            return true;
        }
        catch (Exception ex)
        {
            LoggerHelper.Warning($"延迟回收旧截图任务执行器失败：{ex.Message}");
            return false;
        }
    }

    public MaaTasker? GetTasker(CancellationToken token = default)
    {
        var task = GetTaskerAsync(token);
        task.Wait(token);
        return task.Result;
    }

    private bool HasReusableMainTasker()
    {
        var tasker = MaaTasker;
        if (tasker == null)
            return false;

        if (AgentHelper.HasAgentConfigs(Interface?.Agent) && !_agents.IsReady)
            return false;

        try
        {
            var controller = tasker.Controller;
            if (controller == null)
                return false;

            if (!MatchesCurrentAdbSelection(controller))
                return false;

            if (tasker.IsRunning || tasker.IsStopping)
                return true;

            return controller.IsConnected;
        }
        catch (ObjectDisposedException)
        {
            return false;
        }
        catch (Exception ex)
        {
            LoggerHelper.Warning($"检查主任务执行器状态失败：{ex.Message}");
            return false;
        }
    }

    private bool MatchesCurrentAdbSelection(IMaaController? controller)
    {
        if (controller == null)
            return false;
        if (_adbControllerSnapshots.TryGetValue(controller, out var snapshot))
            return ViewModel?.CurrentController == MaaControllerTypes.Adb
                && snapshot == AdbControllerSnapshot.Capture(Config.AdbDevice);
        return true;
    }

    public string DescribeAdbConnectionTarget()
    {
        if (ViewModel?.CurrentController != MaaControllerTypes.Adb)
            return "target_check=not_adb";

        var selected = ViewModel.CurrentDevice as AdbDeviceInfo;
        var selectedSerial = selected?.AdbSerial ?? "<none>";
        var selectedIndex = DeviceDisplayConverter.GetFirstEmulatorIndex(selected?.Config ?? "{}");
        string actual;
        try
        {
            var controller = MaaTasker?.Controller;
            var info = controller?.Info;
            if (string.IsNullOrWhiteSpace(info))
                actual = controller == null ? "<not_created>" : "<info_unavailable>";
            else
            {
                var root = JObject.Parse(info);
                var config = root["config"];
                var configJson = config?.Type == JTokenType.String
                    ? config.Value<string>() : config?.ToString(Formatting.None);
                var index = DeviceDisplayConverter.GetFirstEmulatorIndex(configJson ?? "{}");
                actual = $"serial={root["adb_serial"]?.Value<string>() ?? "<unknown>"}, index={index}, connected={controller?.IsConnected}";
            }
        }
        catch (Exception ex)
        {
            actual = $"<info_error:{ex.GetType().Name}>";
        }

        return $"当前选择=[serial={selectedSerial}, index={selectedIndex}], 控制器实际=[{actual}]"
            .Replace('\r', ' ').Replace('\n', ' ');
    }

    public async Task<MaaTasker?> GetTaskerAsync(CancellationToken token = default)
    {
        return (await GetTaskerAndBoolAsync(token)).Item1;
    }

    public async Task<(MaaTasker?, bool, bool)> GetTaskerAndBoolAsync(CancellationToken token = default)
    {
        // Startup probes also run from within connection recovery, which can already own _connectionGate.
        await _mainTaskerConnectionGate.WaitAsync(token);
        try
        {
            return await GetOrInitializeMainTaskerAsync(token);
        }
        finally
        {
            _mainTaskerConnectionGate.Release();
        }
    }

    private async Task<(MaaTasker?, bool, bool)> GetOrInitializeMainTaskerAsync(CancellationToken token)
    {
        // Selection can change during controller connection, agent startup or screenshot prewarm.
        // Never publish connection success for a controller whose parameters are now stale.
        for (var attempt = 0; attempt < 3; attempt++)
        {
            token.ThrowIfCancellationRequested();
            // Dispose 之后该处理器不再持有任何原生对象；若初始化仍在飞行中，
            // 不要把它发布回已关闭的处理器，直接释放本地句柄。
            if (_isClosed)
            {
                LoggerHelper.Info("处理器已关闭，本次任务执行器初始化结果不再发布。");
                return (null, false, true);
            }
            if (MaaTasker != null && !HasReusableMainTasker())
            {
                LoggerHelper.Warning("主任务执行器已断连或设备配置已变化，准备重新初始化。");
                SetTasker();
            }

            MaaTasker? existingTasker;
            CancellationTokenSource? initialization;
            lock (_mainTaskerInitLock)
            {
                if (_isClosed)
                {
                    LoggerHelper.Info("处理器已关闭，本次任务执行器初始化结果不再发布。");
                    return (null, false, true);
                }
                if (_retiringSession != null && !DrainMainSession())
                    return (null, false, false);
                existingTasker = MaaTasker;
                initialization = existingTasker == null ? CancellationTokenSource.CreateLinkedTokenSource(token) : null;
                _mainTaskerInitCancellation = initialization;
            }

            MaaTasker? pendingTasker = null;
            (MaaTasker?, bool, bool) tuple;
            try
            {
                tuple = existingTasker != null
                    ? (existingTasker, false, true)
                    : await InitializeMaaTasker(initialization!.Token);
                if (tuple.Item1 == null)
                    return tuple;

                if (initialization != null)
                {
                    pendingTasker = tuple.Item1;
                    lock (_mainTaskerInitLock)
                    {
                        initialization.Token.ThrowIfCancellationRequested();
                        // Initialization can overlap a switch or Dispose; never publish a tasker onto a
                        // processor that has been closed in the meantime.
                        if (_isClosed)
                        {
                            LoggerHelper.Info("处理器已关闭，释放初始化得到的任务执行器。");
                            return (null, false, true);
                        }
                        if (MatchesCurrentAdbSelection(pendingTasker.Controller))
                        {
                            _mainTaskerInitCancellation = null;
                            SetTaskerCore(pendingTasker, false);
                            pendingTasker = null;
                        }
                    }
                }
            }
            catch (OperationCanceledException) when (!token.IsCancellationRequested)
            {
                return (null, false, true);
            }
            finally
            {
                if (initialization != null)
                {
                    try
                    {
                        if (pendingTasker != null)
                            DisposeFailedMainTasker(pendingTasker);
                    }
                    finally
                    {
                        Task? cancelTask;
                        lock (_mainTaskerInitLock)
                        {
                            _mainTaskerInitCancellation = null;
                            cancelTask = _mainTaskerInitCancelTask;
                            _mainTaskerInitCancelTask = null;
                        }

                        try
                        {
                            if (cancelTask != null)
                                await cancelTask;
                        }
                        catch (Exception ex)
                        {
                            LoggerHelper.Warning($"取消主任务执行器初始化时发生错误：{ex.Message}");
                        }
                        finally
                        {
                            initialization.Dispose();
                        }
                    }
                }
            }

            if (pendingTasker == null)
            {
                if (initialization != null)
                    await PrewarmScreenshotTaskerAsync(token);

                lock (_mainTaskerInitLock)
                {
                    if (_isClosed)
                    {
                        if (ReferenceEquals(MaaTasker, tuple.Item1))
                            SetTaskerCore(null, false);
                        return (null, false, true);
                    }

                    if (!ReferenceEquals(MaaTasker, tuple.Item1))
                        return (null, false, true);

                    if (MatchesCurrentAdbSelection(tuple.Item1.Controller))
                    {
                        ViewModel?.SetConnected(tuple.Item1.Controller?.IsConnected == true);
                        return tuple;
                    }

                    SetTaskerCore(null, false);
                }
            }

            LoggerHelper.Info("ADB 设备配置在连接期间发生变化，重新初始化连接。");
        }

        return (null, false, true);
    }

    private async Task PrewarmScreenshotTaskerAsync(CancellationToken token)
    {
        if (!UseSeparateScreenshotTasker || _isClosed || MaaTasker == null || _screenshotTasker != null)
            return;

        Task<MaaTasker?> initTask;
        long initGeneration;
        lock (_screenshotTaskerInitLock)
        {
            if (_screenshotTaskerInitTask == null)
            {
                _screenshotTaskerInitGeneration = _screenshotTaskerGeneration;
                _screenshotTaskerInitTask = InitializeScreenshotTaskerAsync(token);
            }
            initTask = _screenshotTaskerInitTask;
            initGeneration = _screenshotTaskerInitGeneration;
        }

        var publication = PublishPrewarmedScreenshotTaskerAsync(initTask, initGeneration);
        try
        {
            await publication.WaitAsync(TaskRunStopTimeout, token);
        }
        catch (TimeoutException)
        {
            LoggerHelper.Warning("截图执行器仍在预热，继续使用主执行器。");
        }
    }

    private async Task PublishPrewarmedScreenshotTaskerAsync(Task<MaaTasker?> initTask, long initGeneration)
    {
        MaaTasker? tasker = null;
        try
        {
            tasker = await initTask;
        }
        catch (OperationCanceledException)
        {
            // Keep main tasker usable even if screenshot prewarm gets canceled.
        }
        catch (Exception ex)
        {
            LoggerHelper.Warning($"截图任务执行器预热失败：{ex.Message}");
        }

        PublishInitializedScreenshotTasker(initTask, tasker, initGeneration);
    }

    private MaaInterface.MaaResourceController? GetCurrentInterfaceController()
    {
        var controllerType = ViewModel?.CurrentController
            ?? InstanceConfiguration.GetValue(ConfigurationKeys.CurrentController, MaaControllerTypes.Adb);
        return ViewModel?.GetSelectedControllerDefinition(controllerType)
            ?? MaaInterfaceActivationHelper.ResolveControllerDefinition(Interface?.Controller, controllerType,
                InstanceConfiguration.GetValue(ConfigurationKeys.CurrentControllerName, string.Empty));
    }

    private bool UseSeparateScreenshotTasker =>
        !PlatformControllerFactory.CanInitializeWithoutDevice
        // Win32 controllers must share the owner of pseudo-minimized window state.
        // A second controller can snapshot alpha=0 as the original state.
        && ViewModel?.CurrentController != MaaControllerTypes.Win32
        && InstanceConfiguration.GetValue(ConfigurationKeys.UseSeparateScreenshotTasker, true);

    private MaaTasker? GetScreenshotTasker(CancellationToken token = default)
    {
        // 关闭后不再创建新的原生截图对象；已存在的句柄由 Dispose 负责回收。
        if (_isClosed)
            return null;

        if (!UseSeparateScreenshotTasker)
        {
            // Detaching increments the generation and clears the in-flight job.
            // Doing it on every shared-controller lookup makes
            // PostScreencapPipelined discard every frame as stale.
            if (_screenshotTasker != null || _screenshotTaskerInitTask != null)
                DisposeScreenshotTasker();
            return MaaTasker;
        }

        if (ShouldRecreateScreenshotTasker())
        {
            DisposeScreenshotTasker();
        }

        if (_screenshotTasker == null && !_isClosed)
        {
            Task<MaaTasker?> initTask;
            long initGeneration;
            lock (_screenshotTaskerInitLock)
            {
                if (_screenshotTaskerInitTask == null)
                {
                    _screenshotTaskerInitGeneration = _screenshotTaskerGeneration;
                    _screenshotTaskerInitTask = InitializeScreenshotTaskerAsync(token);
                }
                initTask = _screenshotTaskerInitTask;
                initGeneration = _screenshotTaskerInitGeneration;
            }

            initTask.Wait(token);
            var tasker = initTask.Result;

            PublishInitializedScreenshotTasker(initTask, tasker, initGeneration);
        }

        return _screenshotTasker;
    }

    private void PublishInitializedScreenshotTasker(
        Task<MaaTasker?> initTask,
        MaaTasker? tasker,
        long initGeneration)
    {
        var accepted = false;
        lock (_screenshotTaskerInitLock)
        {
            if (ReferenceEquals(_screenshotTaskerInitTask, initTask))
                _screenshotTaskerInitTask = null;

            if (tasker != null
                && initGeneration == _screenshotTaskerGeneration
                && MaaTasker != null
                && !_isClosed)
            {
                _screenshotTasker ??= tasker;
                accepted = ReferenceEquals(_screenshotTasker, tasker);
            }
        }

        if (!accepted)
            QueueDetachedScreenshotTasker(tasker);
    }

    private bool ShouldRecreateScreenshotTasker()
    {
        var screenshotTasker = _screenshotTasker;
        if (screenshotTasker == null)
            return false;

        try
        {
            var controller = screenshotTasker.Controller;
            if (controller == null)
                return true;

            // 主任务仍然在线时，独立截图 tasker 断连说明实时视图链路已经单独失效，需要重建。
            if (MaaTasker?.Controller?.IsConnected == true && !controller.IsConnected)
                return true;
        }
        catch (ObjectDisposedException)
        {
            return true;
        }
        catch (Exception ex)
        {
            LoggerHelper.Warning($"检查截图任务执行器状态失败：{ex.Message}");
            return true;
        }

        return false;
    }

    private void DisposeScreenshotTasker()
    {
        DetachScreenshotTasker(requireStopped: true);
    }

    public ObservableCollection<DragItemViewModel> TasksSource { get; private set; } =
        [];
    public AutoInitDictionary AutoInitDictionary { get; } = new();
    private FocusHandler? _focusHandler;
    private TaskLoader? _taskLoader;

    private volatile AgentSession<AgentContext> _agents = new(AgentHelper.KillAllAgents);
    private MFATask.MFATaskStatus Status = MFATask.MFATaskStatus.NOT_STARTED;
    private int _stopCompletionMessageHandled;
    private const int ActionFailedLimit = 20;

    internal void OnAgentUnavailable(AgentContext context, Process? process = null)
    {
        // Capture the cancellation targets before validating the callback. A delayed
        // exit from a previous connection must never cancel a newly published run.
        var agents = _agents;
        var run = CancellationTokenSource;
        var emulator = _emulatorCancellationTokenSource;
        if (!agents.TryInvalidate(context, ctx => !ctx.Stopping
            && (process == null || ReferenceEquals(ctx.Process, process))))
            return;
        LoggerHelper.Error("Agent 通道已断开，已取消当前任务队列。");
        AddLogByKey(LangKeys.AgentStartFailed, UiLogLevel.Error, Brushes.OrangeRed, changeColor: false);
        run?.SafeCancel();
        emulator?.SafeCancel();
    }
    private int _screencapFailedCount;
    private readonly Lock _screencapLogLock = new();
    private bool _screencapAbortLogPending;
    private bool _screencapDisconnectedLogPending;
    private bool _screencapFailureLogged;
    private int _isConnecting;
    private readonly SemaphoreSlim _connectionGate = new(1, 1);
    private bool _suppressConnectionAttemptErrorToast;
    public bool IsConnecting => _isConnecting != 0;
    // 测试夹具会绕过字段初始化创建实例（RuntimeHelpers.GetUninitializedObject），此时视为空闲。
    public bool IsTaskRunActive => _taskRunGate?.IsActive == true;

    private MaaController? GetScreenshotController(bool test)
    {
        if (test && !_isClosed)
            _ = TryConnectForLiveViewAsync();

        return GetScreenshotTasker(CancellationToken.None)?.Controller;
    }

    private async Task TryConnectForLiveViewAsync()
    {
        // 实时视图探测只在连接锁空闲时运行，避免逐帧探测排队或跨越目标保存。
        if (IsTaskRunActive || !await _connectionGate.WaitAsync(0))
            return;
        Interlocked.Exchange(ref _isConnecting, 1);
        try
        {
            if (!_isClosed && !IsTaskRunActive)
                await TryConnectAsync(CancellationToken.None);
        }
        catch (OperationCanceledException)
        {
            // Live view connection probes are best-effort and may be cancelled on shutdown.
        }
        catch (Exception ex)
        {
            // A live-view refresh must never create an unobserved background exception.
            LoggerHelper.Debug($"实时画面后台连接探测失败：{ex.Message}");
        }
        finally
        {
            Interlocked.Exchange(ref _isConnecting, 0);
            _connectionGate.Release();
        }
    }

    private bool ShouldScreencapForLiveView()
    {
        return MaaTasker?.IsRunning != true && !_isClosed;
    }

    public Bitmap? GetBitmapImage(bool test = true)
    {
        var controller = GetScreenshotController(test);
        using var buffer = GetImage(controller);
        return buffer?.ToBitmap();
    }

    public Bitmap? GetLiveView(bool test = true)
    {
        var controller = GetScreenshotController(test);
        if (controller == null || !controller.IsConnected)
            return null;
        using var buffer = GetImage(controller, ShouldScreencapForLiveView());
        return buffer?.ToBitmap();
    }

    public Bitmap? GetLiveViewCached()
    {
        var controller = GetScreenshotController(false);
        if (controller == null || !controller.IsConnected)
            return null;

        using var buffer = GetImage(controller, false);
        return buffer?.ToBitmap();
    }

    public MaaJobStatus PostScreencap()
    {
        var controller = GetScreenshotController(false);

        if (controller == null)
            return MaaJobStatus.Invalid;

        if (!controller.IsConnected)
        {
            if (IsAnyScreenshotRelatedWorkRunning(controller))
            {
                return MaaJobStatus.Succeeded;
            }

            return MaaJobStatus.Invalid;
        }

        try
        {
            return controller.Screencap().Wait();
        }
        catch (Exception ex)
        {
            LoggerHelper.Warning($"提交截图任务失败：{ex.Message}");
            return MaaJobStatus.Invalid;
        }
    }

    /// <summary>
    /// 实时视图在途截图任务（流水线复用，非阻塞）。
    /// </summary>
    private MaaJob? _liveViewScreencapJob;
    private readonly Lock _liveViewScreencapJobLock = new();

    /// <summary>
    /// 流水线式提交实时视图截图：非阻塞，提交后立即返回，截图由控制器在后台执行。
    /// 若上一帧截图仍在执行则复用而不重复提交，避免任务堆积。
    /// 相比原 PostScreencap 的同步 Screencap().Wait()，定时器不再被截图耗时阻塞，
    /// 实时视图刷新率可真正由 LiveViewRefreshRate 决定。
    /// </summary>
    /// <returns>null 表示控制器不可用或截图任务器已切换；Succeeded 表示已提交或仍有正常在途截图；
    /// Failed/Invalid 表示上一帧截图失败（与 PostScreencap 的失败语义一致）。</returns>
    public MaaJobStatus? PostScreencapPipelined()
    {
        var screenshotTaskerGeneration = Volatile.Read(ref _screenshotTaskerGeneration);
        var controller = GetScreenshotController(false);
        if (controller == null)
        {
            return null;
        }

        if (!controller.IsConnected)
        {
            if (screenshotTaskerGeneration != Volatile.Read(ref _screenshotTaskerGeneration))
            {
                // The tasker was detached while resolving its controller.
                return null;
            }

            return IsAnyScreenshotRelatedWorkRunning(controller)
                ? MaaJobStatus.Succeeded
                : MaaJobStatus.Invalid;
        }

        lock (_liveViewScreencapJobLock)
        {
            if (screenshotTaskerGeneration != Volatile.Read(ref _screenshotTaskerGeneration))
            {
                // The tasker was detached while resolving its controller.
                return null;
            }

            var job = _liveViewScreencapJob;
            if (job != null)
            {
                MaaJobStatus status;
                try
                {
                    status = job.Status;
                }
                catch (ObjectDisposedException)
                {
                    // 任务器已重建，放弃旧的在途任务
                    _liveViewScreencapJob = null;
                    return MaaJobStatus.Invalid;
                }
                catch
                {
                    _liveViewScreencapJob = null;
                    return MaaJobStatus.Invalid;
                }

                if (status.IsRunning() || status.IsPending())
                {
                    // 上一帧仍在执行，保持流水线复用，不重复提交
                    return MaaJobStatus.Succeeded;
                }

                // 上一帧已结束：若失败，先向调用方上报（仅一次），随后替换为新的在途任务
                _liveViewScreencapJob = null;
                if (status is MaaJobStatus.Failed or MaaJobStatus.Invalid)
                {
                    return status;
                }
            }

            try
            {
                _liveViewScreencapJob = controller.Screencap();
                return MaaJobStatus.Succeeded;
            }
            catch (Exception ex)
            {
                LoggerHelper.Warning($"提交截图任务失败：{ex.Message}");
                _liveViewScreencapJob = null;
                return MaaJobStatus.Invalid;
            }
        }
    }

    /// <summary>
    /// 实时视图流水线清理：放弃在途截图任务。截图任务器分离时也会在代际变更下清空在途任务。
    /// </summary>
    public void ResetLiveViewScreencapJob()
    {
        lock (_liveViewScreencapJobLock)
        {
            _liveViewScreencapJob = null;
        }
    }

    public bool IsMainControllerConnected()
    {
        try
        {
            return MaaTasker?.Controller?.IsConnected == true;
        }
        catch (ObjectDisposedException)
        {
            return false;
        }
        catch (Exception ex)
        {
            LoggerHelper.Warning($"检查主控制器连接状态失败：{ex.Message}");
            return false;
        }
    }

    public void ResetLiveViewTasker()
    {
        ResetActionFailedCount();
        DisposeScreenshotTasker();
    }

    private bool IsAnyScreenshotRelatedWorkRunning(MaaController? controller)
    {
        return controller?.IsConnected == true || _screenshotTasker?.IsRunning == true || MaaTasker?.IsRunning == true;
    }

    private static bool IsControllerRunning(IMaaController? controller)
    {
        if (controller == null)
            return false;

        try
        {
            var property = controller.GetType().GetProperty("IsRunning");
            return property?.PropertyType == typeof(bool) && property.GetValue(controller) is true;
        }
        catch
        {
            return false;
        }
    }

    public MaaImageBuffer? GetLiveViewBuffer(bool test = true)
    {
        var controller = GetScreenshotController(test);
        return GetImage(controller, false);
    }

    /// <summary>
    /// 获取截图的MaaImageBuffer。调用者必须负责释放返回的 buffer。
    /// </summary>
    /// <param name="maaController">控制器实例</param>
    /// <param name="screencap">是否主动截图</param>
    /// <returns>包含截图的 MaaImageBuffer，如果失败则返回 null</returns>
    public MaaImageBuffer? GetImage(IMaaController? maaController, bool screencap = true)
    {
        if (maaController == null)
            return null;

        var buffer = new MaaImageBuffer();
        try
        {
            if (screencap)
            {
                var status = maaController.Screencap().Wait();
                if (status != MaaJobStatus.Succeeded)
                {
                    buffer.Dispose();
                    return null;
                }
            }
            if (!maaController.GetCachedImage(buffer))
            {
                buffer.Dispose();
                return null;
            }

            return buffer;
        }
        catch (Exception ex)
        {
            LoggerHelper.Warning($"获取图像失败：{ex.Message}");
            buffer.Dispose();
            return null;
        }
    }

    #endregion

    #region MaaTasker初始化

    private async Task<IMaaController?> InitializeScreenshotControllerAsync(CancellationToken token)
    {
        if (!UseSeparateScreenshotTasker)
            return MaaTasker?.Controller;

        if (Design.IsDesignMode)
            return null;

        var mainController = MaaTasker?.Controller;
        if (mainController == null)
            return null;
        _adbControllerSnapshots.TryGetValue(mainController, out var adbSnapshot);
        var controllerType = adbSnapshot != null ? MaaControllerTypes.Adb : ViewModel?.CurrentController ?? MaaControllerTypes.Adb;
        if (controllerType == MaaControllerTypes.Adb && adbSnapshot == null)
            return null;

        MaaController? controller = null;
        try
        {
            controller = await TaskManager.RunTaskAsync(() =>
            {
                token.ThrowIfCancellationRequested();
                return InitializeController(controllerType, logConfig: false, adbSnapshot, LinkOption.None);
            }, token: token, name: "截图控制器检测", catchException: true, shouldLog: false, noMessage: true);

            if (controller == null)
                return null;
            ApplyScreenshotOptions(controller, GetCurrentInterfaceController());
        }
        catch (Exception ex)
        {
            LoggerHelper.Warning($"截图控制器初始化失败：{ex.Message}");
            DisposeQuietly(controller, "截图控制器");
            return null;
        }
        try
        {
            token.ThrowIfCancellationRequested();
            var linkStatus = controller.LinkStart().Wait();
            if (linkStatus != MaaJobStatus.Succeeded)
            {
                DisposeQuietly(controller, "截图控制器");
                return null;
            }

            return controller;
        }
        catch (Exception ex)
        {
            LoggerHelper.Warning($"截图控制器连接失败：{ex.Message}");
            DisposeQuietly(controller, "截图控制器");
            return null;
        }
    }

    private async Task<MaaTasker?> InitializeScreenshotTaskerAsync(CancellationToken token)
    {
        if (!UseSeparateScreenshotTasker)
            return MaaTasker;

        if (Design.IsDesignMode)
            return null;

        var mainController = MaaTasker?.Controller;
        if (mainController == null)
            return null;
        _adbControllerSnapshots.TryGetValue(mainController, out var adbSnapshot);
        var controllerType = adbSnapshot != null ? MaaControllerTypes.Adb : ViewModel?.CurrentController ?? MaaControllerTypes.Adb;
        if (controllerType == MaaControllerTypes.Adb && adbSnapshot == null)
            return null;

        MaaResource? maaResource = null;
        try
        {
            // var currentResource = ViewModel?.CurrentResources
            //     .FirstOrDefault(c => c.Name == ViewModel?.CurrentResource);
            // var resources = currentResource?.ResolvedPath ?? currentResource?.Path ?? [];
            // resources = resources.Select(Path.GetFullPath).ToList();

            var resources = new List<string>();
            var controllerConfig = GetCurrentInterfaceController();

            if (controllerConfig?.AttachResourcePath != null)
            {
                var attachedPaths = MaaInterface.ReplacePlaceholder(controllerConfig.AttachResourcePath, AppPaths.DataRoot);
                if (attachedPaths != null)
                {
                    resources.AddRange(attachedPaths.Select(Path.GetFullPath));
                }
            }

            maaResource = await TaskManager.RunTaskAsync(() =>
            {
                token.ThrowIfCancellationRequested();
                return CreateResource(resources);
            }, token: token, name: "截图资源检测", catchException: true, shouldLog: false, noMessage: true);
        }
        catch (Exception ex)
        {
            LoggerHelper.Warning($"截图任务资源初始化失败：{ex.Message}");
            return null;
        }

        if (maaResource == null)
        {
            LoggerHelper.Warning("截图任务资源初始化结果为空。");
            return null;
        }

        MaaController? controller = null;
        try
        {
            controller = await TaskManager.RunTaskAsync(() =>
            {
                token.ThrowIfCancellationRequested();
                return InitializeController(controllerType, logConfig: false, adbSnapshot, LinkOption.None);
            }, token: token, name: "截图控制器检测", catchException: true, shouldLog: false, noMessage: true);

            if (controller == null)
            {
                LoggerHelper.Warning("截图任务控制器初始化结果为空。");
                DisposeQuietly(maaResource, "截图资源");
                return null;
            }

            ApplyScreenshotOptions(controller, GetCurrentInterfaceController());
        }
        catch (Exception ex)
        {
            LoggerHelper.Warning($"截图任务控制器初始化失败：{ex.Message}");
            DisposeQuietly(controller, "截图控制器");
            DisposeQuietly(maaResource, "截图资源");
            return null;
        }

        // Each failed attempt used to leak one native tasker, controller and resource (one worker
        // thread each). The live view retries every frame while the game is down, so a pipeline
        // restart exhausted the 4096 threads/process limit in about a minute and
        // MaaTaskerCreate aborted the whole app. Keep a reference to every native object from the
        // moment it exists, and release all of them on every failure path.
        MaaTasker? tasker = null;
        var initialized = false;
        try
        {
            token.ThrowIfCancellationRequested();

            tasker = CreateTasker(controller, maaResource);

            var linkStatus = tasker.Controller?.LinkStart().Wait();
            if (linkStatus != MaaJobStatus.Succeeded)
            {
                return null;
            }

            if (!await WaitForScreenshotFrameAsync(tasker, token))
            {
                LoggerHelper.Warning("截图控制器已连接，但首帧缓存仍为空。");
                return null;
            }

            initialized = true;
            return tasker;
        }
        catch (Exception ex)
        {
            LoggerHelper.Warning($"截图任务执行器初始化失败：{ex.Message}");
            return null;
        }
        finally
        {
            if (!initialized)
            {
                if (tasker != null)
                {
                    AgentHelper.DisposeStoppedTasker(tasker);
                }
                else
                {
                    DisposeQuietly(controller, "截图控制器");
                    DisposeQuietly(maaResource, "截图资源");
                }
            }
        }
    }

    private static MaaTasker CreateTasker(MaaController controller, MaaResource resource)
    {
        // MaaTasker registers itself in a static dictionary in its constructor. An initializer
        // exception otherwise loses the reference permanently, so GC cannot release it.
        ArgumentNullException.ThrowIfNull(controller);
        ArgumentNullException.ThrowIfNull(resource);
        MaaTasker? tasker = null;
        try
        {
            tasker = new MaaTasker
            {
                Controller = MaaController.Null,
                Resource = MaaResource.Null,
                DisposeOptions = DisposeOptions.None,
            };
            tasker.Toolkit = Toolkit;
            tasker.Global = Global;
            tasker.Resource = resource;
            tasker.Controller = controller;
            tasker.DisposeOptions = DisposeOptions.Controller | DisposeOptions.Resource;
            return tasker;
        }
        catch
        {
            // Children still belong to the caller until this factory succeeds.
            DisposeQuietly(tasker, "MaaTasker");
            throw;
        }
    }

    private static MaaResource CreateResource(IEnumerable<string> paths, Action<MaaResource>? configure = null)
    {
        var resource = new MaaResource();
        try
        {
            // Loading in MaaResource(paths)'s constructor can throw after allocating a native
            // resource. Keep the reference first, including when GPU configuration fails.
            foreach (var path in paths)
                resource.AppendBundle(path).Wait().ThrowIfNot(MaaJobStatus.Succeeded,
                    MaaJobStatusException.MaaResourceMessage, path);
            configure?.Invoke(resource);
            return resource;
        }
        catch
        {
            DisposeQuietly(resource, "MaaResource");
            throw;
        }
    }

    private static void DisposeQuietly(IDisposable? disposable, string name)
    {
        if (disposable == null)
            return;
        try
        {
            disposable.Dispose();
        }
        catch (Exception ex)
        {
            LoggerHelper.Warning($"释放{name}失败：{ex.Message}");
        }
    }

    private static async Task<bool> WaitForScreenshotFrameAsync(MaaTasker tasker, CancellationToken token)
    {
        for (var attempt = 0; attempt < 5; attempt++)
        {
            token.ThrowIfCancellationRequested();
            // LinkStart connects the controller but does not fill its image cache.
            // Request a frame before reading the cache, otherwise a new screenshot
            // controller can never finish initialization and is recreated repeatedly.
            await Task.Run(() => tasker.Controller.Screencap().Wait(), token);
            token.ThrowIfCancellationRequested();
            using (var imageBuffer = new MaaImageBuffer())
            {
                if (tasker.GetCachedImage(imageBuffer) && !imageBuffer.IsEmpty)
                    return true;
            }

            await Task.Delay(250, token);
        }

        return false;
    }

    private void ConfigureScreenshotTasker(MaaTasker tasker)
    {
        var logDir = Path.Combine(AppPaths.LogsDirectory, "log_screencap");
        // if (!Directory.Exists(logDir))
        //     Directory.CreateDirectory(logDir);
        LoggerHelper.Info("截图日志目录：" + logDir);
        tasker.Global.SetOption_LogDir(logDir);
    }

    async private Task<(MaaTasker?, bool, bool)> InitializeMaaTasker(CancellationToken token) // 添加 async 和 token
    {
        var InvalidResource = false;
        var ShouldRetry = true;
        AutoInitDictionary.Clear();
        LoggerHelper.Info(LangKeys.LoadingResources.ToLocalization());

        if (Design.IsDesignMode)
        {
            return (null, false, false);
        }
        if (!_agents.Stop())
        {
            LoggerHelper.Warning("仍有 Agent 未退出，已中止主任务执行器初始化。");
            AddLogByKey(LangKeys.AgentStartFailed, UiLogLevel.Error, Brushes.OrangeRed, changeColor: false);
            return (null, false, false);
        }

        var agents = _agents = new AgentSession<AgentContext>(AgentHelper.KillAllAgents);
        try
        {
            var preTaskExecuted = await RunPreTasksAsync(token);
            var shouldRefreshWin32Window = ViewModel is { CurrentController: MaaControllerTypes.Win32, CurrentDevice: not null }
                && !ViewModel.IsCurrentWin32WindowValid();
            if (ViewModel?.CurrentController != MaaControllerTypes.PlayCover
                && ((preTaskExecuted && ViewModel?.CurrentDevice == null) || shouldRefreshWin32Window))
            {
                await Task.Run(() => ViewModel.AutoDetectDevice(token, showToast: false), token);
            }
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            LoggerHelper.Error("执行 PI pretask 失败", ex);
            AddLog($"pretask failed: {ex.Message}", UiLogLevel.Error, Brushes.OrangeRed, changeColor: false);
            return (null, true, false);
        }
        MaaResource? maaResource = null;
        var resourceReady = false;
        try
        {
            var currentResource = ViewModel?.CurrentResources
                .FirstOrDefault(c => c.Name == ViewModel?.CurrentResource);
            // 优先使用 ResolvedPath（运行时路径），如果没有则使用 Path
            var resources = currentResource?.ResolvedPath ?? currentResource?.Path ?? [];
            resources = resources.Select(Path.GetFullPath).ToList();

            // PI v2.6.0 要求 hash 只基于 resource.path，必须在 attach_resource_path 之前校验。
            if (!string.IsNullOrWhiteSpace(currentResource?.Hash))
            {
                using var hashResource = CreateResource(resources);
                var actualHash = hashResource.Hash;
                if (!string.Equals(actualHash, currentResource.Hash, StringComparison.OrdinalIgnoreCase))
                {
                    var message = $"资源完整性校验不匹配：expected={currentResource.Hash}, actual={actualHash}";
                    LoggerHelper.Warning(message);
                    AddLog(message, UiLogLevel.Warning, Brushes.OrangeRed, changeColor: false);
                    ToastHelper.Warn(message);
                }
            }

            var controllerConfig = GetCurrentInterfaceController();

            if (controllerConfig?.AttachResourcePath != null)
            {
                var attachedPaths = MaaInterface.ReplacePlaceholder(controllerConfig.AttachResourcePath, AppPaths.DataRoot);
                if (attachedPaths != null)
                {
                    resources.AddRange(attachedPaths.Select(Path.GetFullPath));
                }
            }

            LoggerHelper.Info($"资源路径：{string.Join(",", resources)}");


            await TaskManager.RunTaskAsync(() =>
            {
                token.ThrowIfCancellationRequested();
                maaResource = CreateResource(resources, resource =>
                    Instances.PerformanceUserControlModel.ChangeGpuOption(resource, Instances.PerformanceUserControlModel.GpuOption));
            }, token: token, name: "资源检测", catchException: true, shouldLog: false, handleError: exception =>
            {
                HandleInitializationError(exception, LangKeys.LoadResourcesFailed.ToLocalization(), LangKeys.LoadResourcesFailedDetail.ToLocalization());
                AddLog(LangKeys.LoadResourcesFailed.ToLocalization(), UiLogLevel.Error, Brushes.OrangeRed, changeColor: false);
                InvalidResource = true;
                throw exception;
            });
            LoggerHelper.Info(
                $"GPU acceleration: {(Instances.PerformanceUserControlModel.GpuOption.IsDirectML ? Instances.PerformanceUserControlModel.GpuOption.Adapter.AdapterName : Instances.PerformanceUserControlModel.GpuOption.Device.ToString())}{(Instances.PerformanceUserControlModel.GpuOption.IsDirectML ? $",Adapter Id: {Instances.PerformanceUserControlModel.GpuOption.Adapter.AdapterId}" : "")}");

            resourceReady = true;
        }
        catch (OperationCanceledException)
        {
            ShouldRetry = false;
            LoggerHelper.Warning("资源加载已取消。");
            return (null, InvalidResource, ShouldRetry);
        }
        catch (MaaJobStatusException ex)
        {
            ShouldRetry = false;
            TelemetryService.RecordTaskFailure(InstanceId, "resource_initialization_failed", "resource_load", ex);
            return (null, InvalidResource, ShouldRetry);
        }
        catch (Exception e)
        {
            ShouldRetry = false;
            LoggerHelper.Error("资源初始化失败", e);
            TelemetryService.RecordTaskFailure(InstanceId, "resource_initialization_failed", "resource_load", e);
            return (null, InvalidResource, ShouldRetry);
        }
        finally
        {
            if (!resourceReady)
                AgentHelper.TryDispose(maaResource, "MaaResource");
        }

        MaaController? controller = null;
        var controllerReady = false;
        try
        {
            controller = await TaskManager.RunTaskAsync(() =>
            {
                token.ThrowIfCancellationRequested();
                return InitializeController(ViewModel?.CurrentController ?? MaaControllerTypes.Adb, logConfig: true, link: LinkOption.None);
            }, token: token, name: "控制器检测", catchException: true, shouldLog: false, handleError: exception => HandleInitializationError(exception,
                LangKeys.ConnectingEmulatorOrWindow.ToLocalization()
                    .FormatWith((ViewModel?.CurrentController ?? MaaControllerTypes.Adb) == MaaControllerTypes.Adb
                        ? LangKeys.Emulator.ToLocalization()
                        : LangKeys.Window.ToLocalization()), true,
                LangKeys.InitControllerFailed.ToLocalization(),
                showToast: !_suppressConnectionAttemptErrorToast));

            if (controller == null)
            {
                LoggerHelper.Warning("控制器初始化结果为空，已中止本次连接尝试。");
                TelemetryService.RecordTaskFailure(InstanceId, "controller_initialization_failed", "controller", "null_result");
                return (null, InvalidResource, ShouldRetry);
            }

            ApplyScreenshotOptions(controller, GetCurrentInterfaceController());
            controllerReady = true;
        }
        catch (OperationCanceledException)
        {
            LoggerHelper.Warning("控制器初始化已取消。");
            return (null, InvalidResource, ShouldRetry);
        }
        catch (MaaException ex)
        {
            TelemetryService.RecordTaskFailure(InstanceId, "controller_initialization_failed", "controller", ex);
            return (null, InvalidResource, ShouldRetry); // 控制器异常可以重试
        }
        catch (Exception e)
        {
            LoggerHelper.Error("控制器初始化失败", e);
            TelemetryService.RecordTaskFailure(InstanceId, "controller_initialization_failed", "controller", e);
            return (null, InvalidResource, ShouldRetry); // 控制器错误可以重试
        }
        finally
        {
            if (!controllerReady)
            {
                if (!ReferenceEquals(controller, MaaController.Null))
                    AgentHelper.TryDispose(controller, "MaaController");
                AgentHelper.TryDispose(maaResource, "MaaResource");
            }
        }

        MaaTasker? tasker = null;
        Task? pendingLink = null;
        var initialized = false;
        try
        {
            token.ThrowIfCancellationRequested();
            tasker = CreateTasker(controller!, maaResource!);
            token.ThrowIfCancellationRequested();

            // The controller is private until the link succeeds. A canceled wait can
            // release the connection gate while the old native call finishes on its own.
            var link = Task.Run(() => tasker.Controller?.LinkStart().Wait());
            MaaJobStatus? linkStatus;
            try
            {
                linkStatus = await link.WaitAsync(TaskRunStopTimeout, token);
            }
            catch (TimeoutException ex)
            {
                pendingLink = link;
                LoggerHelper.Warning($"等待控制器连接超时：{ex.Message}");
                TelemetryService.RecordTaskFailure(InstanceId, "controller_link_start_failed", "controller", "timeout");
                return (null, InvalidResource, false);
            }
            catch (OperationCanceledException)
            {
                pendingLink = link;
                throw;
            }
            catch (Exception ex)
            {
                TelemetryService.RecordTaskFailure(InstanceId, "controller_link_start_failed", "controller", ex);
                throw;
            }

            if (token.IsCancellationRequested || linkStatus != MaaJobStatus.Succeeded)
            {
                token.ThrowIfCancellationRequested();
                LoggerHelper.Warning($"控制器 LinkStart 失败：状态={linkStatus}");
                TelemetryService.RecordTaskFailure(InstanceId, "controller_link_start_failed", "controller", linkStatus.ToString());
                return (null, InvalidResource, ShouldRetry);
            }

            tasker.Releasing += (_, _) =>
            {
                tasker.Callback -= HandleCallBack;
            };

            try
            {
                var tempMFADir = AppPaths.TempMfaDirectory;
                if (Directory.Exists(tempMFADir))
                    Directory.Delete(tempMFADir, true);

                var tempMaaDir = AppPaths.TempMaaFwDirectory;
                if (Directory.Exists(tempMaaDir))
                    Directory.Delete(tempMaaDir, true);

                var tempResDir = AppPaths.TempResourceDirectory;
                if (Directory.Exists(tempResDir))
                    Directory.Delete(tempResDir, true);
            }
            catch (Exception e)
            {
                LoggerHelper.Error($"清理临时目录失败：reason={e.Message}", e);
            }

            // 获取代理配置并启动 Agent（支持多 Agent）
            var agentConfigs = Interface?.Agent;
            if (AgentHelper.HasAgentConfigs(agentConfigs))
            {
                try
                {
                    await AgentHelper.StartAgentsAsync(tasker, agentConfigs!, InstanceConfiguration, this, agents, token);
                    if (!agents.TryActivate(ctx => !ctx.Stopping && ctx.Process is not { HasExited: true }))
                        throw new InvalidOperationException("Agent 在主任务执行器初始化期间退出。");
                }
                catch (OperationCanceledException)
                {
                    LoggerHelper.Info("用户已取消 Agent 初始化。");
                    throw;
                }
                catch (Exception ex)
                {
                    AddLogByKey(LangKeys.AgentStartFailed, UiLogLevel.Error, Brushes.OrangeRed, changeColor: false);
                    LoggerHelper.Error($"启动 Agent 失败：reason={ex.Message}", ex);
                    var isNullReference = ex is NullReferenceException
                        || ex.Message.Contains("Object reference not set to an instance of an object.", StringComparison.OrdinalIgnoreCase);
                    if (isNullReference)
                        ToastHelper.Error(LangKeys.AgentStartFailed.ToLocalization());
                    else
                        ToastHelper.Error(LangKeys.AgentStartFailed.ToLocalization(), ex.Message);
                    ShouldRetry = false;
                    TelemetryService.RecordTaskFailure(InstanceId, "agent_start_failed", "agent", ex);
                    return (null, InvalidResource, ShouldRetry);
                }
            }

            RegisterCustomRecognitionsAndActions(tasker);
            //  tasker.Utility.SetOption_Recording(ConfigurationManager.Maa.GetValue(ConfigurationKeys.Recording, false));
            tasker.Global.SetOption_SaveDraw(ConfigurationManager.Maa.GetValue(ConfigurationKeys.SaveDraw, false));
            tasker.Global.SetOption(GlobalOption.SaveOnError, ConfigurationManager.Maa.GetValue(ConfigurationKeys.SaveOnError, true));
            tasker.Global.SetOption_DebugMode(ConfigurationManager.Maa.GetValue(ConfigurationKeys.ShowHitDraw, false));
            LoggerHelper.Info("MaaFW 调试模式：" + ConfigurationManager.Maa.GetValue(ConfigurationKeys.ShowHitDraw, false));
            // The Android native task runner invokes node callbacks while its action
            // lock is held. Crossing that callback into Mono can suspend the Avalonia
            // process before StartApp/touch reaches the controller, even when the
            // managed handler immediately queues its work. Android gets task state
            // from the queued MaaJob and video from the Shizuku display backend, so it
            // must not subscribe to this synchronous native callback stream.
            if (!OperatingSystem.IsAndroid())
                tasker.Callback += HandleCallBack;
            ResetScreencapFailureLogFlags();
            token.ThrowIfCancellationRequested();
            initialized = true;
            return (tasker, InvalidResource, ShouldRetry);
        }
        catch (OperationCanceledException)
        {
            LoggerHelper.Warning("任务执行器初始化已取消。");
            return (null, InvalidResource, ShouldRetry);
        }
        catch (MaaException ex)
        {
            TelemetryService.RecordTaskFailure(InstanceId, "tasker_initialization_failed", "tasker", ex);
            return (null, InvalidResource, ShouldRetry);
        }
        catch (Exception e)
        {
            LoggerHelper.Error("任务执行器初始化失败", e);
            TelemetryService.RecordTaskFailure(InstanceId, "tasker_initialization_failed", "tasker", e);
            return (null, InvalidResource, ShouldRetry);
        }
        finally
        {
            if (!initialized)
            {
                if (tasker != null)
                {
                    DisposeFailedMainTasker(tasker, pendingLink);
                }
                else
                {
                    if (!ReferenceEquals(controller, MaaController.Null))
                        AgentHelper.TryDispose(controller, "MaaController");
                    if (!ReferenceEquals(maaResource, MaaResource.Null))
                        AgentHelper.TryDispose(maaResource, "MaaResource");
                }
            }
        }
    }

    private void DisposeFailedMainTasker(MaaTasker tasker, Task? pendingLink = null)
    {
        lock (_mainTaskerInitLock)
        {
            _agents.Detach();
            _retiringSession = CreateMainSession(tasker, _agents, pendingLink);
            if (pendingLink != null)
                _ = _retiringSession.RetireAsync();
            else
                DrainMainSession();
        }
    }

    private MainTaskerSession<MaaTasker> CreateMainSession(MaaTasker tasker,
        AgentSession<AgentContext> agents, Task? pendingLink = null) => new(tasker,
        static current =>
        {
            try
            {
                if (current.IsRunning && !current.IsStopping)
                    current.Stop().Wait();
                return !current.IsStopping && !current.IsRunning;
            }
            catch (Exception ex)
            {
                LoggerHelper.Warning($"停止 MaaTasker 失败：{ex.Message}");
                return false;
            }
        },
        stopped =>
        {
            agents.Stop();
            AgentHelper.DisposeStoppedTasker(stopped);
        }, pendingLink);

    // The worker retains the Agent list until completion. Do not start another handshake
    // or dispose the native handles on a timeout, even during a forced disconnect.
    private bool DrainMainSession()
    {
        if (_retiringSession == null)
            return _agents.Stop();

        var retirement = _retiringSession.RetireAsync();
        try
        {
            if (!retirement.Wait(TimeSpan.FromSeconds(5)) || !retirement.Result)
            {
                LoggerHelper.Warning("旧任务执行器尚未安全停止，已阻止重新连接。");
                return false;
            }
        }
        catch (Exception ex)
        {
            LoggerHelper.Warning($"回收 MaaTasker 失败：{ex.GetBaseException().Message}");
            return false;
        }
        _retiringSession = null;
        // Retry residual processes without touching the disposed tasker.
        return _agents.Stop();
    }

// public void HandleControllerCallBack(object? sender, MaaCallbackEventArgs args)
// {
//     var message = args.Message;
//     if (message == MaaMsg.Controller.Action.Failed)
//     {
//         HandleScreencapFailure(true);
//     }
// }

    public void HandleCallBack(object? sender, MaaCallbackEventArgs args)
    {
        if (OperatingSystem.IsAndroid())
        {
            // MaaFramework invokes callbacks synchronously while some native action
            // locks are still held. Keep the Android native callback boundary free of
            // UI, telemetry, and reverse Tasker calls; otherwise Action.Starting can
            // deadlock the task thread and eventually ANR the Avalonia main thread.
            // MaaCallbackEventArgs owns managed strings, so copying it is sufficient.
            var copiedArgs = new MaaCallbackEventArgs(args.Message, args.Details, args.HandleType);
            var copiedSender = sender is MaaTasker ? sender : MaaTasker;
            _ = Task.Run(() =>
            {
                try
                {
                    HandleCallBackCore(copiedSender, copiedArgs);
                }
                catch (Exception ex)
                {
                    LoggerHelper.Warning($"处理 Android MaaFramework 回调时发生错误：{ex.Message}");
                }
            });
            return;
        }

        HandleCallBackCore(sender, args);
    }

    private void HandleCallBackCore(object? sender, MaaCallbackEventArgs args)
    {
        JObject jObject;
        try
        {
            jObject = JObject.Parse(args.Details);
        }
        catch
        {
            jObject = new JObject();
        }

        // 占位任务是 MFAA 自己的调度手段，不进遥测、识别回显与 focus 处理。
        if (IsQueueHoldCallback(jObject))
            return;

        var callbackName = jObject["name"]?.ToString() ?? string.Empty;
        var shouldTraceNodeEvent = ShouldTraceNodeEvent(jObject, args.Message);
        if (CancellationTokenSource?.IsCancellationRequested != true
            && (shouldTraceNodeEvent || args.Message.Equals("Node.PipelineNode.Starting", StringComparison.Ordinal)))
        {
            TelemetryService.RecordNodeEvent(InstanceId, args.Message, args.Details, shouldTraceNodeEvent);
        }

        var showHitDraw = Instances.GameSettingsUserControlModel.ShowHitDraw;
        var hasFocus = jObject["focus"] is
            { Type: not JTokenType.Null and not JTokenType.Undefined };
        MaaTasker? tasker = sender as MaaTasker;
        if ((showHitDraw || hasFocus) && tasker == null)
        {
            // MaaContext.Tasker is a native reverse lookup. During Action.Starting,
            // MaaFramework still owns the action lock, so performing that lookup from
            // its callback re-enters the tasker and deadlocks before the controller
            // receives StartApp/touch calls. The processor already owns the exact
            // tasker for this run; use that managed reference instead.
            tasker = MaaTasker;
        }

        if (tasker != null && showHitDraw)
        {
            var name = jObject["name"]?.ToString() ?? string.Empty;
            if (args.Message.StartsWith(MaaMsg.Node.Recognition.Succeeded) || args.Message.StartsWith(MaaMsg.Node.Action.Succeeded))
            {
                if (jObject["reco_id"] != null)
                {
                    var recoId = Convert.ToInt64(jObject["reco_id"]?.ToString() ?? string.Empty);
                    if (recoId > 0)
                    {
                        Bitmap? bitmapToSet = null;
                        global::Avalonia.Rect? drawRect = null;
                        try
                        {
                            //使用 using 确保资源正确释放
                            using var rect = new MaaRectBuffer();
                            var imageBuffer = new MaaImageBuffer();
                            using var imageListBuffer = new MaaImageListBuffer();
                            tasker.GetRecognitionDetail(recoId, out string node,
                                out var algorithm,
                                out var hit,
                                rect,
                                out var detailJson,
                                imageBuffer, imageListBuffer);
                            var bitmap = imageBuffer.ToBitmap();
                            if (bitmap != null)
                            {
                                if (hit)
                                {
                                    drawRect = new global::Avalonia.Rect(rect.X, rect.Y, rect.Width, rect.Height);
                                }
                                bitmapToSet = bitmap;
                            }
                        }
                        catch (Exception ex)
                        {
                            LoggerHelper.Warning($"处理回调识别信息时发生错误：{ex.Message}");
                            bitmapToSet?.Dispose();
                            bitmapToSet = null;
                        }


                        if (bitmapToSet != null)
                        {
                            var finalBitmap = bitmapToSet;
                            var finalDrawRect = drawRect;
                            DispatcherHelper.PostOnMainThread(() =>
                            {
                                if (MaaProcessorManager.Instance.Current == this)
                                {
                                    var imageToSet = finalBitmap;
                                    if (finalDrawRect.HasValue)
                                    {
                                        var newBitmap = finalBitmap.DrawRectangle(finalDrawRect.Value, Brushes.LightGreen, 1.5f);
                                        // 如果 DrawRectangle 返回了新的 Bitmap，释放原始的
                                        if (!ReferenceEquals(newBitmap, finalBitmap))
                                        {
                                            finalBitmap.Dispose();
                                        }
                                        imageToSet = newBitmap;
                                    }

                                    // 释放旧的截图
                                    var oldImage = Instances.ScreenshotViewModel.ScreenshotImage;
                                    Instances.ScreenshotViewModel.ScreenshotImage = imageToSet;
                                    Instances.ScreenshotViewModel.TaskName = name;
                                    oldImage?.Dispose();
                                }
                                else
                                {
                                    finalBitmap.Dispose();
                                }
                            });
                        }
                    }
                }

                if (jObject["action_id"] != null)
                {
                    var actionId = Convert.ToInt64(jObject["action_id"]?.ToString() ?? string.Empty);
                    if (actionId > 0)
                    {
                        Bitmap? bitmapToSet = null;
                        global::Avalonia.Rect? drawRect = null;
                        try
                        {
                            // 使用 using 确保资源正确释放
                            using var rect = new MaaRectBuffer();
                            using var imageBuffer = new MaaImageBuffer();
                            tasker.GetCachedImage(imageBuffer);
                            var bitmap = imageBuffer.ToBitmap();
                            tasker.GetActionDetail(actionId, out _, out _, rect, out var isSucceeded, out _);
                            if (bitmap != null)
                            {
                                if (isSucceeded)
                                {
                                    drawRect = new global::Avalonia.Rect(rect.X, rect.Y, rect.Width, rect.Height);
                                }
                                bitmapToSet = bitmap;
                            }
                        }
                        catch (Exception ex)
                        {
                            LoggerHelper.Warning($"处理回调动作信息时发生错误：{ex.Message}");
                            bitmapToSet?.Dispose();
                            bitmapToSet = null;
                        }


                        if (bitmapToSet != null)
                        {
                            var finalBitmap = bitmapToSet;
                            var finalDrawRect = drawRect;
                            DispatcherHelper.PostOnMainThread(() =>
                            {
                                if (MaaProcessorManager.Instance.Current == this)
                                {
                                    var imageToSet = finalBitmap;
                                    if (finalDrawRect.HasValue)
                                    {
                                        var newBitmap = finalBitmap.DrawRectangle(finalDrawRect.Value, Brushes.LightGreen, 1.5f);
                                        // 如果 DrawRectangle 返回了新的 Bitmap，释放原始的
                                        if (!ReferenceEquals(newBitmap, finalBitmap))
                                        {
                                            finalBitmap.Dispose();
                                        }
                                        imageToSet = newBitmap;
                                    }

                                    // 释放旧的截图
                                    var oldImage = Instances.ScreenshotViewModel.ScreenshotImage;
                                    Instances.ScreenshotViewModel.ScreenshotImage = imageToSet;
                                    Instances.ScreenshotViewModel.TaskName = name;
                                    oldImage?.Dispose();
                                }
                                else
                                {
                                    finalBitmap.Dispose();
                                }
                            });
                        }
                    }
                }
            }
        }

        // MaaFramework includes `focus: null` in ordinary node callbacks. Treating
        // the mere presence of that field as an active focus makes Action.Starting
        // call back into GetCachedImage while the native action lock is held. The
        // Android tasker then deadlocks before StartApp reaches the controller.
        if (hasFocus)
        {
            _focusHandler ??= new FocusHandler(AutoInitDictionary, ViewModel!);
            _focusHandler.UpdateDictionary(AutoInitDictionary);

            // 获取当前截图用于新协议 {image} 占位符替换
            // 优先通过 GetRecognitionDetail 获取识别结果图片，失败后 fallback 到 GetCachedImage
            MaaImageBuffer? focusImageBuffer = null;
            if (tasker != null)
            {
                try
                {
                    // 先尝试通过 reco_id 获取识别结果图片
                    var recoIdToken = jObject["reco_id"];
                    if (recoIdToken != null)
                    {
                        var recoId = Convert.ToInt64(recoIdToken.ToString());
                        if (recoId > 0)
                        {
                            try
                            {
                                focusImageBuffer = new MaaImageBuffer();
                                using var imageListBuffer = new MaaImageListBuffer();
                                using var rect = new MaaRectBuffer();
                                var recoSuccess = tasker.GetRecognitionDetail(recoId, out _, out _, out _, rect, out _, focusImageBuffer, imageListBuffer);
                                if (!recoSuccess || focusImageBuffer.IsInvalid || focusImageBuffer.IsEmpty)
                                {
                                    focusImageBuffer.Dispose();
                                    focusImageBuffer = null;
                                }
                            }
                            catch (Exception ex)
                            {
                                LoggerHelper.Warning($"处理回调焦点识别详情时发生错误：{ex.Message}");
                                focusImageBuffer?.Dispose();
                                focusImageBuffer = null;
                            }
                        }
                    }

                    // fallback: 如果识别结果图片获取失败，使用 GetCachedImage
                    if (focusImageBuffer == null)
                    {
                        focusImageBuffer = new MaaImageBuffer();
                        if (!tasker.GetCachedImage(focusImageBuffer))
                        {
                            focusImageBuffer.Dispose();
                            focusImageBuffer = null;
                        }
                    }
                }
                catch (Exception ex)
                {
                    LoggerHelper.Warning($"处理回调焦点图像时发生错误：{ex.Message}");
                    focusImageBuffer?.Dispose();
                    focusImageBuffer = null;
                }
            }

            try
            {
                _focusHandler.DisplayFocus(jObject, args.Message, args.Details, focusImageBuffer);
            }
            finally
            {
                focusImageBuffer?.Dispose();
            }
        }
    }

    private void HandleInitializationError(Exception e,
        string message,
        bool hasWarning = false,
        string waringMessage = "",
        bool showToast = true)
    {
        if (showToast)
            ToastHelper.Error(message);
        if (hasWarning)
            LoggerHelper.Warning(waringMessage);
        LoggerHelper.Error($"初始化控制器失败：message={message}, reason={e.Message}", e);
    }

    private void HandleInitializationError(Exception e,
        string title,
        string message,
        bool hasWarning = false,
        string waringMessage = "",
        bool showToast = true)
    {
        if (showToast)
            ToastHelper.Error(title, message);
        if (hasWarning)
            LoggerHelper.Warning(waringMessage);
        LoggerHelper.Error($"初始化控制器失败：title={title}, message={message}, reason={e.Message}", e);
    }

    /// <param name="link">
    /// Connection and screenshot paths pass <see cref="LinkOption.None"/> and link explicitly afterwards.
    /// With <see cref="LinkOption.Start"/> the binding links inside the constructor and throws
    /// after the native handle exists, so a failed link leaks a controller (and its worker thread)
    /// that the caller can never dispose.
    /// </param>
    private MaaController InitializeController(MaaControllerTypes controllerType, bool logConfig, AdbControllerSnapshot? adbSnapshot = null, LinkOption? link = null)
    {
        ConnectToMAA(logConfig);

        var platformController = PlatformControllerFactory.TryCreate(controllerType);
        if (platformController != null)
        {
            if (logConfig)
                LoggerHelper.Info($"当前平台已接管控制器：{platformController.GetType().Name}");
            return platformController;
        }

        // 对于 Win32 和 Gamepad 控制器，检查管理员权限
        if (OperatingSystem.IsWindows() && (controllerType == MaaControllerTypes.Win32 || controllerType == MaaControllerTypes.Gamepad))
        {
            if (!CheckTargetProcessAdminPermission())
            {
                throw new MaaException("目标进程以管理员权限运行，需要以管理员身份运行本程序");
            }
        }

        switch (controllerType)
        {
            case MaaControllerTypes.Adb:
                adbSnapshot ??= AdbControllerSnapshot.Capture(Config.AdbDevice);
                if (logConfig)
                {
                    LoggerHelper.Info($"设备名称：{Config.AdbDevice.Name}");
                    LoggerHelper.Info($"ADB 路径：{adbSnapshot.AdbPath}");
                    LoggerHelper.Info($"ADB 序列号：{adbSnapshot.AdbSerial}");
                    LoggerHelper.Info($"截图模式：{adbSnapshot.ScreenCap}");
                    LoggerHelper.Info($"输入模式：{adbSnapshot.Input}");
                    LoggerHelper.Info($"控制器配置：{adbSnapshot.Config}");
                }

                var adbController = new MaaAdbController(
                    adbSnapshot.AdbPath,
                    adbSnapshot.AdbSerial,
                    adbSnapshot.ScreenCap, adbSnapshot.Input,
                    adbSnapshot.Config,
                    Path.Combine(AppPaths.InstallRoot, "libs", "MaaAgentBinary"),
                    link ?? LinkOption.Start
                );
                _adbControllerSnapshots.Add(adbController, adbSnapshot);
                return adbController;

            case MaaControllerTypes.PlayCover:
                if (logConfig)
                {
                    LoggerHelper.Info($"PlayCover 地址：{Config.PlayCover.PlayCoverAddress}");
                    LoggerHelper.Info($"PlayCover BundleId：{Config.PlayCover.UUID}");
                }

                return new MaaPlayCoverController(Config.PlayCover.PlayCoverAddress, Config.PlayCover.UUID, link ?? LinkOption.Start);

            case MaaControllerTypes.MacOS:
                if (logConfig)
                {
                    LoggerHelper.Info("当前控制器类型：MacOS");
                    LoggerHelper.Info($"窗口名称：{Config.MacOSWindow.Name}");
                    LoggerHelper.Info($"窗口 ID：{Config.MacOSWindow.WindowId}");
                    LoggerHelper.Info($"截图模式：{Config.MacOSWindow.ScreenCap}");
                    LoggerHelper.Info($"输入模式：{Config.MacOSWindow.Input}");
                }

                return new MaaMacOSController(
                    Config.MacOSWindow.WindowId,
                    Config.MacOSWindow.ScreenCap,
                    Config.MacOSWindow.Input,
                    link ?? Config.MacOSWindow.Link,
                    Config.MacOSWindow.Check);

            case MaaControllerTypes.WlRoots:
                if (logConfig)
                {
                    LoggerHelper.Info("当前控制器类型：WlRoots");
                    LoggerHelper.Info($"Wayland Socket：{Config.WlRoots.SocketPath}");
                    LoggerHelper.Info($"使用 Win32 VK 键码：{Config.WlRoots.UseWin32VirtualKeyCodes}");
                }

                return new MaaWlRootsController(
                    Config.WlRoots.SocketPath,
                    Config.WlRoots.UseWin32VirtualKeyCodes,
                    link ?? Config.WlRoots.Link,
                    Config.WlRoots.Check);

            case MaaControllerTypes.Gamepad:
                if (logConfig)
                {
                    LoggerHelper.Info("当前控制器类型：Gamepad");
                    LoggerHelper.Info($"窗口名称：{Config.DesktopWindow.Name}");
                    LoggerHelper.Info($"窗口句柄：{Config.DesktopWindow.HWnd}");
                    LoggerHelper.Info($"截图模式：{Config.Gamepad.ScreenCap}");
                    LoggerHelper.Info($"手柄类型：{Config.Gamepad.Type}");
                }

                return new MaaGamepadController(Config.DesktopWindow.HWnd, Config.Gamepad.Type,
                    Config.Gamepad.ScreenCap, link ?? Config.DesktopWindow.Link, Config.DesktopWindow.Check);

            case MaaControllerTypes.Win32:
            default:
                if (logConfig)
                {
                    LoggerHelper.Info($"窗口名称：{Config.DesktopWindow.Name}");
                    LoggerHelper.Info($"窗口句柄：{Config.DesktopWindow.HWnd}");
                    LoggerHelper.Info($"截图模式：{Config.DesktopWindow.ScreenCap}");
                    LoggerHelper.Info($"鼠标输入：{Config.DesktopWindow.Mouse}");
                    LoggerHelper.Info($"键盘输入：{Config.DesktopWindow.KeyBoard}");
                    LoggerHelper.Info($"连接方式：{Config.DesktopWindow.Link}");
                    LoggerHelper.Info($"检查方式：{Config.DesktopWindow.Check}");
                }

                return new MaaWin32Controller(
                    Config.DesktopWindow.HWnd,
                    Config.DesktopWindow.ScreenCap, Config.DesktopWindow.Mouse, Config.DesktopWindow.KeyBoard,
                    link ?? Config.DesktopWindow.Link,
                    Config.DesktopWindow.Check);
        }
    }


    public static bool CheckInterface(out string Name, out string NameFallBack, out string Version, out string CustomTitle, out string CustomTitleFallBack)
    {
        // 支持 interface.json 和 interface.jsonc
        if (GetInterfaceFilePath() == null)
        {
            LoggerHelper.Info("未找到界面资源定义文件，准备生成默认 interface.json");
            Interface = new MaaInterface
            {
                Version = "1.0",
                Name = "Debug",
                Task = [],
                GlobalOption = ["测试"],
                Setting =
                [
                    new MaaInterface.MaaInterfaceSetting
                    {
                        Name = "default_setting",
                        Label = "默认设置",
                        Description = "全局设置示例",
                        DefaultExpand = true,
                        Option = ["测试"]
                    }
                ],
                Resource =
                [
                    new MaaInterface.MaaInterfaceResource()
                    {
                        Name = "默认",
                        Path =
                        [
                            "{PROJECT_DIR}/resource/base",
                        ],
                    },
                ],
                Option = new Dictionary<string, MaaInterface.MaaInterfaceOption>
                {
                    {
                        "测试", new MaaInterface.MaaInterfaceOption()
                        {
                            Cases =
                            [

                                new MaaInterface.MaaInterfaceOptionCase
                                {
                                    Name = "测试1",
                                    PipelineOverride = new Dictionary<string, JToken>()
                                },
                                new MaaInterface.MaaInterfaceOptionCase
                                {
                                    Name = "测试2",
                                    PipelineOverride = new Dictionary<string, JToken>()
                                }
                            ]
                        }
                    }
                }
            };
            string resourceDir = Path.Combine(AppPaths.ResourceDirectory, "base");
            if (!Directory.Exists(resourceDir))
                Directory.CreateDirectory(resourceDir);
            JsonHelper.SaveJson(AppPaths.InterfaceJsonPath,
                Interface, new MaaInterfaceSelectAdvancedConverter(true), new MaaInterfaceSelectOptionConverter(true));
            Name = Interface?.Label ?? string.Empty;
            NameFallBack = Interface?.Name ?? string.Empty;
            Version = Interface?.Version ?? string.Empty;
            CustomTitle = Interface?.Title ?? string.Empty;
            CustomTitleFallBack = Interface?.CustomTitle ?? string.Empty;
            return true;
        }
        Name = string.Empty;
        Version = string.Empty;
        CustomTitle = string.Empty;
        NameFallBack = string.Empty;
        CustomTitleFallBack = string.Empty;
        return false;
    }

// 防止 interface 加载失败时 Toast 重复显示
    private static bool _interfaceLoadErrorShown = false;

    /// <summary>
    /// 在 UI 和实例初始化期间并行预加载 interface。此阶段只读取和解析数据，
    /// 不设置 Interface，避免从后台线程触发语言及 UI 刷新。
    /// </summary>
    public static void StartInterfacePreload()
    {
        lock (InterfacePreloadLock)
        {
            if (Interface != null || _interfacePreloadTask != null)
            {
                return;
            }

            var interfacePath = GetInterfaceFilePath();
            if (interfacePath == null)
            {
                return;
            }

            _interfacePreloadTask = Task.Run(() =>
            {
                var stopwatch = Stopwatch.StartNew();
                var result = LoadMaaInterfaceRecursive(interfacePath);
                LoggerHelper.Info($"[Interface] 预加载完成，耗时 {stopwatch.ElapsedMilliseconds} ms");
                return result;
            });
        }
    }

    private static int? GetPreloadedInterfaceVersion()
    {
        if (Interface != null)
        {
            return Interface.InterfaceVersion;
        }

        StartInterfacePreload();

        Task<MaaInterface>? preloadTask;
        lock (InterfacePreloadLock)
        {
            preloadTask = _interfacePreloadTask;
        }

        if (preloadTask == null)
        {
            return null;
        }

        try
        {
            return preloadTask.GetAwaiter().GetResult().InterfaceVersion;
        }
        catch
        {
            // ReadInterface 会在管理器构造完成后统一记录并展示解析错误。
            // 此处等待任务也确保预加载异常已被观察，不会落到终结器线程。
            return null;
        }
    }

    public static (string Key, string Fallback, string Version, string CustomTitle, string CustomFallback) ReadInterface()
    {
        if (Interface != null)
        {
            return (Interface.Label ?? string.Empty, Interface.Name ?? string.Empty, Interface.Version ?? string.Empty,
                Interface.Title ?? string.Empty, Interface.CustomTitle ?? string.Empty);
        }

        if (CheckInterface(out string name, out string back, out string version, out string customTitle, out var fallBack))
        {
            return (name, back, version, customTitle, fallBack);
        }

        var interfacePath = GetInterfaceFilePath() ?? AppPaths.InterfaceJsonPath;
        var interfaceFileName = Path.GetFileName(interfacePath);
        var defaultValue = new MaaInterface();

        try
        {
            Task<MaaInterface>? preloadTask;
            lock (InterfacePreloadLock)
            {
                preloadTask = _interfacePreloadTask;
            }

            // 优先复用启动阶段的预加载结果；非标准启动流程仍同步加载。
            Interface = preloadTask?.GetAwaiter().GetResult() ?? LoadMaaInterfaceRecursive(interfacePath);
        }
        catch (Exception ex)
        {
            Interface = defaultValue;
            var error = "";
            LoggerHelper.Error($"加载界面资源定义失败：file={interfaceFileName}, reason={ex.Message}", ex);

            try
            {
                if (File.Exists(interfacePath))
                {
                    var content = File.ReadAllText(interfacePath);
                    // 使用 JsonLoadSettings 忽略注释，支持 JSONC 格式
                    var @interface = JObject.Parse(content, JsoncLoadSettings);
                    if (@interface != null)
                    {
                        defaultValue.MFAMinVersion = @interface["mfa_min_version"]?.ToString();
                        defaultValue.MFAMaxVersion = @interface["mfa_max_version"]?.ToString();
                        defaultValue.CustomTitle = @interface["custom_title"]?.ToString();
                        defaultValue.Title = @interface["title"]?.ToString();
                        defaultValue.Name = @interface["name"]?.ToString();
                        defaultValue.Url = @interface["url"]?.ToString();
                        defaultValue.Github = @interface["github"]?.ToString();
                    }
                }
                // 在 UI 层面显示 Toast 错误提示（只显示一次）
                if (!_interfaceLoadErrorShown)
                {
                    _interfaceLoadErrorShown = true;
                    error = LangKeys.FileLoadFailed.ToLocalizationFormatted(false, interfaceFileName);
                    var errorDetail = LangKeys.FileLoadFailedDetail.ToLocalizationFormatted(false, interfaceFileName);
                    // 延迟添加 UI 日志，确保 TaskQueueViewModel 已初始化
                    foreach (var processor in Processors)
                    {
                        processor.ViewModel?.AddLog($"error:{error}", (IBrush?)null);
                    }
                    ToastHelper.Error(error, errorDetail, duration: 15);
                }
            }
            catch (Exception e)
            {
                LoggerHelper.Error($"加载界面资源定义失败：file={interfaceFileName}, reason={e.Message}", e);
                // 即使解析失败也显示 Toast 错误提示（只显示一次）
                if (!_interfaceLoadErrorShown)
                {
                    _interfaceLoadErrorShown = true;
                    error = LangKeys.FileLoadFailed.ToLocalizationFormatted(false, interfaceFileName);
                    foreach (var processor in Processors)
                    {
                        processor.ViewModel?.AddLog($"error:{error}", (IBrush?)null);
                    }
                    ToastHelper.Error(
                        error,
                        e.Message,
                        duration: 10);
                }
            }
        }

        return (Interface?.Label ?? string.Empty, Interface?.Name ?? string.Empty, Interface?.Version ?? string.Empty, Interface?.Title ?? string.Empty, Interface?.CustomTitle ?? string.Empty);
    }

    private static MaaInterface LoadMaaInterfaceRecursive(string path, HashSet<string>? loadedPaths = null)
    {
        loadedPaths ??= new HashSet<string>();
        var fullPath = Path.GetFullPath(path);

        if (loadedPaths.Contains(fullPath))
        {
            LoggerHelper.Warning($"检测到循环依赖：{fullPath}");
            return new MaaInterface();
        }
        loadedPaths.Add(fullPath);

        // 使用 JsonHelper 加载，如果失败会抛出异常
        var loaded = JsonHelper.LoadJson<MaaInterface>(fullPath, null, new MaaInterfaceSelectAdvancedConverter(false), new MaaInterfaceSelectOptionConverter(false));

        if (loaded == null)
            throw new Exception($"Failed to load interface file: {fullPath}");

        // PI import 的顺序为主文件在前、随后按 import 数组顺序追加；同名 option 以后导入者为准。
        var result = loaded;

        if (loaded.Import != null)
        {
            foreach (var importPath in loaded.Import)
            {
                var resolvedPath = MaaInterface.ReplacePlaceholder(importPath, Path.GetDirectoryName(fullPath));
                if (string.IsNullOrWhiteSpace(resolvedPath)) continue;

                try
                {
                    var imported = LoadMaaInterfaceRecursive(resolvedPath, loadedPaths);

                    // 仅支持导入与任务配置直接相关的字段
                    var filteredImport = new MaaInterface
                    {
                        Group = imported.Group,
                        Option = imported.Option,
                        PreTask = imported.PreTask,
                        GlobalOption = imported.GlobalOption,
                        Setting = imported.Setting
                    };

                    result.Merge(filteredImport);
                    // 协议规定 task / preset 按 import 顺序追加，不按名称覆盖或去重。
                    if (imported.Task is { Count: > 0 })
                        result.Task = [.. result.Task ?? [], .. imported.Task];
                    if (imported.Preset is { Count: > 0 })
                        result.Preset = [.. result.Preset ?? [], .. imported.Preset];
                }
                catch (Exception ex)
                {
                    LoggerHelper.Warning($"加载导入的 interface 文件失败：{resolvedPath}，原因：{ex.Message}");
                }
            }
        }

        return result;
    }

    private async Task<bool> RunPreTasksAsync(CancellationToken token)
    {
        if (Interface?.PreTask is not { Count: > 0 }) return false;
        var controllerName = GetCurrentControllerNameForOptionMerge();
        var resourceName = ViewModel?.CurrentResource;
        var executed = false;

        foreach (var preTask in Interface.PreTask)
        {
            if (string.IsNullOrWhiteSpace(preTask.Exec))
                throw new InvalidDataException("pretask.exec is required");
            if (preTask.Controller is { Count: > 0 }
                && !preTask.Controller.Any(name => string.Equals(name, controllerName, StringComparison.OrdinalIgnoreCase))) continue;
            if (preTask.Resource is { Count: > 0 }
                && !preTask.Resource.Any(name => string.Equals(name, resourceName, StringComparison.OrdinalIgnoreCase))) continue;

            var exec = MaaInterface.ReplacePlaceholder(preTask.Exec, ResourceBase) ?? preTask.Exec;
            var info = new ProcessStartInfo
            {
                FileName = exec,
                WorkingDirectory = ResourceBase,
                UseShellExecute = false,
                CreateNoWindow = true
            };
            foreach (var arg in preTask.Args ?? []) info.ArgumentList.Add(arg);
            if (preTask.Option is { Count: > 0 })
                info.ArgumentList.Add(BuildPreTaskOptionJson(preTask.Option, controllerName, resourceName));

            LoggerHelper.Info($"执行 pretask：{preTask.Name ?? preTask.Exec}");
            executed = true;
            using var process = Process.Start(info) ?? throw new InvalidOperationException($"无法启动 pretask: {preTask.Exec}");
            await process.WaitForExitAsync(token);
            if (process.ExitCode != 0)
                throw new InvalidOperationException($"pretask '{preTask.Name ?? preTask.Exec}' exited with code {process.ExitCode}");
        }

        return executed;
    }

    private static bool ShouldTraceNodeEvent(JObject details, string message)
    {
        var defaultValue = message.Equals("Node.PipelineNode.Failed", StringComparison.Ordinal);
        if (details["focus"] is not JObject focus
            || !focus.TryGetValue(message, StringComparison.Ordinal, out var template)
            || template is not JObject templateObject)
            return defaultValue;

        return templateObject["trace"]?.Value<bool?>() ?? defaultValue;
    }

    private string BuildPreTaskOptionJson(IEnumerable<string> optionNames, string? controllerName, string? resourceName)
    {
        // 与 MergeScopes 保持相同的作用域优先级：global_option / setting < resource.option < controller.option < task.option
        var selected = new Dictionary<string, MaaInterface.MaaInterfaceSelectOption>(StringComparer.Ordinal);
        void PutRange(IEnumerable<MaaInterface.MaaInterfaceSelectOption>? options)
        {
            if (options == null) return;
            foreach (var option in options)
            {
                if (!string.IsNullOrWhiteSpace(option.Name))
                    selected[option.Name] = option;
            }
        }

        if (ViewModel != null)
        {
            PutRange(GetEffectiveGlobalSelectOptions());

            var resourceItems = ViewModel.TaskItemViewModels
                .Where(item => item.IsResourceOptionItem && item.ResourceItem?.Name?.StartsWith("__ControllerOption__", StringComparison.Ordinal) != true)
                .SelectMany(item => item.ResourceItem?.SelectOptions ?? []);
            PutRange(resourceItems);

            var controllerItems = ViewModel.TaskItemViewModels
                .Where(item => item.IsResourceOptionItem && item.ResourceItem?.Name?.StartsWith("__ControllerOption__", StringComparison.Ordinal) == true)
                .SelectMany(item => item.ResourceItem?.SelectOptions ?? []);
            PutRange(controllerItems);

            var taskItems = ViewModel.TaskItemViewModels
                .Where(item => !item.IsResourceOptionItem)
                .SelectMany(item => item.InterfaceItem?.Option ?? []);
            PutRange(taskItems);
        }

        return OptionParameterMerger.BuildPreTaskOptionJson(Interface, selected, optionNames, controllerName, resourceName);
    }

    public bool InitializeData(Collection<DragItemViewModel>? dragItem = null)
    {
        // 如果 Interface 已加载（静态缓存），直接提取元数据，避免重复读取和解析 interface.json
        string name, back, version, customTitle, fallback;
        if (Interface != null)
        {
            name = Interface.Label ?? string.Empty;
            back = Interface.Name ?? string.Empty;
            version = Interface.Version ?? string.Empty;
            customTitle = Interface.Title ?? string.Empty;
            fallback = Interface.CustomTitle ?? string.Empty;
        }
        else
        {
            (name, back, version, customTitle, fallback) = ReadInterface();
        }
        if ((!string.IsNullOrWhiteSpace(name) && !name.Equals("debug", StringComparison.OrdinalIgnoreCase)) || !string.IsNullOrWhiteSpace(back))
            Instances.RootViewModel.ShowResourceKeyAndFallBack(name, back);
        if (!string.IsNullOrWhiteSpace(version) && !version.Equals("debug", StringComparison.OrdinalIgnoreCase))
        {
            Instances.RootViewModel.ShowResourceVersion(version);
            Instances.VersionUpdateSettingsUserControlModel.ResourceVersion = version;

            // 首次初始化时，根据资源版本自动设置更新来源
            // 优先级：内测(Alpha=0) > 公测(Beta=1) > 稳定(Stable=2)
            // 只有当资源版本的优先级高于当前设置时才修改
            if (!ConfigurationManager.Current.GetValue(ConfigurationKeys.ResourceUpdateChannelInitialized, false))
            {
                var resourceVersionType = version.ToVersionType();
                var currentChannelIndex = Instances.VersionUpdateSettingsUserControlModel.ResourceUpdateChannelIndex;
                var currentChannelType = currentChannelIndex.ToVersionType();

                // 如果资源版本类型的优先级更高（数值更小），则更新设置
                if (resourceVersionType < currentChannelType)
                {
                    var newIndex = (int)resourceVersionType;
                    Instances.VersionUpdateSettingsUserControlModel.ResourceUpdateChannelIndex = newIndex;
                    LoggerHelper.Info($"根据资源版本 '{version}' 自动将更新来源设置为 {resourceVersionType}");
                }
                // 标记已初始化
                ConfigurationManager.Current.SetValue(ConfigurationKeys.ResourceUpdateChannelInitialized, true);
            }
        }

        if (!string.IsNullOrWhiteSpace(customTitle) || !string.IsNullOrWhiteSpace(fallback))
            Instances.RootViewModel.ShowCustomTitleAndFallBack(customTitle, fallback);

        if (Interface != null) AppendVersionLog(Interface.Version);
        if (!LoadTasks(Interface?.Task ?? new List<MaaInterface.MaaInterfaceTask>(), dragItem)) return false;
        return LoadTask();
    }

    private bool LoadTask()
    {
        try
        {
            var fileCount = 0;
            if (ViewModel?.CurrentResources.Count > 0)
            {
                if (string.IsNullOrWhiteSpace(ViewModel?.CurrentResource) && !string.IsNullOrWhiteSpace(ViewModel?.CurrentResources[0].Name))
                    ViewModel!.CurrentResource = ViewModel.CurrentResources[0].Name;
            }
            if (ViewModel?.CurrentResources.Any(r => r.Name == ViewModel.CurrentResource) == true)
            {
                var resources = ViewModel.CurrentResources.FirstOrDefault(r => r.Name == ViewModel.CurrentResource);
                // 优先使用 ResolvedPath（运行时路径），如果没有则使用 Path
                var resourcePaths = resources?.ResolvedPath ?? resources?.Path;
                if (resourcePaths != null)
                {
                    foreach (var resourcePath in resourcePaths)
                    {
                        var pipeline = Path.Combine(resourcePath, "pipeline");
                        if (!Path.Exists(pipeline))
                            break;
                        var jsonFiles = Directory.GetFiles(Path.GetFullPath(pipeline), "*.json", SearchOption.AllDirectories);
                        var jsoncFiles = Directory.GetFiles(Path.GetFullPath(pipeline), "*.jsonc", SearchOption.AllDirectories);
                        var allFiles = jsonFiles.Concat(jsoncFiles).ToArray();
                        fileCount = allFiles.Length;
                        // var taskDictionaryA = new Dictionary<string, MaaNode>();
                        // foreach (var file in allFiles)
                        // {
                        //     if (file.Contains("default_pipeline.json", StringComparison.OrdinalIgnoreCase))
                        //         continue;
                        //     var content = File.ReadAllText(file);
                        //     LoggerHelper.Info($"Loading Pipeline: {file}");
                        //     try
                        //     {
                        //         var taskData = JsonConvert.DeserializeObject<Dictionary<string, MaaNode>>(content);
                        //         if (taskData == null || taskData.Count == 0)
                        //             continue;
                        //         foreach (var task in taskData)
                        //         {
                        //             if (!taskDictionaryA.TryAdd(task.Key, task.Value))
                        //             {
                        //                 ToastHelper.Error(LangKeys.DuplicateTaskError.ToLocalizationFormatted(false, task.Key));
                        //                 return false;
                        //             }
                        //         }
                        //     }
                        //     catch (Exception e)
                        //     {
                        //         LoggerHelper.Warning(e);
                        //     }
                        // }

                        // taskDictionary = taskDictionary.MergeMaaNodes(taskDictionaryA);
                    }
                }
            }
            // 优先使用 ResolvedPath（运行时路径），如果没有则使用 Path
            var currentRes = ViewModel?.CurrentResources.FirstOrDefault(c => c.Name == ViewModel?.CurrentResource);
            var resourceP = string.IsNullOrWhiteSpace(ViewModel?.CurrentResource)
                ? ResourceBase
                : (currentRes?.ResolvedPath?[0] ?? currentRes?.Path?[0]) ?? ResourceBase;
            var resourcePs = string.IsNullOrWhiteSpace(ViewModel?.CurrentResource)
                ? [ResourceBase]
                : (currentRes?.ResolvedPath ?? currentRes?.Path);

            if (resourcePs is { Count: > 0 })
            {
                foreach (var rp in resourcePs)
                {
                    if (string.IsNullOrWhiteSpace(rp))
                        continue;

                    try
                    {
                        // 验证路径是否有效
                        var fullPath = Path.GetFullPath(rp);
                        if (!Directory.Exists(fullPath))
                            Directory.CreateDirectory(fullPath);
                    }
                    catch (Exception ex)
                    {
                        LoggerHelper.Warning($"创建资源目录失败：{rp}，原因：{ex.Message}");
                    }
                }
            }
            if (fileCount == 0)
            {
                var pipeline = Path.Combine(resourceP, "pipeline");
                if (!string.IsNullOrWhiteSpace(pipeline) && !Directory.Exists(pipeline))
                {
                    try
                    {
                        Directory.CreateDirectory(pipeline);
                    }
                    catch (Exception ex)
                    {
                        LoggerHelper.Error($"创建任务管线目录失败：path={pipeline}, reason={ex.Message}", ex);
                    }
                }

                if (!File.Exists(Path.Combine(pipeline, "sample.json")))
                {
                    try
                    {
                        File.WriteAllText(Path.Combine(pipeline, "sample.json"),
                            JsonConvert.SerializeObject(new Dictionary<string, MaaNode>
                            {
                                {
                                    "MFAAvalonia", new MaaNode
                                    {
                                        Action = "DoNothing"
                                    }
                                }
                            }, new JsonSerializerSettings()
                            {
                                Formatting = Formatting.Indented,
                                NullValueHandling = NullValueHandling.Ignore,
                                DefaultValueHandling = DefaultValueHandling.Ignore
                            }));
                    }
                    catch (Exception ex)
                    {
                        LoggerHelper.Error($"写入默认任务管线示例失败：path={Path.Combine(pipeline, "sample.json")}, reason={ex.Message}", ex);
                    }
                }
            }

            // PopulateTasks(taskDictionary);

            return true;
        }
        catch (Exception ex)
        {
            ToastHelper.Error(LangKeys.PipelineLoadError.ToLocalizationFormatted(false, ex.Message)
            );
            LoggerHelper.Error($"加载任务管线失败：reason={ex.Message}", ex);
            return false;
        }
    }

    private void PopulateTasks(Dictionary<string, MaaNode> taskDictionary)
    {
        // BaseNodes = taskDictionary;
        // foreach (var task in taskDictionary)
        // {
        //     task.Value.Name = task.Key;
        //     ValidateTaskLinks(taskDictionary, task);
        // }
    }

    private void ValidateTaskLinks(Dictionary<string, MaaNode> taskDictionary,
        KeyValuePair<string, MaaNode> task)
    {
        ValidateNextTasks(taskDictionary, task.Value.Name, task.Value.Next);
        ValidateNextTasks(taskDictionary, task.Value.Name, task.Value.OnError, "on_error");
        ValidateNextTasks(taskDictionary, task.Value.Name, task.Value.Interrupt, "interrupt");
    }

    private void ValidateNextTasks(Dictionary<string, MaaNode> taskDictionary,
        string? taskName,
        object? nextTasks,
        string name = "next")
    {
        if (nextTasks is List<string> tasks)
        {
            foreach (var task in tasks)
            {
                if (!taskDictionary.ContainsKey(task))
                {
                    ToastHelper.Error(LangKeys.Error.ToLocalization(), LangKeys.TaskNotFoundError.ToLocalizationFormatted(false, taskName, name, task));
                    LoggerHelper.Error(LangKeys.TaskNotFoundError.ToLocalizationFormatted(false, taskName, name, task));
                }
            }
        }
    }

    public void ConnectToMAA(bool logConfig)
    {
        if (logConfig)
        {
            LoggerHelper.Info("正在加载 MAA 控制器配置...");
        }
        ConfigureMaaProcessorForADB(logConfig);
        ConfigureMaaProcessorForWin32(logConfig);
        ConfigureMaaProcessorForMacOS(logConfig);
        ConfigureMaaProcessorForGamepad(logConfig);
        ConfigureMaaProcessorForPlayCover();
    }

    private void ConfigureMaaProcessorForADB(bool logConfig)
    {
        if (ViewModel?.CurrentController == MaaControllerTypes.Adb)
        {
            var adbInputType = ConfigureAdbInputTypes();
            var adbScreenCapType = ConfigureAdbScreenCapTypes();

            Config.AdbDevice.Input = adbInputType;
            Config.AdbDevice.ScreenCap = adbScreenCapType;
            if (logConfig)
            {
                LoggerHelper.Info(
                    $"{LangKeys.AdbInputMode.ToLocalization()}{adbInputType},{LangKeys.AdbCaptureMode.ToLocalization()}{adbScreenCapType}");
            }
        }
    }

    public string ScreenshotType()
    {
        if (ViewModel?.CurrentController == MaaControllerTypes.Adb)
            return ConfigureAdbScreenCapTypes().ToString();
        return ConfigureWin32ScreenCapTypes().ToString();
    }


    private AdbInputMethods ConfigureAdbInputTypes()
    {
        var inputType = InstanceConfiguration.GetValue(ConfigurationKeys.AdbControlInputType,
            AdbInputMethods.None, [AdbInputMethods.All, AdbInputMethods.Default],
            new UniversalEnumConverter<AdbInputMethods>());
        return inputType switch
        {
            AdbInputMethods.None => Config.AdbDevice.Info?.InputMethods ?? AdbInputMethods.Default,
            _ => inputType
        };
    }

    private AdbScreencapMethods ConfigureAdbScreenCapTypes()
    {
        var screenCapType = InstanceConfiguration.GetValue(ConfigurationKeys.AdbControlScreenCapType,
            AdbScreencapMethods.None, [AdbScreencapMethods.All, AdbScreencapMethods.Default],
            new UniversalEnumConverter<AdbScreencapMethods>());
        return screenCapType switch
        {
            AdbScreencapMethods.None => Config.AdbDevice.Info?.ScreencapMethods ?? AdbScreencapMethods.Default,
            _ => screenCapType
        };
    }

    private void ConfigureMaaProcessorForWin32(bool logConfig)
    {
        if (ViewModel?.CurrentController == MaaControllerTypes.Win32)
        {
            var win32MouseInputType = ConfigureWin32MouseInputTypes();
            var win32KeyboardInputType = ConfigureWin32KeyboardInputTypes();
            var winScreenCapType = ConfigureWin32ScreenCapTypes();

            Config.DesktopWindow.Mouse = win32MouseInputType;
            Config.DesktopWindow.KeyBoard = win32KeyboardInputType;
            Config.DesktopWindow.ScreenCap = winScreenCapType;

            if (logConfig)
            {
                LoggerHelper.Info(
                    $"{LangKeys.MouseInput.ToLocalization()}:{win32MouseInputType},{LangKeys.KeyboardInput.ToLocalization()}:{win32KeyboardInputType},{LangKeys.AdbCaptureMode.ToLocalization()}{winScreenCapType}");
            }
        }
    }

    private void ConfigureMaaProcessorForPlayCover()
    {
        if (ViewModel?.CurrentController != MaaControllerTypes.PlayCover)
            return;

        var controller = GetCurrentInterfaceController();

        if (!string.IsNullOrWhiteSpace(controller?.PlayCover?.Uuid))
        {
            Config.PlayCover.UUID = controller.PlayCover.Uuid;
        }
    }

    private void ConfigureMaaProcessorForMacOS(bool logConfig)
    {
        if (ViewModel?.CurrentController != MaaControllerTypes.MacOS)
            return;

        Config.MacOSWindow.ScreenCap = InstanceConfiguration.GetValue(ConfigurationKeys.MacOSControlScreenCapType,
            MacOSScreencapMethod.ScreenCaptureKit, default(MacOSScreencapMethod), new UniversalEnumConverter<MacOSScreencapMethod>());
        Config.MacOSWindow.Input = InstanceConfiguration.GetValue(ConfigurationKeys.MacOSControlInputType,
            MacOSInputMethod.GlobalEvent, default(MacOSInputMethod), new UniversalEnumConverter<MacOSInputMethod>());

        if (logConfig)
            LoggerHelper.Info($"{LangKeys.CaptureModeOption.ToLocalization()}:{Config.MacOSWindow.ScreenCap},{LangKeys.InputModeOption.ToLocalization()}:{Config.MacOSWindow.Input}");
    }

    private void ConfigureMaaProcessorForGamepad(bool logConfig)
    {
        if (ViewModel?.CurrentController != MaaControllerTypes.Gamepad)
            return;

        Config.Gamepad.ScreenCap = InstanceConfiguration.GetValue(ConfigurationKeys.GamepadControlScreenCapType,
            Win32ScreencapMethods.FramePool, Win32ScreencapMethods.None, new UniversalEnumConverter<Win32ScreencapMethods>());
        Config.Gamepad.Type = InstanceConfiguration.GetValue(ConfigurationKeys.GamepadType,
            GamepadType.Xbox360, default(GamepadType), new UniversalEnumConverter<GamepadType>());

        if (logConfig)
            LoggerHelper.Info($"{LangKeys.CaptureModeOption.ToLocalization()}:{Config.Gamepad.ScreenCap},{LangKeys.VirtualGamepadType.ToLocalization()}:{Config.Gamepad.Type}");
    }

    private Win32ScreencapMethods ConfigureWin32ScreenCapTypes()
    {
        return InstanceConfiguration.GetValue(ConfigurationKeys.Win32ControlScreenCapType,
            Win32ScreencapMethods.FramePool, Win32ScreencapMethods.None,
            new UniversalEnumConverter<Win32ScreencapMethods>());
    }

    private Win32InputMethod ConfigureWin32MouseInputTypes()
    {
        return InstanceConfiguration.GetValue(ConfigurationKeys.Win32ControlMouseType,
            Win32InputMethod.SendMessage, Win32InputMethod.None,
            new UniversalEnumConverter<Win32InputMethod>());
    }

    private Win32InputMethod ConfigureWin32KeyboardInputTypes()
    {
        return InstanceConfiguration.GetValue(ConfigurationKeys.Win32ControlKeyboardType,
            Win32InputMethod.SendMessage, Win32InputMethod.None,
            new UniversalEnumConverter<Win32InputMethod>());
    }
    private bool FirstTask = true;
    public const string NEW_SEPARATOR = "<|||>";
    public const string OLD_SEPARATOR = ":";

    private bool LoadTasks(List<MaaInterface.MaaInterfaceTask> tasks, IList<DragItemViewModel>? oldDrags = null)
    {
        _taskLoader ??= new TaskLoader(Interface, ViewModel!);
        _taskLoader.UpdateInterface(Interface);
        return _taskLoader.LoadTasks(tasks, TasksSource, ref FirstTask, oldDrags);
    }

    private void ResetActionFailedCount()
    {
        _screencapFailedCount = 0;
    }

    public void ResetScreencapFailureLogFlags()
    {
        lock (_screencapLogLock)
        {
            _screencapAbortLogPending = false;
            _screencapDisconnectedLogPending = false;
            _screencapFailureLogged = false;
        }
    }

    public bool TryConsumeScreencapFailureLog(out bool shouldAbort, out bool shouldDisconnected)
    {
        lock (_screencapLogLock)
        {
            shouldAbort = _screencapAbortLogPending;
            shouldDisconnected = _screencapDisconnectedLogPending;
            _screencapAbortLogPending = false;
            _screencapDisconnectedLogPending = false;
            return shouldAbort || shouldDisconnected;
        }
    }

    public bool HandleScreencapStatus(MaaJobStatus status)
    {
        if (status == MaaJobStatus.Invalid || status == MaaJobStatus.Failed)
        {
            ++_screencapFailedCount;
        }

        if (status == MaaJobStatus.Succeeded)
        {
            _screencapFailedCount = 0;
        }

        return _screencapFailedCount >= ActionFailedLimit;
    }


    private string? _tempResourceVersion;

    public void AppendVersionLog(string? resourceVersion)
    {
        if (resourceVersion is null || _tempResourceVersion == resourceVersion)
        {
            return;
        }
        _tempResourceVersion = resourceVersion;
        var frameworkVersion = "";
        try
        {
            frameworkVersion = NativeBindingContext.LibraryVersion;
        }
        catch (Exception e)
        {
            frameworkVersion = "Unknown";
            LoggerHelper.Error("获取 MaaFramework 版本失败", e);
        }

        // Log all version information
        LoggerHelper.Info($"资源版本：{_tempResourceVersion}");
        LoggerHelper.Info($"MaaFramework 版本：{frameworkVersion}");
    }

    #endregion

    private void EnsureCommandThread()
    {
        if (_commandThread != null)
            return;

        lock (_commandThreadLock)
        {
            if (_commandThread != null)
                return;

            _commandThread = new Thread(CommandLoop)
            {
                IsBackground = true,
                Name = $"MaaProcessor-{InstanceId}-Command"
            };
            _commandThread.Start();
        }
    }

    private void CommandLoop()
    {
        try
        {
            foreach (var command in _commandQueue.GetConsumingEnumerable(_commandThreadCts.Token))
            {
                try
                {
                    using var logScope = BeginInstanceLogScope("CommandLoop", "Worker");
                    command().GetAwaiter().GetResult();
                }
                catch (OperationCanceledException)
                {
                }
                catch (Exception ex)
                {
                    LoggerHelper.Error($"停止窗口焦点监听失败：reason={ex.Message}", ex);
                }
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (ObjectDisposedException)
        {
        }
    }

    /// <returns>命令已入队时为 true；命令队列已停止时为 false。</returns>
    private bool EnqueueCommand(Func<Task> command)
    {
        try
        {
            if (_commandThreadCts.IsCancellationRequested || _commandQueue.IsAddingCompleted)
            {
                LoggerHelper.Info("命令队列已停止，已忽略本次请求。");
                return false;
            }

            EnsureCommandThread();
            _commandQueue.Add(command);
            return true;
        }
        catch (Exception ex) when (ex is InvalidOperationException or ObjectDisposedException or OperationCanceledException)
        {
            // 检查与入队之间队列被关闭（实例释放）。
            LoggerHelper.Info($"命令队列已停止，已忽略本次请求：{ex.Message}");
            return false;
        }
    }

    private void StopCommandThread()
    {
        lock (_commandThreadLock)
        {
            if (_commandThread == null)
                return;

            try
            {
                _commandThreadCts.Cancel();
                _commandQueue.CompleteAdding();
            }
            catch (Exception ex)
            {
                LoggerHelper.Warning($"停止命令线程失败：{ex.Message}");
            }
        }
    }

    #region 开始任务

    private void MeasureExecutionTime(Action methodToMeasure)
    {
        var stopwatch = Stopwatch.StartNew();

        methodToMeasure();

        stopwatch.Stop();
        long elapsedMilliseconds = stopwatch.ElapsedMilliseconds;

        switch (elapsedMilliseconds)
        {
            case >= 800:
                AddLogByKey(LangKeys.ScreencapErrorTip, UiLogLevel.Warning, BrushHelper.ConvertToBrush("DarkGoldenrod"), false, true, elapsedMilliseconds.ToString(),
                    ScreenshotType());
                break;

            case >= 400:
                AddLogByKey(LangKeys.ScreencapWarningTip, UiLogLevel.Warning, BrushHelper.ConvertToBrush("DarkGoldenrod"), false, true, elapsedMilliseconds.ToString(),
                    ScreenshotType());
                break;

            default:
                AddLogByKey(LangKeys.ScreencapCost, (IBrush?)null, true, false, elapsedMilliseconds.ToString(),
                    ScreenshotType());
                break;
        }
    }

    private async Task MeasureExecutionTimeAsync(Func<Task> methodToMeasure)
    {
        const int sampleCount = 2;
        long totalElapsed = 0;

        long min = 10000;
        long max = 0;
        for (int i = 0; i < sampleCount; i++)
        {
            var sw = Stopwatch.StartNew();
            await methodToMeasure();
            sw.Stop();
            min = Math.Min(min, sw.ElapsedMilliseconds);
            max = Math.Max(max, sw.ElapsedMilliseconds);
            totalElapsed += sw.ElapsedMilliseconds;
        }

        var avgElapsed = totalElapsed / sampleCount;

        switch (avgElapsed)
        {
            case >= 800:
                AddLogByKey(LangKeys.ScreencapErrorTip, UiLogLevel.Warning, BrushHelper.ConvertToBrush("DarkGoldenrod"), false, false, avgElapsed.ToString(),
                    ScreenshotType());
                break;

            case >= 400:
                AddLogByKey(LangKeys.ScreencapWarningTip, UiLogLevel.Warning, BrushHelper.ConvertToBrush("DarkGoldenrod"), false, false, avgElapsed.ToString(),
                    ScreenshotType());
                break;

            default:
                AddLogByKey(LangKeys.ScreencapCost, (IBrush?)null, true, false, avgElapsed.ToString(),
                    ScreenshotType());
                break;
        }
    }

    // 两者都作为任务链里的恢复操作执行：带上任务链的令牌，停止时等待串行门和 adb 命令都能立即中断。
    public async Task RestartAdb()
    {
        await ProcessHelper.RestartAdbAsync(Config.AdbDevice.AdbPath, CancellationTokenSource?.Token ?? CancellationToken.None);
    }

    public async Task ReconnectByAdb()
    {
        await ProcessHelper.ReconnectByAdbAsync(Config.AdbDevice.AdbPath, Config.AdbDevice.AdbSerial, CancellationTokenSource?.Token ?? CancellationToken.None);
    }

    public async Task HardRestartAdb()
    {
        ProcessHelper.HardRestartAdb(Config.AdbDevice.AdbPath);
    }

    public async Task ApplyConnectionTargetAsync(Func<bool> applyTarget)
    {
        await _connectionGate.WaitAsync();
        Interlocked.Exchange(ref _isConnecting, 1);
        try
        {
            // 保存与连接共用同一锁；目标在 UI 线程完整发布后，才允许下一次连接开始。
            var needsReset = await DispatcherHelper.RunOnMainThreadAsync(applyTarget);
            if (needsReset)
                await Task.Run(() => SetTasker());
        }
        finally
        {
            Interlocked.Exchange(ref _isConnecting, 0);
            _connectionGate.Release();
        }
    }

    public async Task TestConnecting(CancellationToken token = default)
    {
        await _connectionGate.WaitAsync(token);
        Interlocked.Exchange(ref _isConnecting, 1);
        try
        {
            token.ThrowIfCancellationRequested();
            if (ViewModel is { CurrentController: MaaControllerTypes.Win32, CurrentDevice: not null }
                && !ViewModel.IsCurrentWin32WindowValid())
            {
                LoggerHelper.Info("检测到 Win32 目标窗口已失效，释放旧控制器并重新发现窗口。");
                ViewModel.InvalidateCurrentWin32Window();
                SetTasker();
                await Task.Run(() => ViewModel.AutoDetectDevice(showToast: false));
            }

            await GetTaskerAsync(token);
            token.ThrowIfCancellationRequested();
            var task = MaaTasker?.Controller?.LinkStart();
            task?.Wait();
            ViewModel?.SetConnected(task?.Status == MaaJobStatus.Succeeded
                && MatchesCurrentAdbSelection(MaaTasker?.Controller));
        }
        finally
        {
            Interlocked.Exchange(ref _isConnecting, 0);
            _connectionGate.Release();
        }
    }


    public async Task ReconnectAsync(CancellationToken token = default, bool showMessage = true)
    {
        await HandleDeviceConnectionAsync(token, showMessage);
    }

    public void Start(bool onlyStart = false, bool checkUpdate = false)
    {
        TryStart(onlyStart, checkUpdate);
    }

    internal bool TryStart(bool onlyStart = false, bool checkUpdate = false, bool reconnect = false)
    {
        return TryStart(null, onlyStart, checkUpdate, ignoreCheckedState: false, reconnect);
    }

    public void Start(List<DragItemViewModel> dragItemViewModels, bool onlyStart = false, bool checkUpdate = false, bool ignoreCheckedState = false)
    {
        TryStart(dragItemViewModels, onlyStart, checkUpdate, ignoreCheckedState, reconnect: false);
    }

    private bool TryStart(List<DragItemViewModel>? tasks, bool onlyStart, bool checkUpdate, bool ignoreCheckedState, bool reconnect)
    {
        lock (_commandThreadLock)
        {
            if (!TryBeginTaskRun(out var runId))
            {
                LoggerHelper.Info("任务启动请求已忽略：当前已有任务链正在启动或运行。");
                return false;
            }

            if (EnqueueCommand(() => StartInternal(runId, tasks, onlyStart, checkUpdate, ignoreCheckedState, reconnect)))
                return true;

            EndTaskRun(runId);
            return false;
        }
    }

    private Task StartInternal(long runId, List<DragItemViewModel>? dragItemViewModels, bool onlyStart, bool checkUpdate, bool ignoreCheckedState = false, bool reconnect = false)
    {
        try
        {
            using var logScope = BeginInstanceLogScope("StartTask", "Worker");
            // 保存当前的任务列表，以便在重新加载时保留用户调整的顺序和 check 状态
            var currentTasks = new Collection<DragItemViewModel>(ViewModel?.TaskItemViewModels.ToList() ?? new List<DragItemViewModel>());

            if (InitializeData(currentTasks))
            {
                List<DragItemViewModel> tasks;
                var retainCompletedStates = false;
                IReadOnlyCollection<DragItemViewModel> retainedCompletedTasks = [];
                if (dragItemViewModels == null)
                {
                    tasks = FilterExecutableTasks(ViewModel?.TaskItemViewModels);
                    // 上一轮队列被中止且仍有未完成任务时，从首个未完成任务续跑，
                    // 跳过的已完成任务在界面保留其完成徽标
                    tasks = FilterResumableTasks(tasks, out retainCompletedStates, out retainedCompletedTasks);
                }
                else
                {
                    // Reloading may replace row objects and resource entries. Rebind each requested
                    // occurrence, keeping intentionally duplicated tasks distinct without new IDs.
                    var fresh = ViewModel?.TaskItemViewModels.Where(item => !item.IsResourceOptionItem).ToList() ?? [];
                    var rebound = new List<DragItemViewModel>();
                    foreach (var requested in dragItemViewModels)
                    {
                        var name = requested.InterfaceItem?.Name;
                        var oldMatches = currentTasks.Where(item => !item.IsResourceOptionItem
                            && item.InterfaceItem?.Name == name).ToList();
                        var occurrence = oldMatches.IndexOf(requested);
                        var replacement = occurrence >= 0
                            ? fresh.Where(item => item.InterfaceItem?.Name == name).ElementAtOrDefault(occurrence) : null;
                        if (replacement != null) rebound.Add(replacement);
                    }
                    tasks = FilterExecutableTasks(rebound, ignoreCheckedState);
                }

                if (reconnect)
                    SetTasker();

                _ = RunTaskChainAsync(runId, tasks, onlyStart, checkUpdate, retainCompletedStates, retainedCompletedTasks);
                return Task.CompletedTask;
            }

            LoggerHelper.Warning($"任务未启动：任务数据加载失败，运行态已释放（run={runId}），详见上方日志。");
        }
        catch (Exception ex)
        {
            // RunTaskChainAsync 接手之前的失败（如任务数据加载异常）由这里收尾，运行态不能一直被占用。
            LoggerHelper.Error($"任务链启动失败：run={runId}，reason={ex.Message}", ex);
            Status = MFATask.MFATaskStatus.FAILED;
        }

        EndTaskRun(runId);
        return Task.CompletedTask;
    }

    private bool TryBeginTaskRun(out long runId)
    {
        if (!_taskRunGate.TryBegin(out runId))
            return false;

        DispatcherHelper.PostOnMainThread(() =>
        {
            if (ViewModel != null)
                ViewModel.IsRunning = true;
        });
        return true;
    }

    private void EndTaskRun(long runId)
    {
        if (!_taskRunGate.TryEnd(runId))
            return;

        DispatcherHelper.PostOnMainThread(() =>
        {
            if (ViewModel != null)
                ViewModel.IsRunning = IsTaskRunActive || TaskQueue.Count > 0;
        });
    }

    private long _currentRunId;

    private async Task RunTaskChainAsync(long runId, List<DragItemViewModel> tasks, bool onlyStart, bool checkUpdate,
        bool retainCompletedStates = false, IReadOnlyCollection<DragItemViewModel>? retainedCompletedTasks = null)
    {
        try
        {
            await StartTask(tasks, onlyStart, checkUpdate, retainCompletedStates, retainedCompletedTasks);
        }
        catch (OperationCanceledException)
        {
            // The stop command owns the terminal state after cancellation.
        }
        catch (Exception ex)
        {
            LoggerHelper.Error($"任务链执行异常：reason={ex.Message}", ex);
            if (CancellationTokenSource?.IsCancellationRequested != true)
            {
                Status = MFATask.MFATaskStatus.FAILED;
                var runSummary = !onlyStart && _currentRunId > 0
                    ? ViewModel?.BuildTaskRunSummary(
                        _currentRunId,
                        false,
                        _startTime is { } startTime ? DateTime.Now - startTime : null)
                    : null;
                Stop(Status, true, onlyStart, runSummary: runSummary);
            }
        }
        finally
        {
            // Stop commands already queued for this run must finish before another run can start.
            if (!EnqueueCommand(() =>
                {
                    EndTaskRun(runId);
                    return Task.CompletedTask;
                }))
                EndTaskRun(runId);
        }
    }

    private List<DragItemViewModel> FilterExecutableTasks(IEnumerable<DragItemViewModel>? source, bool ignoreCheckedState = false)
    {
        var candidates = source?.ToList() ?? [];
        var currentResourceName = ViewModel?.CurrentResource;
        var currentControllerName = ViewModel?.GetCurrentControllerName();

        if (ViewModel?.IsTaskConfigurationValid != true || !InstanceConfiguration.IsTaskStateValid)
            return [];
        bool Applicable(MaaInterface.MaaInterfaceOption definition) =>
            MaaInterfaceActivationHelper.IsOptionApplicable(Interface, definition, currentControllerName, currentResourceName);
        bool Available(DragItemViewModel task)
        {
            var model = task.InterfaceItem;
            var exists = model?.Entry != null && MFAAvalonia.ViewModels.UsersControls.Settings.AddTaskDialogViewModel.SpecialActionNames.Contains(model.Entry)
                || Interface?.Task?.Any(definition => definition.Name == model?.Name) == true;
            return exists && task.IsDefinitionAvailable
                && task.SupportsResource(currentResourceName) && task.SupportsController(currentControllerName);
        }
        static string? InputError(MaaInterface.MaaInterfaceOption definition, MaaInterface.MaaInterfaceSelectOption value)
        {
            if (!definition.IsInput) return null;
            var result = definition.ValidateAllInputs(value.Data);
            return result.IsValid ? null : result.ErrorMessage;
        }
        var sharedOptionGroups = new List<List<MaaInterface.MaaInterfaceSelectOption>?>();
        if (ViewModel?.GlobalSelectOptions is { Count: > 0 } globalOpts)
            sharedOptionGroups.Add(globalOpts);
        if (ViewModel?.SettingSectionOptions is { Count: > 0 } settingOpts)
            sharedOptionGroups.AddRange(settingOpts.Values);
        sharedOptionGroups.AddRange((ViewModel?.TaskItemViewModels ?? [])
            .Where(item => item.IsResourceOptionItem)
            .Select(item => item.ResourceItem?.SelectOptions));

        if (Interface?.Option != null && sharedOptionGroups
            .Any(options => !OptionSelection.ValidateActive(Interface.Option, options, out _, Applicable, InputError)))
        {
            LoggerHelper.Warning("全局或资源选项无效，已阻止任务执行，请在选项面板重新选择。");
            var blockedNames = candidates.Where(task => !task.IsResourceOptionItem
                    && Available(task)
                    && (ignoreCheckedState || task.IsChecked || task.IsCheckedWithNull == null))
                .Select(task => task.Name).ToList();
            if (blockedNames.Count > 0)
                AddLogByKey(LangKeys.TaskExecutionBlockedByOptions, BrushHelper.ConvertToBrush("DarkGoldenrod"),
                    false, false, string.Join(", ", blockedNames));
            return [];
        }
        return candidates.Where(task =>
        {
            if (task.IsResourceOptionItem) return false;
            var model = task.InterfaceItem;
            var isSupported = Available(task);
            task.IsResourceSupported = task.SupportsResource(currentResourceName);
            task.IsControllerSupported = task.SupportsController(currentControllerName);
            task.IsTaskSupported = isSupported;
            task.HasValidationError = false;
            if (Interface?.Option != null && !OptionSelection.ValidateActive(Interface.Option, model?.Option, out _, Applicable, InputError))
            {
                task.HasValidationError = true;
                LoggerHelper.Warning($"任务选项无效，已跳过：{model?.Name}");
                if (isSupported && (ignoreCheckedState || task.IsChecked || task.IsCheckedWithNull == null))
                    AddLogByKey(LangKeys.TaskSkippedInvalidOptions, UiLogLevel.Warning, BrushHelper.ConvertToBrush("DarkGoldenrod"),
                        false, false, task.Name);
                return false;
            }
            return (ignoreCheckedState || task.IsChecked || task.IsCheckedWithNull == null) && isSupported;
        }).ToList();
    }

    /// <summary>
    /// 续跑过滤：勾选的任务中存在非成功项（上一轮失败/中止/未执行，或本轮新增勾选）时，
    /// 跳过<b>近期</b>已成功的任务，使本轮从首个未成功的任务开始。
    /// 仅统计 12 小时内完成的成功项：运行状态驻留在应用进程内存中，
    /// 跨天/长期挂机后的旧成功态不代表「本周期已完成」，不得据此跳过。
    /// 勾选与上一轮完全一致且全部成功（或尚无任何运行状态）时不介入，行为与原先一致。
    /// </summary>
    private List<DragItemViewModel> FilterResumableTasks(List<DragItemViewModel> tasks,
        out bool retainCompletedStates, out IReadOnlyCollection<DragItemViewModel> retainedCompletedTasks)
    {
        retainCompletedStates = false;
        retainedCompletedTasks = [];
        if (tasks.Count == 0)
            return tasks;

        // 用户可在 游戏设置 中关闭「重新启动队列时从上次未完成的任务继续」
        if (!InstanceConfiguration.GetValue(ConfigurationKeys.ResumeInterruptedQueue, true))
            return tasks;

        static bool RecentlySucceeded(DragItemViewModel task) =>
            task.RunState == TaskRunState.Succeeded
            && task.RunCompletedAt is { } t
            && DateTimeOffset.UtcNow - t <= TimeSpan.FromHours(12);

        var hasUnfinished = tasks.Any(task => !RecentlySucceeded(task));
        if (!hasUnfinished)
            return tasks;

        var completed = tasks.Where(RecentlySucceeded).ToList();
        if (completed.Count == 0)
            return tasks;

        retainCompletedStates = true;
        retainedCompletedTasks = completed;
        var completedNames = string.Join("、", completed.Select(task => task.InterfaceItem?.Name ?? task.Name));
        var nextTask = tasks.First(task => !RecentlySucceeded(task));
        var nextName = nextTask.InterfaceItem?.Name ?? nextTask.Name;
        LoggerHelper.Info(
            $"续跑：勾选中存在未成功任务，跳过近期已成功的 {completed.Count} 个任务（{completedNames}），本轮从「{nextName}」开始");
        return tasks.Where(task => !RecentlySucceeded(task)).ToList();
    }

    public CancellationTokenSource? CancellationTokenSource
    {
        get;
        private set;
    } = new();
    private DateTime? _startTime;
    private List<DragItemViewModel> _tempTasks = [];

    public async Task StartTask(List<DragItemViewModel>? tasks, bool onlyStart = false, bool checkUpdate = false,
        bool retainCompletedStates = false, IReadOnlyCollection<DragItemViewModel>? retainedCompletedTasks = null)
    {
        using var logScope = BeginInstanceLogScope("ExecuteTaskQueue", "Worker");
        ResetActionFailedCount();
        ResetQueueHoldRunState();
        Interlocked.Exchange(ref _stopCompletionMessageHandled, 0);
        Status = MFATask.MFATaskStatus.NOT_STARTED;
        CancellationTokenSource = new CancellationTokenSource();

        _startTime = DateTime.Now;

        var token = CancellationTokenSource.Token;

        // A python-for-android Agent runs in a separate process. Android may reclaim
        // that service after the previous run moved MFA behind the target game while
        // the controller itself remains connected. Recreate the complete tasker/Agent
        // session for each user-started queue so a stale ZeroMQ client is never reused.
        if (!onlyStart
            && OperatingSystem.IsAndroid()
            && PlatformAgentFactory.Start != null
            && AgentHelper.HasAgentConfigs(Interface?.Agent)
            && MaaTasker != null)
        {
            LoggerHelper.Info("Android Agent session will be recreated before this task queue.");
            SetTasker();
        }

        var runId = 0L;
        _currentRunId = 0L;
        if (!onlyStart)
        {
            tasks ??= new List<DragItemViewModel>();
            _tempTasks = tasks;
            runId = ViewModel?.BeginTaskRun(tasks, retainCompletedStates, retainedCompletedTasks) ?? 0;
            _currentRunId = runId;
            LoggerHelper.Info($"准备执行任务队列：任务数量={tasks.Count}");
            var taskAndParams = tasks.Select((task, index) => CreateNodeAndParam(task, index + 1, runId)).ToList();
            InitializeConnectionTasksAsync(token);
            AddCoreTasksAsync(taskAndParams, token);
        }

        AddPostTasksAsync(onlyStart, checkUpdate, token);
        _taskQueueTotal = TaskQueue.Count;
        if (_taskQueueTotal > 0)
        {
            SetTaskbarProgress(0, _taskQueueTotal);
        }
        else
        {
            ClearTaskbarProgress();
        }

        if (!onlyStart)
        {
            var telemetryTaskNames = (tasks ?? [])
                .Select(task => task.InterfaceItem?.Name ?? task.Name ?? "unknown")
                .ToList();
            var controllerType = ViewModel?.CurrentController ?? MaaControllerTypes.None;
            TelemetryService.StartRun(
                InstanceId,
                telemetryTaskNames,
                ViewModel?.GetCurrentControllerName(),
                controllerType.ToJsonKey());
        }

        TaskQueueResult queueResult = default;
        try
        {
            await TaskManager.RunCancellableTaskAsync(async () =>
            {
                queueResult = await ExecuteTasks(token);
                // 完成提示、完成后操作与 --quit-after-run 都排在 Stop 之后，先让窗口收尾完成。
                await ReleaseQueueHoldAndWaitAsync("queue_end", token);
            }, token: token, name: "启动任务", catchException: false);
        }
        finally
        {
            await ReleaseQueueHoldAndWaitAsync("queue_exit", token);
            if (!onlyStart)
            {
                TelemetryService.FinishRun(InstanceId, token.IsCancellationRequested ? MFATask.MFATaskStatus.STOPPED : Status);
                ViewModel?.FinalizeTaskRun(runId);
            }
        }

        if (!token.IsCancellationRequested)
        {
            var runSummary = !onlyStart
                ? ViewModel?.BuildTaskRunSummary(runId, Status != MFATask.MFATaskStatus.FAILED,
                    _startTime is { } startTime ? DateTime.Now - startTime : null)
                : null;
            Stop(Status, true, onlyStart, queueCompleted: queueResult.QueueCompleted, runSummary: runSummary);
        }
    }

    private readonly record struct TaskQueueResult(bool QueueCompleted);

    async private Task<TaskQueueResult> ExecuteTasks(CancellationToken token)
    {
        var completedWithFailures = false;
        while (!token.IsCancellationRequested && TaskQueue.TryDequeue(out var task))
        {
            // 占位只跨「MaaFW 任务 → MaaFW 任务」的边界。进入 modal 等待或非 MaaFW 任务（前后置脚本、检查更新）前先放行，
            // 让内核按队列结束收尾，弹窗与脚本面对的是已恢复的窗口。
            if (_isWaitingForModal || task.Type != MFATask.MFATaskType.MAAFW)
                await ReleaseQueueHoldAndWaitAsync(_isWaitingForModal ? "modal" : "non_maafw_task", token);

            // 等待 modal 弹窗确认（display=modal 时任务队列暂停推进）
            while (_isWaitingForModal && !token.IsCancellationRequested)
            {
                await Task.Delay(100, token);
            }
            if (token.IsCancellationRequested) break;

            var result = await task.Run(token);
            if (result.Status == MFATask.MFATaskStatus.FAILED)
            {
                completedWithFailures = true;
                if (result.ContinueQueue)
                    continue;
            }

            if (result.Status != MFATask.MFATaskStatus.SUCCEEDED)
            {
                Status = result.Status;
                return new TaskQueueResult(false);
            }
        }
        if (Status == MFATask.MFATaskStatus.NOT_STARTED)
            Status = token.IsCancellationRequested
                ? MFATask.MFATaskStatus.STOPPED
                : completedWithFailures
                    ? MFATask.MFATaskStatus.FAILED
                    : MFATask.MFATaskStatus.SUCCEEDED;

        return new TaskQueueResult(!token.IsCancellationRequested);
    }

    public class NodeAndParam
    {
        public int Index { get; set; }
        public string? Name { get; set; }
        public string? Entry { get; set; }
        public int? Count { get; set; }

        // public Dictionary<string, MaaNode>? Tasks
        // {
        //     get;
        //     set;
        // }
        public string? Param { get; set; }
        public DragItemViewModel? SourceItem { get; set; }
        public long RunId { get; set; }
    }

    private static void MergeAdvancedParams(MaaToken taskModels,
        List<MaaInterface.MaaInterfaceSelectAdvanced>? advanceds)
    {
        if (advanceds == null)
            return;

        foreach (var selectAdvanced in advanceds)
        {
            if (Interface?.Advanced?.TryGetValue(selectAdvanced.Name ?? string.Empty, out var interfaceAdvanced) == true)
            {
                var inputValues = selectAdvanced.Data
                    .Where(kv => kv.Value != null)
                    .ToDictionary(kv => kv.Key, kv => kv.Value!);
                selectAdvanced.PipelineOverride = interfaceAdvanced.GenerateProcessedPipeline(inputValues);
            }

            if (!string.IsNullOrWhiteSpace(selectAdvanced.PipelineOverride) && selectAdvanced.PipelineOverride != "{}")
            {
                var param = OptionParameterMerger.DeserializePipelineOverrideJsonc(selectAdvanced.PipelineOverride);
                taskModels.Merge(param);
            }
        }
    }

    private string SerializeTaskParams(MaaToken taskModels)
    {
        // var settings = new JsonSerializerSettings
        // {
        //     Formatting = Formatting.Indented,
        //     NullValueHandling = NullValueHandling.Ignore,
        //     DefaultValueHandling = DefaultValueHandling.Ignore
        // };

        try
        {
            return taskModels.ToString();
            //     return JsonConvert.SerializeObject(taskModels.Tokens, settings);
        }
        catch (Exception)
        {
            return "{}";
        }
    }

    private NodeAndParam CreateNodeAndParam(DragItemViewModel task, int index, long runId)
    {
        var taskModels = JsonConvert.DeserializeObject<Dictionary<string, JToken>>(JsonConvert.SerializeObject(task.InterfaceItem?.PipelineOverride ?? new Dictionary<string, JToken>(), new JsonSerializerSettings()
        {
            Formatting = Formatting.Indented,
            NullValueHandling = NullValueHandling.Ignore,
            DefaultValueHandling = DefaultValueHandling.Ignore
        })).ToMaaToken();

        // PI v2.3.0 合并顺序：global_option(+setting) < resource.option < controller.option < task.option
        OptionParameterMerger.MergeScopes(taskModels, Interface,
            GetCurrentControllerNameForOptionMerge(), ViewModel?.CurrentResource,
            GetEffectiveGlobalSelectOptions(),
            GetCurrentResourceSelectOptions(),
            GetCurrentInterfaceController()?.SelectOptions,
            task.InterfaceItem?.Option);
        MergeAdvancedParams(taskModels, task.InterfaceItem?.Advanced);

        var taskParams = SerializeTaskParams(taskModels);
        // var settings = new JsonSerializerSettings
        // {
        //     Formatting = Formatting.Indented,
        //     NullValueHandling = NullValueHandling.Ignore,
        //     DefaultValueHandling = DefaultValueHandling.Ignore
        // };
        // var json = JsonConvert.SerializeObject(Instance.BaseNodes, settings);
        //
        // var tasks = JsonConvert.DeserializeObject<Dictionary<string, MaaNode>>(json, settings);
        // tasks = tasks.MergeMaaNodes(taskModels);
        var logParams = Interface?.Option?.Values.Any(option => option.Inputs?.Any(input => input.IsPassword) == true) == true
            ? "[REDACTED]" : taskParams;
        LoggerHelper.Info($"[任务管线合并] 任务#{index} 名称=[{task.Name ?? task.InterfaceItem?.Name ?? "<未命名>"}] 入口=[{task.InterfaceItem?.Entry ?? "<空>"}] 参数={logParams}");
        return new NodeAndParam
        {
            Index = index,
            Name = task.Name,
            Entry = task.InterfaceItem?.Entry,
            Count = task.InterfaceItem?.Repeatable == true ? (task.InterfaceItem?.RepeatCount ?? 1) : 1,
            // Tasks = tasks,
            Param = taskParams,
            SourceItem = task,
            RunId = runId
        };
    }

    /// <summary>
    /// 当前实例生效的全局级选项：合并 global_option 与仅在 setting.option 声明的选项（按名称去重，global_option 优先）
    /// </summary>
    private List<MaaInterface.MaaInterfaceSelectOption>? GetEffectiveGlobalSelectOptions()
    {
        var baseGlobals = ViewModel?.GlobalSelectOptions is { Count: > 0 } instanceGlobals
            ? instanceGlobals
            : Interface?.GlobalSelectOptions;
        var settingBuckets = ViewModel?.SettingSectionOptions;

        if (settingBuckets is not { Count: > 0 })
            return baseGlobals;

        var merged = new List<MaaInterface.MaaInterfaceSelectOption>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var opt in baseGlobals ?? [])
        {
            if (!string.IsNullOrWhiteSpace(opt.Name) && seen.Add(opt.Name))
                merged.Add(opt);
        }
        foreach (var bucket in settingBuckets.Values)
        {
            foreach (var opt in bucket)
            {
                if (!string.IsNullOrWhiteSpace(opt.Name) && seen.Add(opt.Name))
                    merged.Add(opt);
            }
        }
        return merged.Count > 0 ? merged : null;
    }

    /// <summary>
    /// 当前资源的 resource.option 取值：优先任务列表中资源设置项的用户选择
    /// </summary>
    private List<MaaInterface.MaaInterfaceSelectOption>? GetCurrentResourceSelectOptions()
    {
        // 获取当前资源
        var currentResourceName = ViewModel?.CurrentResource;
        var currentResource = ViewModel?.CurrentResources
            .FirstOrDefault(r => r.Name == currentResourceName);

        if (currentResource?.SelectOptions == null || currentResource.SelectOptions.Count == 0)
            return null;

        // 查找任务列表中的资源设置项，获取用户选择的值
        var resourceOptionItem = ViewModel?.TaskItemViewModels
            .FirstOrDefault(t => t.IsResourceOptionItem && t.ResourceItem?.Name == currentResourceName);

        return resourceOptionItem?.ResourceItem?.SelectOptions ?? currentResource.SelectOptions;
    }

    private string? GetCurrentControllerNameForOptionMerge()
    {
        return ViewModel?.GetCurrentControllerName() ?? GetCurrentInterfaceController()?.Name;
    }

    private void InitializeConnectionTasksAsync(CancellationToken token)
    {
        TaskQueue.Enqueue(CreateMFATask(LangKeys.Prescript.ToLocalization(), async () =>
        {
            await TaskManager.RunCancellableTaskAsync(async () => await RunScript(), token: token, name: "启动附加开始脚本");
        }));

        TaskQueue.Enqueue(CreateMFATask(LangKeys.Connection.ToLocalization(), async () =>
        {
            await HandleDeviceConnectionAsync(token);
            LoggerHelper.Info($"[TaskTargetReady] {DescribeAdbConnectionTarget()}");
        }));

        TaskQueue.Enqueue(CreateMFATask(LangKeys.PerformanceBenchmark.ToLocalization(), async () =>
        {
            await MeasureScreencapPerformanceAsync(token);
        }));
    }

    public async Task MeasureScreencapPerformanceAsync(CancellationToken token)
    {
        await TaskManager.RunCancellableTaskAsync(async () =>
        {
            token.ThrowIfCancellationRequested();
            await MeasureExecutionTimeAsync(async () =>
            {
                token.ThrowIfCancellationRequested();
                MaaTasker?.Controller.Screencap().Wait();
            });
        }, token: token, name: "截图测试");
    }

    async private Task HandleDeviceConnectionAsync(CancellationToken token, bool showMessage = true)
    {
        await _connectionGate.WaitAsync(token);
        Interlocked.Exchange(ref _isConnecting, 1);

        var previousSuppressConnectionAttemptErrorToast = _suppressConnectionAttemptErrorToast;
        _suppressConnectionAttemptErrorToast = true;

        try
        {
            var controllerType = ViewModel?.CurrentController ?? MaaControllerTypes.Adb;
            if (controllerType == MaaControllerTypes.Win32
                && ViewModel is { CurrentDevice: not null }
                && !ViewModel.IsCurrentWin32WindowValid())
            {
                LoggerHelper.Info("检测到 Win32 目标窗口已失效，释放旧控制器并重新发现窗口。");
                ViewModel.InvalidateCurrentWin32Window();
                SetTasker();
            }

            if (ViewModel?.IsConnected == true && HasReusableMainTasker())
            {
                return;
            }

            if (ViewModel?.IsConnected == true && MaaTasker?.Controller?.IsConnected != true)
            {
                LoggerHelper.Warning("检测到 UI 连接状态与底层控制器状态不一致，准备重新建立连接。");
                ViewModel.SetConnected(false);
            }

            // Android interfaces commonly declare an ADB controller for compatibility,
            // but the registered platform factory owns the complete connection lifecycle.
            var isPlatformController = PlatformControllerFactory.CanInitializeWithoutDevice;
            var isAdb = controllerType == MaaControllerTypes.Adb && !isPlatformController;
            var isPlayCover = controllerType == MaaControllerTypes.PlayCover;
            var strictRecoveryTarget = isAdb && ShouldStrictMatchSavedAdbTarget();
            ViewModel?.SetAdbRecoverySelectionLock(strictRecoveryTarget);
            var targetKey = controllerType switch
            {
                MaaControllerTypes.Adb when !isPlatformController => LangKeys.Emulator,
                MaaControllerTypes.Win32 => LangKeys.Window,
                MaaControllerTypes.PlayCover => LangKeys.TabPlayCover,
                _ => LangKeys.Window
            };
            var beforeTask = InstanceConfiguration.GetValue(ConfigurationKeys.BeforeTask, "None");
            var delayFingerprintMatching = beforeTask.Contains("StartupSoftware", StringComparison.OrdinalIgnoreCase);

            if (showMessage)
                AddLogByKey(LangKeys.ConnectingTo, (IBrush?)null, true, true, targetKey);
            else
                ToastHelper.Info(LangKeys.Tip.ToLocalization(), LangKeys.ConnectingTo.ToLocalizationFormatted(true, targetKey));

            if (isAdb)
            {
                await EnsureAdbTargetReadyAsync(token, showMessage, delayFingerprintMatching);
            }

            // A Win32 HWND is only valid for the lifetime of its window. If the
            // selected window was closed and recreated, rediscover it before
            // creating a controller instead of passing the stale handle on.
            if (controllerType == MaaControllerTypes.Win32
                && ViewModel is { CurrentDevice: not null }
                && !ViewModel.IsCurrentWin32WindowValid())
            {
                ViewModel.InvalidateCurrentWin32Window();
                await Task.Run(() => ViewModel.AutoDetectDevice(token, showToast: false), token);
            }

            if (!isPlatformController && !isPlayCover && ViewModel?.CurrentDevice == null && InstanceConfiguration.GetValue(ConfigurationKeys.AutoDetectOnConnectionFailed, true) && !delayFingerprintMatching)
                ViewModel?.TryReadAdbDeviceFromConfig(false, true, true, false, strictRecoveryTarget, token);

            var tuple = await TryConnectAsync(token);
            var connected = tuple.Item1;
            var shouldRetry = tuple.Item3;

            if (!connected && isAdb && !tuple.Item2 && shouldRetry)
            {
                connected = await HandleAdbConnectionAsync(token, showMessage);
            }
            else if (!connected && controllerType == MaaControllerTypes.Win32 && !tuple.Item2 && shouldRetry)
            {
                await RetryConnectionAsync(token, showMessage, StartSoftware, LangKeys.TryToStartGame,
                    InstanceConfiguration.GetValue(ConfigurationKeys.RetryOnDisconnectedWin32, false),
                    () =>
                    {
                        if (InstanceConfiguration.GetValue(ConfigurationKeys.AutoDetectOnConnectionFailed, true))
                            ViewModel?.TryReadAdbDeviceFromConfig(false, true, true, false, token: token);
                    });
            }

            token.ThrowIfCancellationRequested();

            if (!connected)
            {
                _suppressConnectionAttemptErrorToast = previousSuppressConnectionAttemptErrorToast;
                if (!tuple.Item2 && shouldRetry)
                    HandleConnectionFailureAsync(controllerType, token);
                var connectionException = new InvalidOperationException(ConnectionFailedAfterAllRetriesMessage);
                connectionException.Data["controller.type"] = controllerType.ToString();
                // Exhausted connection retries are a user/device state, not an application
                // exception. Keep the task failure detail without creating a Sentry issue.
                TelemetryService.RecordTaskFailure(InstanceId, "connection_failed", "connection", "retries_exhausted");
                throw connectionException;
            }

            if (isAdb)
            {
                ViewModel?.SetAdbRecoverySelectionLock(false);
                if (ViewModel is { } viewModel)
                    await viewModel.SyncCurrentAdbSelectionToActiveConfigAsync(token);
            }

            ViewModel?.SetConnected(true);
        }
        finally
        {
            ViewModel?.SetAdbRecoverySelectionLock(false);
            _suppressConnectionAttemptErrorToast = previousSuppressConnectionAttemptErrorToast;
            Interlocked.Exchange(ref _isConnecting, 0);
            _connectionGate.Release();
        }
    }

    private async Task EnsureAdbTargetReadyAsync(CancellationToken token, bool showMessage, bool delayFingerprintMatching)
    {
        if (ViewModel == null)
            return;

        var strictRecoveryTarget = ShouldStrictMatchSavedAdbTarget();

        if (InstanceConfiguration.GetValue(ConfigurationKeys.AutoDetectOnConnectionFailed, true) && !delayFingerprintMatching)
        {
            ViewModel.TryReadAdbDeviceFromConfig(false, true, true, false, strictRecoveryTarget, token);
            if (!string.IsNullOrWhiteSpace(Config.AdbDevice.AdbSerial))
                return;
        }

        var hasValidAdbSerial = !string.IsNullOrWhiteSpace(Config.AdbDevice.AdbSerial);
        if (hasValidAdbSerial)
            return;

        if (InstanceConfiguration.GetValue(ConfigurationKeys.AutoDetectOnConnectionFailed, true) && !delayFingerprintMatching)
        {
            ViewModel.TryReadAdbDeviceFromConfig(false, true, true, false, strictRecoveryTarget, token);
            hasValidAdbSerial = !string.IsNullOrWhiteSpace(Config.AdbDevice.AdbSerial);
            if (hasValidAdbSerial)
                return;
        }

        if (!InstanceConfiguration.GetValue(ConfigurationKeys.RetryOnDisconnected, false))
            return;

        if (!CanStartSoftware(out var reason))
        {
            LoggerHelper.Warning($"连接前跳过自动启动模拟器：{reason}");
            return;
        }

        LoggerHelper.Info("ADB 连接目标为空，首次连接前尝试先启动模拟器。");
        await RetryConnectionAsync(token, showMessage, StartSoftware, LangKeys.TryToStartEmulator, true, () =>
        {
            if (InstanceConfiguration.GetValue(ConfigurationKeys.AutoDetectOnConnectionFailed, true))
                ViewModel.TryReadAdbDeviceFromConfig(false, true, true, false, true, token);
        });
    }

    async private Task<bool> HandleAdbConnectionAsync(CancellationToken token, bool showMessage = true)
    {
        bool connected = false;
        var strictRecoveryTarget = ShouldStrictMatchSavedAdbTarget();
        var retrySteps = new List<Func<CancellationToken, Task<bool>>>
        {
            async t =>
            {
                if (!InstanceConfiguration.GetValue(ConfigurationKeys.RetryOnDisconnected, false))
                    return false;

                if (!CanStartSoftware(out var reason))
                {
                    LoggerHelper.Warning($"ADB 连接失败后跳过自动启动模拟器：{reason}");
                    return false;
                }

                LoggerHelper.Warning("ADB 连接失败，正在尝试启动模拟器并刷新设备目标。");
                return await RetryConnectionAsync(t, showMessage, StartSoftware, LangKeys.TryToStartEmulator, true,
                    () => ViewModel?.TryReadAdbDeviceFromConfig(false, true,
                        InstanceConfiguration.GetValue(ConfigurationKeys.AutoDetectOnConnectionFailed, true), false, strictRecoveryTarget, t));
            },
            async t => await RetryConnectionAsync(t, showMessage, ReconnectByAdb, LangKeys.TryToReconnect),
            async t => await RetryConnectionAsync(t, showMessage, RestartAdb, LangKeys.RestartAdb, InstanceConfiguration.GetValue(ConfigurationKeys.AllowAdbRestart, true)),
            async t => await RetryConnectionAsync(t, showMessage, HardRestartAdb, LangKeys.HardRestartAdb, InstanceConfiguration.GetValue(ConfigurationKeys.AllowAdbHardRestart, true))
        };

        foreach (var step in retrySteps)
        {
            if (token.IsCancellationRequested) break;
            connected = await step(token);
            if (connected) break;
        }

        return connected;
    }

    private bool ShouldStrictMatchSavedAdbTarget()
    {
        return (ViewModel?.CurrentController ?? MaaControllerTypes.Adb) == MaaControllerTypes.Adb
            && InstanceConfiguration.GetValue(ConfigurationKeys.RememberAdb, true)
            && InstanceConfiguration.TryGetValue(ConfigurationKeys.AdbDevice, out AdbDeviceInfo _,
                new UniversalEnumConverter<AdbInputMethods>(), new UniversalEnumConverter<AdbScreencapMethods>())
            && InstanceConfiguration.GetValue(ConfigurationKeys.RetryOnDisconnected, false)
            && CanStartSoftware(out _);
    }

    async private Task<bool> RetryConnectionAsync(CancellationToken token, bool showMessage, Func<Task> action, string logKey, bool enable = true, Action? other = null)
    {
        if (!enable) return false;
        token.ThrowIfCancellationRequested();
        if (showMessage)
            AddLog(LangKeys.ConnectFailed.ToLocalization() + "\n" + logKey.ToLocalization(), UiLogLevel.Warning, (IBrush?)null);
        else
            ToastHelper.Info(LangKeys.ConnectFailed.ToLocalization(), logKey.ToLocalization());
        await action();
        token.ThrowIfCancellationRequested();
        other?.Invoke();
        var tuple = await TryConnectAsync(token);
        // 如果不应该重试（Agent启动失败或资源加载失败），直接返回 false
        if (!tuple.Item3)
        {
            return false;
        }
        return tuple.Item1;
    }

    async private Task<(bool, bool, bool)> TryConnectAsync(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var tuple = await GetTaskerAndBoolAsync(token);
        return (tuple.Item1 is { IsInitialized: true }, tuple.Item2, tuple.Item3);
    }

    private void HandleConnectionFailureAsync(MaaControllerTypes controllerType, CancellationToken token)
    {
        // 如果 token 已取消，不需要再调用 Stop，因为已经在其他地方处理了
        if (token.IsCancellationRequested)
        {
            LoggerHelper.Info("处理连接失败时发现令牌已取消，跳过 Stop 调用。");
            return;
        }
        AddLogByKey(LangKeys.ConnectFailed, UiLogLevel.Error, (IBrush?)null);
        ViewModel?.SetConnected(false);
        var targetKey = controllerType switch
        {
            MaaControllerTypes.Adb => LangKeys.Emulator,
            MaaControllerTypes.Win32 => LangKeys.Window,
            MaaControllerTypes.PlayCover => LangKeys.TabPlayCover,
            _ => LangKeys.Window
        };
        ToastHelper.Warn(LangKeys.Warning_CannotConnect.ToLocalizationFormatted(true, targetKey));
        Stop(MFATask.MFATaskStatus.STOPPED);
    }


    private void AddCoreTasksAsync(List<NodeAndParam> taskAndParams, CancellationToken token)
    {
        foreach (var task in taskAndParams)
        {
            TaskQueue.Enqueue(CreateMaaFWTask(task.Name,
                async () =>
                {
                    token.ThrowIfCancellationRequested();
                    // if (task.Tasks != null)
                    //     NodeDictionary = task.Tasks;
                    return await TryRunTasksAsync(MaaTasker, task.Entry, task.Param, token);
                }, task.Count ?? 1, task.SourceItem, task.RunId
            ));
        }
    }

    async private Task<MaaJobStatus> TryRunTasksAsync(MaaTasker? maa, string? task, string? param, CancellationToken token)
    {
        if (maa == null || task == null) return MaaJobStatus.Invalid;

        // Bootstrap the first boundary before posting a potentially instant
        // real task. Later boundaries are already protected by the previous hold.
        if (ShouldUseQueueHold(maa) && _queueHold.Outstanding == null)
            _queueHold.Replace(PostQueueHold(maa, param));
        var job = maa.AppendTask(task, param ?? "{}");
        // 先投真任务、再投它的占位、最后放行上一个占位：内核在任务之间看到的队列始终不空。
        // 真任务没投进去时保留上一个占位，由下一个真任务或队列收尾放行。
        if (job.Id != 0)
            _queueHold.Replace(ShouldUseQueueHold(maa) ? PostQueueHold(maa, param) : null);
        TelemetryService.SetActiveTaskId(InstanceId, job.Id);
        return await TaskManager.RunTaskAsync(() => job.Wait(), token, (ex) => throw ex,
            name: "队列任务", catchException: true, shouldLog: false);
    }

    #region 队列占位任务

    // 设为 0/false/off 可在不换构建的前提下关闭占位，供现场对照。
    private static readonly bool QueueHoldDisabledByEnvironment =
        Environment.GetEnvironmentVariable("MFAA_QUEUE_HOLD") is { } queueHoldSwitch
        && (queueHoldSwitch == "0"
            || queueHoldSwitch.Equals("false", StringComparison.OrdinalIgnoreCase)
            || queueHoldSwitch.Equals("off", StringComparison.OrdinalIgnoreCase));

    private readonly QueueHoldCoordinator _queueHold = new();
    private MaaTasker? _queueHoldTasker;
    private int _queueHoldAnnounced;
    private int _queueHoldPostFailureLogged;

    /// <summary>
    /// 只在 Win32 控制器启用：伪最小化随 inactive 撤销的问题只存在于 Win32；
    /// 占位动作也只在成功注册过它的 Tasker 上投递。
    /// </summary>
    private bool ShouldUseQueueHold(MaaTasker maa)
    {
        return !QueueHoldDisabledByEnvironment
            && OperatingSystem.IsWindows()
            && ViewModel?.CurrentController == MaaControllerTypes.Win32
            && ReferenceEquals(maa, _queueHoldTasker);
    }

    private QueueHoldTicket? PostQueueHold(MaaTasker maa, string? param)
    {
        var ticket = _queueHold.TryPost(
            (entry, pipelineOverride) => maa.AppendTask(entry, pipelineOverride).Id,
            () => maa.IsRunning,
            param,
            out var failure);
        if (ticket == null)
        {
            if (Interlocked.Exchange(ref _queueHoldPostFailureLogged, 1) == 0)
                LoggerHelper.Warning($"队列占位任务投递失败，本次任务边界按原行为收尾：{failure}");
            return null;
        }

        if (Interlocked.Exchange(ref _queueHoldAnnounced, 1) == 0)
            LoggerHelper.Info("队列占位已启用：任务之间保持 Tasker 运行，队列结束时统一收尾。");
        return ticket;
    }

    private void ResetQueueHoldRunState()
    {
        Interlocked.Exchange(ref _queueHoldAnnounced, 0);
        Interlocked.Exchange(ref _queueHoldPostFailureLogged, 0);
    }

    /// <summary>
    /// 放行当前占位并等内核收尾（队列为空时含一次 inactive）。
    /// 已取消时只放行不等待：停止流程会等内核停稳，这里再等只会推迟 IsTaskRunActive 清零、挡住紧接着的重新启动。
    /// </summary>
    private async Task ReleaseQueueHoldAndWaitAsync(string reason, CancellationToken token)
    {
        var ticket = _queueHold.ReleaseOutstanding();
        if (ticket == null || token.IsCancellationRequested)
            return;

        if (!await QueueHoldCoordinator.WaitForExitAsync(ticket, QueueHold.ExitWaitTimeout, TimeSpan.FromMilliseconds(20), token)
            && !token.IsCancellationRequested)
        {
            LoggerHelper.Warning($"放行队列占位后等待 Tasker 空闲失败（{reason}）：seq={ticket.Seq}, task_id={ticket.JobId}，停止任务执行器");
            // Do not report successful completion while the window may still
            // be held inactive. Stop explicitly and let the normal failure path run.
            Status = MFATask.MFATaskStatus.STOPPED;
            var runId = _taskRunGate.ActiveRunId;
            CancellationTokenSource.SafeCancel();
            // Internal cancellation has no user stop command to perform terminal cleanup.
            EnqueueCommand(() => StopInternal(runId, MFATask.MFATaskStatus.STOPPED,
                true, false, false, null, holdTimeout: true));
        }
    }

    private static bool IsQueueHoldCallback(JObject details)
    {
        return QueueHold.IsHoldNode(details["name"]?.ToString())
            || QueueHold.IsHoldNode(details["entry"]?.ToString());
    }

    #endregion

    async private Task RunScript(string str = "Prescript")
    {
        await ScriptRunner.RunScriptAsync(str, InstanceConfiguration);
    }

    private void AddPostTasksAsync(bool onlyStart, bool checkUpdate, CancellationToken token)
    {
        if (!onlyStart)
        {
            TaskQueue.Enqueue(CreateMFATask(LangKeys.Postscript.ToLocalization(), async () =>
            {
                await TaskManager.RunCancellableTaskAsync(async () => await RunScript("Post-script"), token: token, name: "启动附加结束脚本");
            }));
        }
        if (checkUpdate)
        {
            TaskQueue.Enqueue(CreateMFATask(LangKeys.CheckUpdate.ToLocalization(), async () =>
            {
                await VersionChecker.CheckAsync();
            }, isUpdateRelated: true));
        }
    }

    private MFATask CreateMaaFWTask(string? name, Func<Task<MaaJobStatus>> action, int count = 1,
        DragItemViewModel? sourceItem = null, long runId = 0)
    {
        return new MFATask
        {
            Name = name,
            Count = count,
            Type = MFATask.MFATaskType.MAAFW,
            MaaAction = action,
            OwnerViewModel = ViewModel,
            SourceItem = sourceItem,
            RunId = runId,
            ContinueOnError = InstanceConfiguration.GetValue(ConfigurationKeys.ContinueRunningWhenError, true)
        };
    }

    private MFATask CreateMFATask(string? name, Func<Task> action, bool isUpdateRelated = false)
    {
        return new MFATask
        {
            IsUpdateRelated = isUpdateRelated,
            Name = name,
            Type = MFATask.MFATaskType.MFA,
            Action = action,
            OwnerViewModel = ViewModel
        };
    }

    private static void SetTaskbarProgress(int completed, int total)
    {
        if (!OperatingSystem.IsWindows())
            return;
        try
        {
            TaskbarManager.Instance.SetProgressState(TaskbarProgressBarState.Normal);
            TaskbarManager.Instance.SetProgressValue(completed, total);
        }
        catch
        {
        }
    }

    private static void ClearTaskbarProgress()
    {
        if (!OperatingSystem.IsWindows())
            return;
        try
        {
            TaskbarManager.Instance.SetProgressState(TaskbarProgressBarState.NoProgress);
        }
        catch
        {
        }
    }

    #endregion

    #region 停止任务

    internal static readonly TimeSpan TaskRunStopTimeout = TimeSpan.FromSeconds(30);

    public void Stop(MFATask.MFATaskStatus status, bool finished = false, bool onlyStart = false,
        Action? action = null, bool queueCompleted = false, TaskRunSummary? runSummary = null)
    {
        lock (_commandThreadLock)
        {
            var runId = _taskRunGate.ActiveRunId;
            EnqueueCommand(() => StopInternal(runId, status, finished, onlyStart, queueCompleted, action, runSummary));
        }
    }

    private async Task StopInternal(long runId, MFATask.MFATaskStatus status, bool finished, bool onlyStart,
        bool queueCompleted, Action? action, TaskRunSummary? runSummary = null, bool holdTimeout = false)
    {
        if (_taskRunGate.ActiveRunId != runId || (finished && !holdTimeout && CancellationTokenSource?.IsCancellationRequested == true))
            return;

        using var logScope = BeginInstanceLogScope("StopTask", "Worker");
        LoggerHelper.Info("停止前状态：" + Status);
        ResetActionFailedCount();
        ClearTaskbarProgress();
        _taskQueueTotal = 0;

        if (!ShouldProcessStop(finished))
        {
            ToastHelper.Warn(LangKeys.NoTaskToStop.ToLocalization());
            TaskQueue.Clear();
            return;
        }

        Status = MFATask.MFATaskStatus.STOPPING;
        ViewModel?.SetAdbRecoverySelectionLock(false);
        DispatcherHelper.PostOnMainThread(() =>
        {
            if (ViewModel != null)
                ViewModel.ToggleEnable = false;
        });

        if (!finished && runId != 0)
            _ = ReportSlowStopAsync(runId);

        try
        {
            var isUpdateRelated = TaskQueue.Any(task => task.IsUpdateRelated);
            ViewModel?.SetCurrentTaskName(string.Empty);
            MainTaskerSession<MaaTasker>? session;
            AgentSession<AgentContext> agents;
            lock (_mainTaskerInitLock)
            {
                session = _mainSession;
                agents = _agents;
            }
            CancelOperations();
            TaskQueue.Clear();
            _queueHold.ReleaseOutstanding();

            if (!finished)
                AddLogByKey(LangKeys.Stopping, (IBrush?)null);

            var stopResult = MaaJobStatus.Succeeded;
            if (session != null && status == MFATask.MFATaskStatus.STOPPED)
            {
                const int maxRetries = 10;
                for (var attempt = 1; attempt <= maxRetries; attempt++)
                {
                    LoggerHelper.Info($"正在尝试停止任务执行器，第 {attempt} 次。");
                    stopResult = await session.StopAsync() ? MaaJobStatus.Succeeded : MaaJobStatus.Failed;
                    LoggerHelper.Info($"第 {attempt} 次停止任务执行器返回：{stopResult}。");
                    if (stopResult == MaaJobStatus.Succeeded || attempt == maxRetries)
                        break;
                    await Task.Delay(500);
                }
            }

            if (session != null && status == MFATask.MFATaskStatus.STOPPED
                && stopResult == MaaJobStatus.Succeeded && !agents.IsReady)
                agents.Stop();

            if (action is { } callback && runId != 0)
            {
                action = () => _taskRunGate.TryAfterRun(runId, () => DispatcherHelper.PostOnMainThread(() =>
                {
                    if (!_isClosed && !IsTaskRunActive)
                    {
                        if (ViewModel != null)
                            ViewModel.IsRunning = TaskQueue.Count > 0;
                        callback();
                    }
                }));
            }
            HandleStopResult(status, stopResult, onlyStart, queueCompleted, action, isUpdateRelated, runSummary);
            DispatcherHelper.PostOnMainThread(() => Instances.RootViewModel.Idle = true);
        }
        catch (Exception ex)
        {
            HandleStopException(ex);
        }
        finally
        {
            Status = status;
            DispatcherHelper.PostOnMainThread(() =>
            {
                if (ViewModel != null)
                    ViewModel.ToggleEnable = true;
            });
        }
    }

    private async Task ReportSlowStopAsync(long runId)
    {
        await Task.Delay(TaskRunStopTimeout);
        if (_taskRunGate.IsCurrent(runId))
        {
            LoggerHelper.Warning($"任务链仍在等待旧的执行器结束（run={runId}）。");
            AddLog("任务仍在停止，旧执行器退出后才能再次启动该实例。", Brushes.Orange);
        }
    }

    private void CancelOperations()
    {
        SetWaitingForModal(false);
        _emulatorCancellationTokenSource?.SafeCancel();
        CancellationTokenSource.SafeCancel();
    }

    private bool ShouldProcessStop(bool finished)
    {
        return CancellationTokenSource?.IsCancellationRequested == false
            || finished;
    }

    private void HandleStopResult(MFATask.MFATaskStatus status, MaaJobStatus success, bool onlyStart,
        bool queueCompleted = false, Action? action = null, bool isUpdateRelated = false, TaskRunSummary? runSummary = null)
    {
        if (success == MaaJobStatus.Succeeded)
        {
            DisplayTaskCompletionMessage(status, onlyStart, queueCompleted, action, runSummary);
        }
        else if (success == MaaJobStatus.Invalid)
        {
            AddLog(LangKeys.StoppingInternalTask.ToLocalization(), (IBrush?)null);
        }
        else
        {
            ToastHelper.Error(LangKeys.StoppingFailed.ToLocalization());
        }
        if (isUpdateRelated)
        {
            VersionChecker.Check();
        }
        _tempTasks = [];
    }

    private void DisplayTaskCompletionMessage(MFATask.MFATaskStatus status, bool onlyStart = false,
        bool queueCompleted = false, Action? action = null, TaskRunSummary? runSummary = null)
    {
        if (Interlocked.Exchange(ref _stopCompletionMessageHandled, 1) == 1)
        {
            action?.Invoke();
            _startTime = null;
            return;
        }

        if (status == MFATask.MFATaskStatus.FAILED)
        {
            ToastHelper.Info(LangKeys.TaskFailed.ToLocalization());
            AddLogByKey(LangKeys.TaskFailed, UiLogLevel.Error, (IBrush?)null);
            ExternalNotificationHelper.ExternalNotificationAsync(BuildExternalNotificationMessage(false, runSummary));

            if (!onlyStart)
                HandleAfterTaskOperation();
        }
        else if (status == MFATask.MFATaskStatus.STOPPED)
        {
            TaskManager.RunTask(() =>
            {
                Task.Delay(400).ContinueWith(_ =>
                {

                    ToastHelper.Info(LangKeys.TaskStopped.ToLocalization());
                    AddLogByKey(LangKeys.TaskAbandoned, (IBrush?)null);
                });
            });
        }
        else
        {
            if (!onlyStart)
            {
                var list = _tempTasks.Count > 0 ? _tempTasks : ViewModel?.TaskItemViewModels.ToList() ?? new List<DragItemViewModel>();
                list.Where(t => t.IsCheckedWithNull == null && !t.IsTaskSupported).ToList().ForEach(d => d.IsCheckedWithNull = false);

                if (_startTime != null)
                {
                    var elapsedTime = DateTime.Now - (DateTime)_startTime;
                    ToastNotification.Show(LangKeys.TaskCompleted.ToLocalization(), LangKeys.TaskAllCompletedWithTime.ToLocalizationFormatted(false, ((int)elapsedTime.TotalHours).ToString(),
                        ((int)elapsedTime.TotalMinutes % 60).ToString(), ((int)elapsedTime.TotalSeconds % 60).ToString()));
                }
                else
                {
                    ToastNotification.Show(LangKeys.TaskCompleted.ToLocalization());
                }
            }

            if (_startTime != null)
            {
                var elapsedTime = DateTime.Now - (DateTime)_startTime;
                AddLogByKey(LangKeys.TaskAllCompletedWithTime, (IBrush?)null, true, true, ((int)elapsedTime.TotalHours).ToString(),
                    ((int)elapsedTime.TotalMinutes % 60).ToString(), ((int)elapsedTime.TotalSeconds % 60).ToString());
            }
            else
            {
                AddLogByKey(LangKeys.TaskAllCompleted, (IBrush?)null);
            }
            if (!onlyStart)
            {
                ExternalNotificationHelper.ExternalNotificationAsync(BuildExternalNotificationMessage(true, runSummary));
                HandleAfterTaskOperation();
            }
        }
        action?.Invoke();
        _startTime = null;
    }

    private static string BuildExternalNotificationMessage(bool isSuccess, TaskRunSummary? summary)
    {
        var settings = Instances.ExternalNotificationSettingsUserControlModel;
        var options = new ExternalNotificationMessageOptions(
            settings.IncludeTaskList,
            settings.EnabledCustom,
            settings.CustomSuccessText,
            settings.CustomFailureText);

        var successHeader = summary?.Elapsed is { } elapsed
            ? LangKeys.TaskAllCompletedWithTime.ToLocalizationFormatted(
                false,
                ((int)elapsed.TotalHours).ToString(),
                ((int)elapsed.TotalMinutes % 60).ToString(),
                ((int)elapsed.TotalSeconds % 60).ToString())
            : LangKeys.TaskAllCompleted.ToLocalization();

        var failureHeader = summary?.Elapsed is { } failElapsed
            ? $"{LangKeys.TaskFailed.ToLocalization()} ({(int)failElapsed.TotalHours}h {failElapsed.Minutes}m {failElapsed.Seconds}s)"
            : LangKeys.TaskFailed.ToLocalization();

        var labels = new ExternalNotificationLabels(
            DefaultSuccessHeader: successHeader,
            DefaultFailureHeader: failureHeader,
            SucceededLabel: LangKeys.ExternalNotificationSucceededTasks.ToLocalization(),
            FailedLabel: LangKeys.ExternalNotificationFailedTasks.ToLocalization(),
            SkippedLabel: LangKeys.ExternalNotificationSkippedTasks.ToLocalization(),
            MoreTasksFormatter: total => LangKeys.ExternalNotificationMoreTasks.ToLocalizationFormatted(false, total.ToString()));

        return ExternalNotificationMessageBuilder.Build(isSuccess, summary, options, labels);
    }

    public void HandleAfterTaskOperation()
    {
        var afterTask = InstanceConfiguration.GetValue(ConfigurationKeys.AfterTask, "None");
        switch (afterTask)
        {
            case "CloseMFA":
                Instances.ShutdownApplication();
                break;
            case "CloseEmulator":
                CloseSoftware(this);
                break;
            case "CloseEmulatorAndMFA":
                CloseSoftwareAndMFA(this);
                break;
            case "ShutDown":
                Instances.ShutdownSystem();
                break;
            case "ShutDownOnce":
                InstanceConfiguration.SetValue(ConfigurationKeys.AfterTask, "None");
                Instances.ShutdownSystem();
                break;
            case "CloseEmulatorAndRestartMFA":
                CloseSoftwareAndRestartMFA(this);
                break;
            case "RestartPC":
                Instances.RestartSystem();
                break;
        }
    }

    public static void CloseSoftwareAndRestartMFA(MaaProcessor? processor = null)
    {
        CloseSoftware(processor);
        Instances.RestartApplication();
    }

    public static void CloseSoftware(MaaProcessor? processor)
    {
        CloseSoftwareInternal(processor, null);
    }

    public static void CloseSoftware(Action? action = null)
    {
        CloseSoftwareInternal(null, action);
    }

    public static void CloseSoftware(MaaProcessor? processor, Action? action)
    {
        CloseSoftwareInternal(processor, action);
    }

    private static void CloseSoftwareInternal(MaaProcessor? processor, Action? action)
    {
        processor ??= MaaProcessorManager.Instance.Current;
        if (processor.ViewModel?.CurrentController == MaaControllerTypes.Adb)
        {
            EmulatorHelper.KillEmulatorModeSwitcher(processor);
        }
        else if (processor.ViewModel?.CurrentController == MaaControllerTypes.Win32)
        {
            if (OperatingSystem.IsWindows())
            {
                var hwnd = processor.Config.DesktopWindow.HWnd;
                var closedByHwnd = ProcessHelper.CloseProcessesByHWnd(hwnd);

                if (!closedByHwnd)
                {
                    if (_softwareProcess != null && !_softwareProcess.HasExited)
                    {
                        _softwareProcess.Kill();
                    }
                    else
                    {
                        ProcessHelper.CloseProcessesByName(processor.Config.DesktopWindow.Name, processor.InstanceConfiguration.GetValue(ConfigurationKeys.EmulatorConfig, string.Empty));
                        _softwareProcess = null;
                    }
                }
            }
        }
        processor.Stop(MFATask.MFATaskStatus.STOPPED);
        action?.Invoke();
    }

    public static void CloseSoftwareAndMFA(MaaProcessor? processor = null)
    {
        CloseSoftware(processor, Instances.ShutdownApplication);
    }

    private void HandleStopException(Exception ex)
    {
        LoggerHelper.Error($"停止操作失败：{ex.Message}");
        ToastHelper.Error(LangKeys.StoppingFailed.ToLocalization());
    }

    #endregion

    #region 启动软件

    public async Task WaitSoftware()
    {
        var token = CancellationTokenSource?.Token ?? CancellationToken.None;
        token.ThrowIfCancellationRequested();
        var beforeTask = InstanceConfiguration.GetValue(ConfigurationKeys.BeforeTask, "None");
        var isStartupMode = beforeTask.Contains("Startup", StringComparison.OrdinalIgnoreCase);

        if (isStartupMode)
        {
            await StartSoftware();
        }

        token.ThrowIfCancellationRequested();
        if (ViewModel?.IsConnected != true)
        {
            var allowAutoDetect = InstanceConfiguration.GetValue(ConfigurationKeys.AutoDetectOnConnectionFailed, true);
            ViewModel?.TryReadAdbDeviceFromConfig(false, false, allowAutoDetect, false, isStartupMode, token);
        }
    }
    private CancellationTokenSource? _emulatorCancellationTokenSource;
    private static Process? _softwareProcess;

    public async Task StartSoftware()
    {
        _emulatorCancellationTokenSource = new CancellationTokenSource();
        await StartRunnableFile(InstanceConfiguration.GetValue(ConfigurationKeys.SoftwarePath, string.Empty),
            InstanceConfiguration.GetValue(ConfigurationKeys.WaitSoftwareTime, 60.0), _emulatorCancellationTokenSource.Token);
    }

    private bool CanStartSoftware(out string reason)
    {
        var exePath = InstanceConfiguration.GetValue(ConfigurationKeys.SoftwarePath, string.Empty);
        if (string.IsNullOrWhiteSpace(exePath))
        {
            reason = "SoftwarePath is empty";
            return false;
        }

        if (!File.Exists(exePath))
        {
            reason = $"SoftwarePath does not exist: {exePath}";
            return false;
        }

        reason = string.Empty;
        return true;
    }

    async private Task StartRunnableFile(string exePath, double waitTimeInSeconds, CancellationToken token)
    {
        if (string.IsNullOrWhiteSpace(exePath))
        {
            LoggerHelper.Warning("已跳过启动程序，因为 SoftwarePath 为空。");
            return;
        }

        if (!File.Exists(exePath))
        {
            LoggerHelper.Warning($"已跳过启动程序，因为文件不存在：{exePath}");
            return;
        }

        if (OperatingSystem.IsWindows() && exePath.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase))
        {
            var resolved = ResolveShortcut(exePath);
            if (!string.IsNullOrEmpty(resolved) && File.Exists(resolved))
            {
                LoggerHelper.Info($"快捷方式解析结果：{exePath} -> {resolved}");
                exePath = resolved;
            }
        }

        var processName = Path.GetFileNameWithoutExtension(exePath);

        // 检查当前控制器是否需要管理员权限
        var requiresAdmin = ShouldStartWithAdminPrivileges();

        var startInfo = new ProcessStartInfo
        {
            FileName = exePath,
            UseShellExecute = true,
            CreateNoWindow = false
        };

        // 如果需要管理员权限且当前不是管理员，使用 runas 启动
        if (requiresAdmin && OperatingSystem.IsWindows() && !AdminHelper.IsRunningAsAdministrator())
        {
            startInfo.Verb = "runas";
            LoggerHelper.Info("以管理员权限启动软件");
        }

        if (Process.GetProcessesByName(processName).Length == 0)
        {
            if (!string.IsNullOrWhiteSpace(InstanceConfiguration.GetValue(ConfigurationKeys.EmulatorConfig, string.Empty)))
            {
                startInfo.Arguments = InstanceConfiguration.GetValue(ConfigurationKeys.EmulatorConfig, string.Empty);
                _softwareProcess =
                    Process.Start(startInfo);
            }
            else
                _softwareProcess = Process.Start(startInfo);
        }
        else
        {
            if (!string.IsNullOrWhiteSpace(InstanceConfiguration.GetValue(ConfigurationKeys.EmulatorConfig, string.Empty)))
            {
                startInfo.Arguments = InstanceConfiguration.GetValue(ConfigurationKeys.EmulatorConfig, string.Empty);
                _softwareProcess = Process.Start(startInfo);
            }
            else
                _softwareProcess = Process.Start(startInfo);
        }

        await WaitForStartupConnectionWindowAsync(waitTimeInSeconds, token);
    }

    private async Task WaitForStartupConnectionWindowAsync(double waitTimeInSeconds, CancellationToken token)
    {
        var connectionWindow = TimeSpan.FromSeconds(Math.Max(0, waitTimeInSeconds));
        if (connectionWindow <= TimeSpan.Zero)
            return;

        var targetKey = (ViewModel?.CurrentController ?? MaaControllerTypes.Adb) switch
        {
            MaaControllerTypes.Adb => LangKeys.Emulator,
            MaaControllerTypes.Win32 => LangKeys.Window,
            MaaControllerTypes.PlayCover => LangKeys.TabPlayCover,
            _ => LangKeys.Window
        };
        var deadline = DateTime.UtcNow + connectionWindow;
        var attempt = 0;
        var previousSuppressConnectionAttemptErrorToast = _suppressConnectionAttemptErrorToast;

        AddLogByKey(LangKeys.WaitSoftwareTime, (IBrush?)null, true, true, targetKey, Math.Ceiling(connectionWindow.TotalSeconds).ToString("0"));

        _suppressConnectionAttemptErrorToast = true;

        try
        {
            while (DateTime.UtcNow <= deadline)
            {
                token.ThrowIfCancellationRequested();
                attempt++;

                if (ViewModel?.CurrentController != MaaControllerTypes.PlayCover)
                {
                    ViewModel?.TryReadAdbDeviceFromConfig(false, true,
                        InstanceConfiguration.GetValue(ConfigurationKeys.AutoDetectOnConnectionFailed, true), false, true, token);
                }

                var tuple = await TryConnectAsync(token);
                if (tuple.Item1)
                {
                    ViewModel?.SetConnected(true);
                    AddLogByKey(LangKeys.StartupConnectSucceededDelay, (IBrush?)null, true, true, targetKey);
                    LoggerHelper.Info($"启动后连接在第 {attempt} 次尝试时成功，继续执行前等待 5 秒。");
                    await Task.Delay(TimeSpan.FromSeconds(5), token);
                    return;
                }

                if (!tuple.Item3)
                {
                    LoggerHelper.Warning($"启动后连接在第 {attempt} 次尝试后停止重试，因为当前错误不可重试。");
                    return;
                }

                var remainingSeconds = Math.Max(0, (int)Math.Ceiling((deadline - DateTime.UtcNow).TotalSeconds));
                if (attempt == 1 || remainingSeconds <= 3 || remainingSeconds % 5 == 0)
                {
                    AddLogByKey(LangKeys.StartupConnectRetrying, (IBrush?)null, true, true, targetKey, remainingSeconds.ToString());
                }
                LoggerHelper.Info($"启动后连接第 {attempt} 次尝试失败，剩余重试窗口：{remainingSeconds} 秒。");

                if (DateTime.UtcNow >= deadline)
                    break;

                await Task.Delay(1000, token);
            }
        }
        finally
        {
            _suppressConnectionAttemptErrorToast = previousSuppressConnectionAttemptErrorToast;
        }

        LoggerHelper.Warning($"启动后连接等待窗口已超时：{Math.Max(0, waitTimeInSeconds):0.#} 秒。");
    }

    [SupportedOSPlatform("windows")]
    private static string? ResolveShortcut(string path)
    {
        try
        {
            var type = Type.GetTypeFromProgID("WScript.Shell");
            if (type != null)
            {
                dynamic shell = Activator.CreateInstance(type);
                dynamic shortcut = shell.CreateShortcut(path);
                return shortcut.TargetPath;
            }
        }
        catch (Exception ex)
        {
            LoggerHelper.Warning($"解析快捷方式失败：{ex.Message}");
        }
        return null;
    }

    private static void ApplyScreenshotOptions(MaaController controller, MaaInterface.MaaResourceController? controllerConfig)
    {
        var displayShortSide = controllerConfig?.DisplayShortSide;
        var displayLongSide = controllerConfig?.DisplayLongSide;
        var displayRaw = controllerConfig?.DisplayRaw;
        var displayExpand = controllerConfig?.DisplayExpand;
        var configuredModes = (displayShortSide.HasValue ? 1 : 0)
            + (displayLongSide.HasValue ? 1 : 0)
            + (displayRaw.HasValue ? 1 : 0)
            + (displayExpand is { Count: 2 } ? 1 : 0);

        if (configuredModes != 1)
            return;

        if (displayExpand is { Count: 2 } && displayExpand[0] > 0 && displayExpand[1] > 0)
        {
            if (!controller.SetScreenshotTargetExpand(displayExpand[0], displayExpand[1]))
                LoggerHelper.Warning("设置 display_expand 截图选项失败。");
            return;
        }

        if (displayLongSide is > 0)
            controller.SetOption_ScreenshotTargetLongSide(Convert.ToInt32(displayLongSide.Value));
        else if (displayShortSide is > 0)
            controller.SetOption_ScreenshotTargetShortSide(Convert.ToInt32(displayShortSide.Value));
        else if (displayRaw.HasValue)
            controller.SetOption_ScreenshotUseRawSize(displayRaw.Value);
    }

    /// <summary>
    /// 检查当前控制器是否需要以管理员权限启动软件
    /// </summary>
    private bool ShouldStartWithAdminPrivileges()
    {
        var controllerType = ViewModel?.CurrentController ?? MaaControllerTypes.Adb;
        if (controllerType != MaaControllerTypes.Win32 && controllerType != MaaControllerTypes.Gamepad)
            return false;

        var controllerConfig = GetCurrentInterfaceController();

        return controllerConfig?.PermissionRequired == true;
    }

    /// <summary>
    /// 检查当前进程是否满足控制器的管理员权限要求
    /// 如果配置了 permission_required，MaaFW 需要以管理员权限运行，
    /// 由于 UI 和 FW 在同一进程，即当前进程必须以管理员身份运行
    /// </summary>
    private bool CheckTargetProcessAdminPermission()
    {
        if (!OperatingSystem.IsWindows())
            return true;

        var controllerType = ViewModel?.CurrentController ?? MaaControllerTypes.Adb;
        if (controllerType != MaaControllerTypes.Win32 && controllerType != MaaControllerTypes.Gamepad)
            return true;

        var controllerConfig = GetCurrentInterfaceController();

        // 如果配置了 permission_required，当前进程（承载 MaaFW）必须以管理员身份运行
        if (controllerConfig?.PermissionRequired == true)
        {
            if (!AdminHelper.IsRunningAsAdministrator())
            {
                LoggerHelper.Warning($"控制器需要管理员权限，但当前进程未提权：controller={controllerType}, permissionRequired=true");
                DispatcherHelper.RunOnMainThread(() =>
                {
                    Instances.DialogManager.CreateDialog()
                        .OfType(NotificationType.Error)
                        .WithContent(LangKeys.AdminPermissionRequiredDetail.ToLocalization())
                        .WithActionButton(LangKeys.Restart.ToLocalization(), _ =>
                        {
                            if (AdminHelper.RestartAsAdministrator())
                                Instances.ShutdownApplication();
                        }, true)
                        .WithActionButton(LangKeys.ButtonCancel.ToLocalization(), _ => { }, true, "Outline")
                        .TryShow();
                });
                return false;
            }
        }

        return true;
    }

    #endregion

    #region 自定义识别和动作注册

    /// <summary>
    /// 注册自定义识别器和动作
    /// </summary>
    /// <param name="tasker">MaaTasker 实例</param>
    private void RegisterCustomRecognitionsAndActions(MaaTasker tasker)
    {
        // 队列占位不依赖 interface，注册失败时不投占位、保持原行为。
        try
        {
            var registered = tasker.Resource.Register(new QueueHoldAction(_queueHold.Registry,
                message => LoggerHelper.Warning(message)));
            _queueHoldTasker = registered ? tasker : null;
            if (!registered)
                LoggerHelper.Warning("注册队列占位动作失败，本 Tasker 不使用占位任务。");
        }
        catch (Exception ex)
        {
            _queueHoldTasker = null;
            LoggerHelper.Warning($"注册队列占位动作失败，本 Tasker 不使用占位任务：{ex.Message}");
        }

        if (Interface == null) return;

        try
        {
            // 注册内置特殊任务 Action
            tasker.Resource.Register(new Custom.CountdownAction());
            tasker.Resource.Register(new Custom.TimedWaitAction());
            tasker.Resource.Register(new Custom.SystemNotificationAction());
            tasker.Resource.Register(new Custom.CustomProgramAction());
            tasker.Resource.Register(new Custom.KillProcessAction());
            tasker.Resource.Register(new Custom.ComputerOperationAction());
            tasker.Resource.Register(new Custom.WebhookAction());
            tasker.Resource.Register(new Custom.HeiLiuAction((content, color) => AddLog(content, color)));
            tasker.Resource.Register(new Custom.SwitchInstanceAction(this));
            LoggerHelper.Info("已注册内置特殊任务动作。");

            // 获取当前资源的自定义目录
            var currentResource = ViewModel?.CurrentResources
                .FirstOrDefault(c => c.Name == ViewModel?.CurrentResource);
            var originalPaths = currentResource?.ResolvedPath ?? currentResource?.Path;

            if (originalPaths == null || originalPaths.Count == 0)
            {
                LoggerHelper.Info("未找到资源路径，跳过自定义类加载。");
                return;
            }

            // 创建副本，避免修改原始列表
            var resourcePaths = new List<string>(originalPaths);
            // LoggerHelper.Info(LangKeys.RegisteringCustomRecognizer.ToLocalization());
            // LoggerHelper.Info(LangKeys.RegisteringCustomAction.ToLocalization());
            resourcePaths.Add(AppPaths.ResourceDirectory);
            // 遍历所有资源路径，查找 custom 目录
            foreach (var resourcePath in resourcePaths)
            {
                var customDir = Path.Combine(resourcePath, "custom");
                if (!Directory.Exists(customDir))
                {
                    LoggerHelper.Info($"未找到自定义目录：{customDir}");
                    continue;
                }

                var customClasses = CustomClassLoader.GetCustomClasses(customDir, new[]
                {
                    nameof(IMaaCustomRecognition),
                    nameof(IMaaCustomAction)
                });

                foreach (var customClass in customClasses)
                {
                    try
                    {
                        if (customClass.Value is IMaaCustomRecognition recognition)
                        {
                            tasker.Resource.Register(recognition);
                            LoggerHelper.Info($"已注册自定义识别器：{customClass.Name}");
                        }
                        else if (customClass.Value is IMaaCustomAction action)
                        {
                            tasker.Resource.Register(action);
                            LoggerHelper.Info($"已注册自定义动作：{customClass.Name}");
                        }
                    }
                    catch (Exception ex)
                    {
                        LoggerHelper.Error($"注册自定义类失败：{customClass.Name}，原因：{ex.Message}");
                    }
                }
            }
        }
        catch (Exception ex)
        {
            LoggerHelper.Error($"注册自定义识别器或动作时发生错误：{ex.Message}");
        }
    }

    #endregion
}
