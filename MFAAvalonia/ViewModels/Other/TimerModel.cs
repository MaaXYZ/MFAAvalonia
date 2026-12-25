using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MFAAvalonia.Configuration;
using MFAAvalonia.Extensions;
using System.Collections.Generic;
using MFAAvalonia.Extensions.MaaFW;
using MFAAvalonia.Helper;
using MFAAvalonia.Helper.ValueType;
using MFAAvalonia.ViewModels.Pages;
using System;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;

namespace MFAAvalonia.ViewModels.Other;

/// <summary>
/// 全局定时器模型，所有多开实例共享同一个定时器。
/// 切换配置实际效果为切换多开实例，选用配置实际效果为选用多开实例。
/// </summary>
public partial class TimerModel : ViewModelBase
{
    private static readonly Lazy<TimerModel> LazyInstance = new(() => new TimerModel());
    public static TimerModel Instance => LazyInstance.Value;

    private readonly DispatcherTimer _dispatcherTimer;

    public ObservableCollection<TimerProperties> Timers { get; } = new();

    [ObservableProperty] private bool _customConfig;
    [ObservableProperty] private bool _forceScheduledStart;

    /// <summary>
    /// 实例列表，供 UI ComboBox 绑定（UI 上仍显示为"配置"）
    /// </summary>
    public ObservableCollection<InstanceEntry> InstanceList { get; } = new();

    partial void OnCustomConfigChanged(bool value)
    {
        GlobalConfiguration.SetValue(ConfigurationKeys.CustomConfig, value.ToString());
    }

    partial void OnForceScheduledStartChanged(bool value)
    {
        GlobalConfiguration.SetValue(ConfigurationKeys.ForceScheduledStart, value.ToString());
    }

