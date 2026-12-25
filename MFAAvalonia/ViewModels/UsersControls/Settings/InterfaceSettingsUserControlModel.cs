using CommunityToolkit.Mvvm.ComponentModel;
using MFAAvalonia.Extensions;
using MFAAvalonia.Extensions.MaaFW;
using MFAAvalonia.Helper;
using MFAAvalonia.ViewModels.Other;
using MFAAvalonia.ViewModels.Pages;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;

namespace MFAAvalonia.ViewModels.UsersControls.Settings;

public sealed record InterfaceSettingSection(
    string Key,
    string Title,
    string? Description,
    string? IconPath,
    bool DefaultExpand,
    IReadOnlyList<MaaInterface.MaaInterfaceSelectOption> Options);

public partial class InterfaceSettingsUserControlModel : ViewModelBase
{
    private TaskQueueViewModel? _subscribedTaskQueue;

    [ObservableProperty] private bool _hasInterfaceSettings;

    public IReadOnlyList<InterfaceSettingSection> Sections { get; private set; } = [];

    public TaskQueueViewModel? ActiveTaskQueueViewModel => _subscribedTaskQueue;

    public event Action? SectionsChanged;

    public InterfaceSettingsUserControlModel()
    {
        if (Instances.IsResolved<InstanceTabBarViewModel>() || !Avalonia.Controls.Design.IsDesignMode)
        {
            var tabBar = Instances.InstanceTabBarViewModel;
            tabBar.PropertyChanged += OnTabBarPropertyChanged;
            SubscribeToTaskQueue(tabBar.ActiveTab?.TaskQueueViewModel);
        }

        LanguageHelper.LanguageChanged += OnLanguageChanged;
        Refresh();
    }

    private void OnTabBarPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(InstanceTabBarViewModel.ActiveTab))
            return;

        SubscribeToTaskQueue(Instances.InstanceTabBarViewModel.ActiveTab?.TaskQueueViewModel);
        Refresh();
    }

    private void OnLanguageChanged(object? sender, LanguageHelper.LanguageEventArgs e)
    {
        Refresh();
    }

    private void OnTaskQueueInterfaceSettingsChanged()
    {
        Refresh();
    }

    private void SubscribeToTaskQueue(TaskQueueViewModel? taskQueue)
    {
        if (ReferenceEquals(_subscribedTaskQueue, taskQueue))
            return;

        if (_subscribedTaskQueue != null)
            _subscribedTaskQueue.InterfaceSettingsChanged -= OnTaskQueueInterfaceSettingsChanged;

        _subscribedTaskQueue = taskQueue;

        if (_subscribedTaskQueue != null)
            _subscribedTaskQueue.InterfaceSettingsChanged += OnTaskQueueInterfaceSettingsChanged;
    }

    private int _refreshPending;

    public void Refresh()
    {
        if (System.Threading.Interlocked.Exchange(ref _refreshPending, 1) != 0) return;
        DispatcherHelper.PostOnMainThread(() =>
        {
            System.Threading.Interlocked.Exchange(ref _refreshPending, 0);
            var activeVm = Instances.InstanceTabBarViewModel.ActiveTab?.TaskQueueViewModel;
            SubscribeToTaskQueue(activeVm);
            Sections = BuildSections(activeVm, MaaProcessor.Interface);
            HasInterfaceSettings = Sections.Count > 0;
            SectionsChanged?.Invoke();
        }, Avalonia.Threading.DispatcherPriority.Background);
    }

    public static IReadOnlyList<InterfaceSettingSection> BuildSections(
        TaskQueueViewModel? activeVm,
        MaaInterface? maaInterface)
    {
        if (activeVm == null || maaInterface?.Option == null)
            return [];

        var currentControllerName = activeVm.GetCurrentControllerName();
        var currentResourceName = activeVm.CurrentResource;

        bool IsApplicable(string optionName)
        {
            return maaInterface.Option.TryGetValue(optionName, out var def)
                && MaaInterfaceActivationHelper.IsOptionApplicable(
                    maaInterface, def, currentControllerName, currentResourceName);
        }

        var globalDict = (activeVm.GlobalSelectOptions ?? [])
            .Where(o => !string.IsNullOrWhiteSpace(o.Name))
            .GroupBy(o => o.Name!, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);

        var placedOptionNames = new HashSet<string>(StringComparer.Ordinal);
        var sections = new List<InterfaceSettingSection>();

        // 1. 按 PI v2.8.0 setting 声明的顺序构建分组（优先绑定 global_option 同一实例，避免重复与漂移）
        foreach (var setting in maaInterface.Setting ?? [])
        {
            if (string.IsNullOrWhiteSpace(setting.Name) || setting.Option is not { Count: > 0 })
                continue;

            List<MaaInterface.MaaInterfaceSelectOption>? settingOnlyList = null;
            activeVm.SettingSectionOptions?.TryGetValue(setting.Name, out settingOnlyList);
            var settingOnlyDict = settingOnlyList?
                .Where(o => !string.IsNullOrWhiteSpace(o.Name))
                .GroupBy(o => o.Name!, StringComparer.Ordinal)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);

            var resolvedOptions = new List<MaaInterface.MaaInterfaceSelectOption>();

            foreach (var optionName in setting.Option)
            {
                if (string.IsNullOrWhiteSpace(optionName) || placedOptionNames.Contains(optionName))
                    continue;
                if (!IsApplicable(optionName))
                    continue;

                if (globalDict.TryGetValue(optionName, out var globalOpt))
                {
                    resolvedOptions.Add(globalOpt);
                    placedOptionNames.Add(optionName);
                }
                else if (settingOnlyDict != null && settingOnlyDict.TryGetValue(optionName, out var settingOpt))
                {
                    resolvedOptions.Add(settingOpt);
                    placedOptionNames.Add(optionName);
                }
            }

            if (resolvedOptions.Count == 0)
                continue;

            var title = !string.IsNullOrWhiteSpace(setting.Label)
                ? LanguageHelper.GetLocalizedString(setting.Label)
                : setting.Name;
            var description = !string.IsNullOrWhiteSpace(setting.Description)
                ? LanguageHelper.GetLocalizedString(setting.Description)
                : null;
            var iconPath = !string.IsNullOrWhiteSpace(setting.Icon)
                ? MaaInterface.ReplacePlaceholder(setting.Icon, MaaProcessor.ResourceBase, true)
                : null;

            sections.Add(new InterfaceSettingSection(
                Key: setting.Name,
                Title: title,
                Description: description,
                IconPath: iconPath,
                DefaultExpand: setting.DefaultExpand ?? true,
                Options: resolvedOptions));
        }

        // 2. 兜底分区：未落入任何 setting 分区的 global_option
        var ungroupedGlobals = new List<MaaInterface.MaaInterfaceSelectOption>();
        foreach (var globalOpt in activeVm.GlobalSelectOptions ?? [])
        {
            var optionName = globalOpt.Name;
            if (string.IsNullOrWhiteSpace(optionName) || placedOptionNames.Contains(optionName))
                continue;
            if (!IsApplicable(optionName))
                continue;

            ungroupedGlobals.Add(globalOpt);
        }

        if (ungroupedGlobals.Count > 0)
        {
            sections.Add(new InterfaceSettingSection(
                Key: "__GlobalOption__",
                Title: LangKeys.GlobalOption.ToLocalization(),
                Description: null,
                IconPath: null,
                DefaultExpand: true,
                Options: ungroupedGlobals));
        }

        return sections;
    }
}