    private TimerModel()
    {
        var snapshot = GlobalConfiguration.ReadSnapshot();
        _customConfig = snapshot[ConfigurationKeys.CustomConfig] == bool.TrueString;
        _forceScheduledStart = snapshot[ConfigurationKeys.ForceScheduledStart] == bool.TrueString;
        var count = int.TryParse(snapshot["Timer.Count"], out var stored) ? stored : 8;
        for (var i = 0; i < count; i++)
            Timers.Add(new TimerProperties(i, this, snapshot));

        _dispatcherTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromMinutes(1)
        };
        _dispatcherTimer.Tick += CheckTimerElapsed;
        _dispatcherTimer.Start();
        PlatformTimerScheduler.RequestReschedule();
    }

    [RelayCommand]
    public void AddTimer()
    {
        var newId = Timers.Count;
        var timer = new TimerProperties(newId, this);
        if (string.IsNullOrEmpty(timer.TimerConfig) && InstanceList.Count > 0)
        {
            timer.TimerConfig = MaaProcessorManager.Instance.Current.InstanceId;
        }
        Timers.Add(timer);
        GlobalConfiguration.SetTimerCount(Timers.Count);
        PlatformTimerScheduler.RequestReschedule();
    }

    public void RemoveTimer(TimerProperties timer)
    {
        if (Timers.Count <= 1) return;
        var index = Timers.IndexOf(timer);
        if (index < 0) return;

        timer.Detach();
        Timers.RemoveAt(index);
        var changes = new Dictionary<string, string> { ["Timer.Count"] = Timers.Count.ToString() };
        GlobalConfiguration.ClearTimer(changes, Timers.Count);
        for (var i = index; i < Timers.Count; i++)
            Timers[i].Renumber(i, changes);
        GlobalConfiguration.Update(values =>
        {
            foreach (var pair in changes) values[pair.Key] = pair.Value;
        });
        PlatformTimerScheduler.RequestReschedule();
    }

    /// <summary>
    /// 刷新实例列表（当多开实例增删时调用）
    /// 包含所有实例（含尚未懒加载的），供定时器 ComboBox 使用
    /// </summary>
    public void RefreshInstanceList()
    {
        var manager = MaaProcessorManager.Instance;
        var allInstances = manager.GetAllInstanceIdsAndNames();

        var currentIds = InstanceList.Select(e => e.InstanceId).ToHashSet();
        var newIds = allInstances.Select(x => x.Id).ToHashSet();

        // 移除已不存在的
        var toRemove = InstanceList.Where(e => !newIds.Contains(e.InstanceId)).ToList();
        foreach (var item in toRemove)
            InstanceList.Remove(item);

        // 添加新的
        foreach (var (id, name) in allInstances)
        {
            if (!currentIds.Contains(id))
            {
                InstanceList.Add(new InstanceEntry(id, name));
            }
        }

        // 更新名称
        foreach (var entry in InstanceList)
        {
            var match = allInstances.FirstOrDefault(x => x.Id == entry.InstanceId);
            if (match.Id != null)
                entry.Name = match.Name;
        }

        // 为未选择实例的定时器设置默认值（当前激活实例）
        if (InstanceList.Count > 0)
        {
            var currentInstanceId = manager.Current.InstanceId;
            foreach (var timer in Timers)
            {
                if (string.IsNullOrEmpty(timer.TimerConfig)
                    || InstanceList.All(e => e.InstanceId != timer.TimerConfig))
                {
                    timer.TimerConfig = currentInstanceId;
                }
            }
        }
    }

    /// <summary>
    /// 检查当天是否有定时任务需要触发
    /// </summary>
    public bool HasScheduledTasksToday()
    {
        var now = DateTime.Now;
        return Timers.Any(t => t.IsOn && t.ScheduleConfig.ShouldTrigger(now));
    }

    private void CheckTimerElapsed(object? sender, EventArgs e)
    {
        var currentTime = DateTime.Now;
        foreach (var timer in Timers)
        {
            if (!timer.IsOn || !timer.ScheduleConfig.ShouldTrigger(currentTime))
                continue;

            var scheduledTime = currentTime.Date.Add(timer.Time);

            // 到达定时时间：执行任务
            if (currentTime.Hour == scheduledTime.Hour && currentTime.Minute == scheduledTime.Minute)
            {
                // 防止同一分钟内重复触发
                if (timer.LastTriggered.HasValue
                    && timer.LastTriggered.Value.Date == currentTime.Date
                    && timer.LastTriggered.Value.Hour == currentTime.Hour
                    && timer.LastTriggered.Value.Minute == currentTime.Minute)
                    continue;

                TriggerTimer(timer, currentTime);
            }
        }
    }

    /// <summary>
    /// Delivers an AlarmManager trigger. The planned time is used for validation and
    /// de-duplication so a delayed alarm still runs once without racing the minute timer.
    /// </summary>
    public void TriggerFromPlatform(int timerId, long scheduledAtUnixMilliseconds)
    {
        DispatcherHelper.RunOnMainThread(() =>
        {
            var timer = Timers.FirstOrDefault(candidate => candidate.TimerId == timerId);
            if (timer == null || !timer.IsOn)
                return;

            var scheduledTime = DateTimeOffset.FromUnixTimeMilliseconds(scheduledAtUnixMilliseconds)
                .LocalDateTime;
            if (scheduledTime.Hour != timer.Time.Hours
                || scheduledTime.Minute != timer.Time.Minutes
                || !timer.ScheduleConfig.ShouldTrigger(scheduledTime))
                return;

            TriggerTimer(timer, scheduledTime);
        });
    }

    private void TriggerTimer(TimerProperties timer, DateTime scheduledTime)
    {
        if (timer.LastTriggered.HasValue
            && timer.LastTriggered.Value.Year == scheduledTime.Year
            && timer.LastTriggered.Value.DayOfYear == scheduledTime.DayOfYear
            && timer.LastTriggered.Value.Hour == scheduledTime.Hour
            && timer.LastTriggered.Value.Minute == scheduledTime.Minute)
            return;

        timer.LastTriggered = scheduledTime;
        ExecuteTimerTask(timer);
    }

    /// <summary>
    /// 执行定时任务：
    /// - 如果启用了全局启动设置，先启动所有模拟器，再依次执行所有实例任务
    /// - 否则按原有逻辑执行单个实例
    /// </summary>
    private async void ExecuteTimerTask(TimerProperties timer)
    {
        var manager = MaaProcessorManager.Instance;

        // 检查全局启动设置
        var globalStartEnabled = GlobalConfiguration.GetValue(ConfigurationKeys.GlobalStartEnabled, bool.FalseString) == bool.TrueString;
        if (globalStartEnabled && timer.TimerAction == TimerActionType.StartTask)
        {
            await StartAllEmulatorsAndRunTasks();
            return;
        }

        // 原有逻辑
        if (CustomConfig && !string.IsNullOrEmpty(timer.TimerConfig))
        {
            var targetInstanceId = timer.TimerConfig;
            manager.EnsureInstanceLoaded(targetInstanceId);
            var vm = manager.GetViewModel(targetInstanceId);
            if (vm == null) return;

            await DispatcherHelper.RunOnMainThreadAsync(() =>
            {
                Instances.InstanceTabBarViewModel.SwitchToInstanceById(targetInstanceId);
            });

            await Task.Delay(5000);

            DispatcherHelper.RunOnMainThread(() => ExecuteAction(timer, vm));
        }
        else
        {
            var vm = manager.GetViewModel(manager.Current.InstanceId);
            if (vm == null) return;

            DispatcherHelper.RunOnMainThread(() => ExecuteAction(timer, vm));
        }
    }

    private static async Task StartAllEmulatorsAndRunTasks()
    {
        await GlobalStartManager.StartAllAndRunTasks();
    }

    private void ExecuteAction(TimerProperties timer, TaskQueueViewModel vm)
    {
        if (timer.TimerAction == TimerActionType.StopTask)
        {
            if (!vm.IsRunning) return;

            if (timer.StopConnectedProcess && timer.StopMFA)
            {
                // 先关闭连接的进程，再关闭 MFA
                vm.StopTask(() => MaaProcessor.CloseSoftware(vm.Processor, Instances.ShutdownApplication));
            }
            else if (timer.StopConnectedProcess)
            {
                vm.StopTask(() => MaaProcessor.CloseSoftware(vm.Processor));
            }
            else if (timer.StopMFA)
            {
                vm.StopTask(Instances.ShutdownApplication);
            }
            else
            {
                vm.StopTask();
            }
        }
        else
        {
            if (ForceScheduledStart && vm.IsRunning)
                vm.StopTask(vm.StartTask);
            else
                vm.StartTask();
        }
    }

    /// <summary>
    /// 实例条目，用于 UI ComboBox 绑定
    /// </summary>
    public partial class InstanceEntry : ObservableObject
    {
        public string InstanceId { get; }

        [ObservableProperty] private string _name;

        public InstanceEntry(string instanceId, string name)
        {
            InstanceId = instanceId;
            _name = name;
        }
    }

    public partial class TimerProperties : ViewModelBase
    {
        private readonly TimerModel _parent;
        public ObservableCollection<InstanceEntry> InstanceList => _parent.InstanceList;

        public TimerProperties(int timeId, TimerModel parent) : this(timeId, parent, GlobalConfiguration.ReadSnapshot()) { }

        internal TimerProperties(int timeId, TimerModel parent, Microsoft.Extensions.Configuration.IConfiguration snapshot)
        {
            TimerId = timeId;
            _parent = parent;
            var key = GlobalConfiguration.TimerKey(timeId);
            _isOn = snapshot[key] == bool.TrueString;
            var timeStr = snapshot[key + "Time"] ?? $"{(timeId * 3) % 24}:0";
            _time = TimeSpan.TryParse(timeStr, out var parsed) ? parsed : TimeSpan.Zero;
            _timerConfig = snapshot[key + ".Config"] ?? string.Empty;
            _timerAction = int.TryParse(snapshot[key + ".Action"], out var actionVal) ? (TimerActionType)actionVal : TimerActionType.StartTask;
            _stopConnectedProcess = snapshot[key + ".StopConnectedProcess"] == bool.TrueString;
            _stopMFA = snapshot[key + ".StopMFA"] == bool.TrueString;
            _scheduleConfig = new TimerScheduleConfig(snapshot[key + ".Schedule"] ?? string.Empty);

            TimerName = $"{LangKeys.Timer.ToLocalization()} {TimerId + 1}";
            LanguageHelper.LanguageChanged += OnLanguageChanged;
        }

        public int TimerId { get; set; }

        /// <summary>
        /// 上次触发时间，防止同一分钟内重复执行
        /// </summary>
        public DateTime? LastTriggered { get; set; }

        [ObservableProperty] private string _timerName;

        private void OnLanguageChanged(object sender, EventArgs e)
        {
            TimerName = $"{LangKeys.Timer.ToLocalization()} {TimerId + 1}";
        }

        private bool _isOn;
        public bool IsOn
        {
            get => _isOn;
            set
            {
                if (!SetProperty(ref _isOn, value)) return;
                GlobalConfiguration.SetTimer(TimerId, value.ToString());
                PlatformTimerScheduler.RequestReschedule();
            }
        }

        private TimeSpan _time;
        public TimeSpan Time
        {
            get => _time;
            set
            {
                if (!SetProperty(ref _time, value)) return;
                GlobalConfiguration.SetTimerTime(TimerId, value.ToString(@"h\:mm"));
                PlatformTimerScheduler.RequestReschedule();
            }
        }

        /// <summary>
        /// 存储的是实例ID（原来存配置名，现在存多开实例ID）
        /// </summary>
        private string? _timerConfig;
        public string? TimerConfig
        {
            get => _timerConfig;
            set
            {
                if (!SetProperty(ref _timerConfig, value ?? string.Empty)) return;
                GlobalConfiguration.SetTimerConfig(TimerId, _timerConfig ?? string.Empty);
            }
        }

        private TimerScheduleConfig _scheduleConfig;
        public TimerScheduleConfig ScheduleConfig
        {
            get => _scheduleConfig;
            set
            {
                SetNewProperty(ref _scheduleConfig, value);
                GlobalConfiguration.SetTimerSchedule(TimerId, _scheduleConfig?.Serialize() ?? string.Empty);
                OnPropertyChanged(nameof(ScheduleDisplayText));
                PlatformTimerScheduler.RequestReschedule();
            }
        }

        private TimerActionType _timerAction;
        public TimerActionType TimerAction
        {
            get => _timerAction;
            set
            {
                if (!SetProperty(ref _timerAction, value)) return;
                GlobalConfiguration.SetTimerAction(TimerId, ((int)value).ToString());
            }
        }

        public int TimerActionIndex
        {
            get => (int)_timerAction;
            set => TimerAction = (TimerActionType)value;
        }

        private bool _stopConnectedProcess;
        public bool StopConnectedProcess
        {
            get => _stopConnectedProcess;
            set
            {
                if (!SetProperty(ref _stopConnectedProcess, value)) return;
                GlobalConfiguration.SetTimerStopConnectedProcess(TimerId, value.ToString());
            }
        }

        private bool _stopMFA;
        public bool StopMFA
        {
            get => _stopMFA;
            set
            {
                if (!SetProperty(ref _stopMFA, value)) return;
                GlobalConfiguration.SetTimerStopMFA(TimerId, value.ToString());
            }
        }

        [RelayCommand]
        private void Remove() => _parent.RemoveTimer(this);

        public string ScheduleDisplayText => _scheduleConfig.GetDisplayText();

        public void UpdateScheduleConfig()
        {
            GlobalConfiguration.SetTimerSchedule(TimerId, _scheduleConfig.Serialize());
            OnPropertyChanged(nameof(ScheduleDisplayText));
            PlatformTimerScheduler.RequestReschedule();
        }

        internal void Detach() => LanguageHelper.LanguageChanged -= OnLanguageChanged;

        internal void Renumber(int index, Dictionary<string, string> changes)
        {
            TimerId = index;
            TimerName = $"{LangKeys.Timer.ToLocalization()} {TimerId + 1}";
            var key = GlobalConfiguration.TimerKey(index);
            changes[key] = _isOn.ToString();
            changes[key + "Time"] = _time.ToString(@"h\:mm");
            changes[key + ".Config"] = _timerConfig ?? string.Empty;
            changes[key + ".Action"] = ((int)_timerAction).ToString();
            changes[key + ".Schedule"] = _scheduleConfig?.Serialize() ?? string.Empty;
            changes[key + ".StopConnectedProcess"] = _stopConnectedProcess.ToString();
            changes[key + ".StopMFA"] = _stopMFA.ToString();
        }
    }
}
