using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MFAAvalonia.Configuration;
using MFAAvalonia.Extensions.MaaFW;
using MFAAvalonia.Extensions;
using MFAAvalonia.Helper;
using MFAAvalonia.Helper.ValueType;
using MFAAvalonia.ViewModels.Pages;
using MFAAvalonia.ViewModels.UsersControls.Settings;
using SukiUI.Controls;
using SukiUI.Dialogs;
using SukiUI.MessageBox;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace MFAAvalonia.ViewModels.Other;

public partial class InstanceTabBarViewModel : ViewModelBase
{
    public ObservableCollection<InstanceTabViewModel> Tabs { get; } = new();
    public ObservableCollection<RecentClosedInstanceItem> RecentClosedTabs { get; } = new();

    /// <summary>
    /// 标签栏上实际显示的标签：当前分组里的实例，顺序与 <see cref="Tabs"/> 一致；选「全部」时就是全部实例。
    /// <see cref="ActiveTab"/> 一定在里面。
    /// </summary>
    public ObservableCollection<InstanceTabViewModel> VisibleTabs { get; } = new();

    /// <summary>
    /// 分组条：「全部」在第一个，中间是用户自己建的分组（按保存下来的顺序），最后是「未分组」（没有落单的实例时不显示）。
    /// </summary>
    public ObservableCollection<InstanceGroupViewModel> Groups { get; } = new();

    public string AddGroupToolTip => "TabGroupAdd".ToLocalization();
    public string DropdownSearchWatermark => "InstanceDropdownSearch".ToLocalization();
    public string OpenConfigsHeaderText => "InstanceDropdownOpenConfigs".ToLocalization();
    public string RecentClosedHeaderText => "InstanceDropdownRecentClosed".ToLocalization();
    public string NoOpenConfigsText => "InstanceDropdownNoOpenConfigs".ToLocalization();
    public string NoRecentClosedText => "InstanceDropdownNoRecentClosed".ToLocalization();
    public string CloseConfigTooltipText => "InstanceDropdownCloseConfig".ToLocalization();
    public bool HasRecentClosedItems => RecentClosedTabs.Count > 0;
    public bool ShowRecentClosedSection => HasRecentClosedItems && IsRecentClosedExpanded;

    private bool _isReloading;
    private readonly HashSet<string> _closingInstanceIds = new(StringComparer.Ordinal);
    /// <summary>正在增删可见标签（>0 时 <see cref="OnActiveTabChanged"/> 先不处理，等增删完按净变化处理一次）。</summary>
    private int _batchingVisibleTabs;
    /// <summary>正在把拖动后的顺序写回 <see cref="Tabs"/>（这期间 <see cref="OnTabsCollectionChanged"/> 不刷新，写完统一刷新一次）。</summary>
    private bool _syncingTabsOrder;
    /// <summary>
    /// 每个分组上次停留在哪个实例：分组名（或 <see cref="InstanceTabGrouping.UngroupedKey"/>）→ 实例 ID。
    /// 要跨重启记住，所以记的是 ID 而不是标签对象（启动时多数标签还没加载出来）。
    /// </summary>
    private readonly Dictionary<string, string> _lastActiveByGroup = new(StringComparer.Ordinal);
    /// <summary>上次写进配置的「每个分组上次停在哪个实例」；没变就不重复写。</summary>
    private string _savedLastActive = InstanceTabGrouping.SerializeLastActive([]);
    private List<TabGroupDefinition> _groupDefinitions = new();

    [ObservableProperty] private InstanceTabViewModel? _activeTab;
    [ObservableProperty] private string _activeGroupKey = InstanceTabGrouping.AllKey;
    [ObservableProperty] private bool _isDropdownOpen;
    [ObservableProperty] private bool _hasInstancePresets;
    [ObservableProperty] private List<MaaInterface.MaaInterfacePreset>? _instancePresets;
    [ObservableProperty] private bool _isAddMenuOpen;
    [ObservableProperty] private string _presetSearchText = string.Empty;

    [ObservableProperty] private string _searchText = string.Empty;
    [ObservableProperty] private bool _isOpenTabsExpanded = true;
    [ObservableProperty] private bool _isRecentClosedExpanded = true;
    [ObservableProperty] private bool _showOpenTabsEmptyState;
    [ObservableProperty] private bool _showRecentClosedEmptyState;

    public ObservableCollection<InstanceTabViewModel> FilteredTabs { get; } = new();
    public ObservableCollection<RecentClosedInstanceItem> FilteredRecentClosedTabs { get; } = new();
    public ObservableCollection<MaaInterface.MaaInterfacePreset> FilteredInstancePresets { get; } = new();

    private static IDisposable BeginInstanceLogScope(string operation, string? instanceId = null, string? instanceName = null)
    {
        return LoggerHelper.PushContext(
            source: "UI",
            operation: operation,
            instanceId: instanceId,
            instanceName: instanceName);
    }

    partial void OnIsDropdownOpenChanged(bool value)
    {
        if (value)
        {
            SearchText = string.Empty;
            RefreshFilteredTabs();
            RefreshFilteredRecentClosedTabs();
            RefreshInstancePresets();
        }
    }

    partial void OnSearchTextChanged(string value)
    {
        RefreshFilteredTabs();
        RefreshFilteredRecentClosedTabs();
    }

    partial void OnIsOpenTabsExpandedChanged(bool value)
    {
        ShowOpenTabsEmptyState = value && FilteredTabs.Count == 0;
    }

    partial void OnIsRecentClosedExpandedChanged(bool value)
    {
        ShowRecentClosedEmptyState = value && FilteredRecentClosedTabs.Count == 0;
        OnPropertyChanged(nameof(ShowRecentClosedSection));
    }

    partial void OnPresetSearchTextChanged(string value)
    {
        RefreshFilteredInstancePresets();
    }

    partial void OnIsAddMenuOpenChanged(bool value)
    {
        if (value)
        {
            PresetSearchText = string.Empty;
            RefreshFilteredInstancePresets();
        }
    }

    private void RefreshFilteredTabs()
    {
        FilteredTabs.Clear();
        var query = SearchText?.Trim() ?? string.Empty;
        foreach (var tab in Tabs)
        {
            if (string.IsNullOrEmpty(query) || tab.Name.Contains(query, StringComparison.OrdinalIgnoreCase))
            {
                FilteredTabs.Add(tab);
            }
        }

        ShowOpenTabsEmptyState = IsOpenTabsExpanded && FilteredTabs.Count == 0;
    }

    private void RefreshFilteredRecentClosedTabs()
    {
        FilteredRecentClosedTabs.Clear();
        var query = SearchText?.Trim() ?? string.Empty;
        foreach (var item in RecentClosedTabs)
        {
            if (string.IsNullOrEmpty(query)
                || item.Name.Contains(query, StringComparison.OrdinalIgnoreCase)
                || item.MetaText.Contains(query, StringComparison.OrdinalIgnoreCase))
            {
                FilteredRecentClosedTabs.Add(item);
            }
        }

        ShowRecentClosedEmptyState = IsRecentClosedExpanded && FilteredRecentClosedTabs.Count == 0;
        OnPropertyChanged(nameof(HasRecentClosedItems));
        OnPropertyChanged(nameof(ShowRecentClosedSection));
    }

    private void RefreshFilteredInstancePresets()
    {
        var sourceViewModel = GetNewInstanceSourceViewModel();
        FilteredInstancePresets.Clear();
        var presets = InstancePresets;
        if (presets == null || presets.Count == 0)
        {
            return;
        }

        var query = PresetSearchText?.Trim() ?? string.Empty;
        foreach (var preset in presets)
        {
            if (!IsPresetApplicableToSource(preset, sourceViewModel))
            {
                continue;
            }

            if (string.IsNullOrEmpty(query)
                || (!string.IsNullOrWhiteSpace(preset.DisplayName)
                    && preset.DisplayName.Contains(query, StringComparison.OrdinalIgnoreCase))
                || (!string.IsNullOrWhiteSpace(preset.DisplayDescription)
                    && preset.DisplayDescription.Contains(query, StringComparison.OrdinalIgnoreCase)))
            {
                FilteredInstancePresets.Add(preset);
            }
        }
    }

    private static bool IsPresetApplicableToSource(
        MaaInterface.MaaInterfacePreset preset,
        TaskQueueViewModel? sourceViewModel)
    {
        return sourceViewModel == null
            || preset.IsApplicableTo(sourceViewModel.GetCurrentControllerName(), sourceViewModel.CurrentResource);
    }

    private TaskQueueViewModel? GetNewInstanceSourceViewModel()
    {
        return Tabs.LastOrDefault()?.TaskQueueViewModel;
    }

    [RelayCommand]
    private void ToggleDropdown()
    {
        IsDropdownOpen = !IsDropdownOpen;
    }

    [RelayCommand]
    private void ToggleOpenTabsExpanded()
    {
        IsOpenTabsExpanded = !IsOpenTabsExpanded;
    }

    [RelayCommand]
    private void ToggleRecentClosedExpanded()
    {
        IsRecentClosedExpanded = !IsRecentClosedExpanded;
    }

    [RelayCommand]
    private void SelectInstance(InstanceTabViewModel? tab)
    {
        if (tab != null)
        {
            LoggerHelper.UserAction(
                "切换实例页签",
                $"target={tab.Name} ({tab.InstanceId})",
                operation: "SelectInstance",
                instanceId: tab.InstanceId,
                instanceName: tab.Name);
            ActiveTab = tab;
            IsDropdownOpen = false;
        }
    }

    [RelayCommand]
    private async Task ReopenRecentClosed(RecentClosedInstanceItem? item)
    {
        if (item == null || string.IsNullOrWhiteSpace(item.ConfigContent)) return;

        var targetInstanceId = Tabs.Any(t => t.InstanceId == item.InstanceId)
            ? MaaProcessorManager.CreateInstanceId()
            : item.InstanceId;

        var targetPath = Path.Combine(InstanceConfiguration.InstancesDir, $"{targetInstanceId}.json");
        Directory.CreateDirectory(InstanceConfiguration.InstancesDir);
        File.WriteAllText(targetPath, item.ConfigContent);

        var processor = MaaProcessorManager.Instance.CreateInstance(targetInstanceId, false);
        if (!string.IsNullOrWhiteSpace(item.Name))
        {
            MaaProcessorManager.Instance.SetInstanceName(targetInstanceId, item.Name);
        }

        await Task.Run(() => processor.InitializeData());

        ReloadTabs();
        var tab = Tabs.FirstOrDefault(t => t.Processor == processor);
        if (tab != null)
        {
            ActiveTab = tab;
        }

        RecentClosedTabs.Remove(item);
        RefreshFilteredRecentClosedTabs();
    }


    public InstanceTabBarViewModel()
    {
        ReloadTabs();

        // 配置里还没有分组（第一次运行）时，按实例名前缀自动分一遍组；之后分组完全由用户自己增删。
        // 这时多数实例还没加载出来（它们是启动后陆续加载的），所以要按配置里的实例名单来分，不能按已有的标签。
        var savedGroups = GlobalConfiguration.GetValue(ConfigurationKeys.InstanceTabGroups);
        if (string.IsNullOrWhiteSpace(savedGroups))
        {
            _groupDefinitions = InstanceTabGrouping.SeedFromNames(
                KnownInstanceIds().Select(id => (id, MaaProcessorManager.Instance.GetInstanceName(id))));
            // 一个名字带前缀的实例都没有也存一份（空的）：记下「已经自动分过组了」，之后实例改了名也不会再自动建组
            SaveGroupDefinitions();
        }
        else
        {
            _groupDefinitions = InstanceTabGrouping.ParseGroups(savedGroups);
        }

        // 每个分组上次停在哪个实例：读回来的时候就把已经没用的去掉（分组被删了、实例没了、实例被移去别的分组）
        foreach (var pair in InstanceTabGrouping.ParseLastActive(
                     GlobalConfiguration.GetValue(ConfigurationKeys.InstanceTabGroupLastActive)))
            _lastActiveByGroup[pair.Key] = pair.Value;
        InstanceTabGrouping.PruneLastActive(_lastActiveByGroup, _groupDefinitions, KnownInstanceIds());

        RefreshGroups();
        RefreshVisibleTabs();

        // 上次选的分组还在就沿用；已经被删掉或改名了就回到「全部」，并把配置里那个过时的名字改掉
        var savedGroup = GlobalConfiguration.GetValue(ConfigurationKeys.InstanceTabGroup);
        var restored = InstanceTabGrouping.NormalizeActiveKey(savedGroup, Groups.Select(g => g.Key));
        if (restored != ActiveGroupKey || restored != savedGroup)
            ActivateGroupCore(restored);
        EnsureActiveTabVisible();

        // 当前标签所在的分组以上面的结果为准
        if (ActiveTab is not null)
            _lastActiveByGroup[GroupOf(ActiveTab)] = ActiveTab.InstanceId;

        Tabs.CollectionChanged += OnTabsCollectionChanged;
        foreach (var tab in Tabs)
            tab.PropertyChanged += OnTabPropertyChanged;

        LanguageHelper.LanguageChanged += OnLanguageChanged;
        MaaProcessor.Processors.CollectionChanged += (_, _) =>
        {
            DispatcherHelper.PostOnMainThread(ReloadTabs);
        };
    }

    private void OnTabsCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (e.OldItems != null)
        {
            foreach (InstanceTabViewModel tab in e.OldItems)
                tab.PropertyChanged -= OnTabPropertyChanged;
        }

        if (e.NewItems != null)
        {
            foreach (InstanceTabViewModel tab in e.NewItems)
                tab.PropertyChanged += OnTabPropertyChanged;
        }

        if (_syncingTabsOrder)
            return; // 正在把拖动后的顺序写回 Tabs：写完会统一刷新一次

        DispatcherHelper.RunOnMainThread(() =>
        {
            RefreshGroups();
            RefreshVisibleTabs();
        });
    }

    private void OnTabPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        // 实例是否在跑任务只影响分组名后面的小圆点；实例改名不影响它属于哪个组
        if (e.PropertyName != nameof(InstanceTabViewModel.IsRunning))
            return;

        DispatcherHelper.RunOnMainThread(RefreshGroups);
    }

    private void OnLanguageChanged(object? sender, EventArgs e)
    {
        DispatcherHelper.PostOnMainThread(() =>
        {
            OnPropertyChanged(nameof(DropdownSearchWatermark));
            OnPropertyChanged(nameof(OpenConfigsHeaderText));
            OnPropertyChanged(nameof(RecentClosedHeaderText));
            OnPropertyChanged(nameof(NoOpenConfigsText));
            OnPropertyChanged(nameof(NoRecentClosedText));
            OnPropertyChanged(nameof(CloseConfigTooltipText));
            OnPropertyChanged(nameof(AddGroupToolTip));

            foreach (var item in RecentClosedTabs)
            {
                item.UpdateLocalization();
            }

            RefreshFilteredRecentClosedTabs();
            RefreshGroups();
        });
    }

    public void ReloadTabs()
    {
        _isReloading = true;
        try
        {
            var processors = MaaProcessor.Processors.ToList();

            // 移除已不存在的
            var toRemove = Tabs.Where(t => !processors.Contains(t.Processor)).ToList();
            foreach (var t in toRemove)
                Tabs.Remove(t);

            // 同一个标签出现两次的话只留第一个（正常不会发生，防的是列表被改坏之后一直坏下去）
            for (var i = Tabs.Count - 1; i > 0; i--)
            {
                if (Tabs.IndexOf(Tabs[i]) < i)
                    Tabs.Remove(Tabs[i]);
            }

            // 添加新的
            foreach (var processor in processors)
            {
                if (Tabs.All(t => t.Processor != processor))
                    Tabs.Add(new InstanceTabViewModel(processor));
            }

            // 按 MaaProcessorManager 的 Instances 顺序排序
            var orderedInstances = MaaProcessorManager.Instance.Instances.ToList();
            for (var i = 0; i < orderedInstances.Count; i++)
            {
                var tab = Tabs.FirstOrDefault(t => t.Processor == orderedInstances[i]);
                if (tab != null)
                {
                    var currentIndex = Tabs.IndexOf(tab);
                    if (currentIndex != i && i < Tabs.Count)
                        Tabs.Move(currentIndex, i);
                }
            }

            RefreshFilteredTabs();
            RefreshFilteredRecentClosedTabs();
        }
        finally
        {
            _isReloading = false;
        }

        RefreshGroups();
        RefreshVisibleTabs();

        EnsureValidActiveTab();
        EnsureActiveTabVisible();
    }

    private void EnsureValidActiveTab()
    {
        if (Tabs.Count == 0)
        {
            ActiveTab = null;
            return;
        }

        var current = MaaProcessorManager.Instance.Current;
        var preferredTab = current == null
            ? null
            : Tabs.FirstOrDefault(t => t.InstanceId == current.InstanceId);

        if (preferredTab != null)
        {
            if (!ReferenceEquals(ActiveTab, preferredTab))
                ActiveTab = preferredTab;
            return;
        }

        if (ActiveTab == null || !Tabs.Contains(ActiveTab))
            ActiveTab = VisibleTabs.FirstOrDefault() ?? Tabs.First();
    }

    /// <summary>
    /// 分组条上点了一个分组：切换过去，并选中这个分组上次停留的实例（没有就选组里第一个）。
    /// </summary>
    [RelayCommand]
    private void SelectGroup(InstanceGroupViewModel? group)
    {
        if (group is null)
            return;

        // 分组里一个打开的实例都没有时切不过去：标签栏上必须是当前实例所在的那一组，切过去也会立刻被弹回来。
        // 所以干脆不切，提示一句。空分组的重命名、删除还是走它上面的右键菜单。
        var hasOpenInstance = Tabs.Any(t => InstanceTabGrouping.IsVisible(group.Key, GroupOf(t)));
        if (!hasOpenInstance && group.Key != InstanceTabGrouping.AllKey)
        {
            ToastHelper.Info("TabGroupEmpty".ToLocalization());
            return;
        }

        ActivateGroup(group.Key);
    }

    private void ActivateGroup(string key)
    {
        if (key == ActiveGroupKey)
            return;

        // 当前标签在新分组里也看得见（比如从某个组切到「全部」）：保持选中不变；
        // 不然就用这个分组上次停留的标签，再不然是组里第一个
        InstanceTabViewModel? remembered = null;
        if (_lastActiveByGroup.TryGetValue(key, out var rememberedId))
            remembered = Tabs.FirstOrDefault(t => t.InstanceId == rememberedId);
        var target = InstanceTabGrouping.PickTabForGroup(key, _groupDefinitions, ActiveTab, remembered, Tabs, t => t.InstanceId);

        // 切换分组时可见标签先清空再填上，标签控件在这中间自己改的选中项不算数（见 RefreshVisibleTabs）；
        // 这里只认最后的 target：像用户亲手点了它一样，停用上一个、启用这一个、把当前实例切过去
        ActivateGroupCore(key);
        if (target is not null && !ReferenceEquals(ActiveTab, target))
            ActiveTab = target;

        if (ActiveTab is null)
            EnsureValidActiveTab();
    }

    private void ActivateGroupCore(string key)
    {
        ActiveGroupKey = key;
        GlobalConfiguration.SetValue(ConfigurationKeys.InstanceTabGroup, key);
        RefreshGroups();
        RefreshVisibleTabs();
    }

    /// <summary>这个实例所在的分组（名字，或者 <see cref="InstanceTabGrouping.UngroupedKey"/>）。</summary>
    private string GroupOf(InstanceTabViewModel tab)
    {
        return InstanceTabGrouping.GroupOf(tab.InstanceId, _groupDefinitions);
    }

    /// <summary>给右键菜单用：这个实例现在在哪个分组。</summary>
    public string GroupOfTab(InstanceTabViewModel tab) => GroupOf(tab);

    /// <summary>配置里登记的全部实例 ID（实例是启动后陆续加载的，这里拿得到还没加载的那些）。</summary>
    private static List<string> KnownInstanceIds()
    {
        return GlobalConfiguration.GetValue(ConfigurationKeys.InstanceList, "")
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .ToList();
    }

    private void SaveGroupDefinitions()
    {
        // 配置里已经没有的实例（被删掉的）顺手从分组里去掉。刚关掉、还能从「最近关闭」里恢复的先留着：
        // 恢复用的是同一个实例 ID，回来时还在原来的分组里（「最近关闭」只留在本次运行期间，不会越积越多）
        var keep = KnownInstanceIds().Concat(RecentClosedTabs.Select(item => item.InstanceId)).ToList();
        InstanceTabGrouping.ForgetInstances(_groupDefinitions, keep);
        // 「每个分组上次停在哪个实例」也顺手清一清：分组被删了、实例没了、实例被移去别的分组的记录都去掉
        InstanceTabGrouping.PruneLastActive(_lastActiveByGroup, _groupDefinitions, keep);
        GlobalConfiguration.SetValue(
            ConfigurationKeys.InstanceTabGroups, InstanceTabGrouping.SerializeGroups(_groupDefinitions));
        SaveLastActive();
    }

    /// <summary>把「每个分组上次停在哪个实例」写进配置，重启后切回那个分组还能回到上次的标签。内容没变时不写。</summary>
    private void SaveLastActive()
    {
        if (_groupDefinitions.Count == 0)
            return; // 一个分组都没建：只有「全部」，记不记都一样

        var json = InstanceTabGrouping.SerializeLastActive(_lastActiveByGroup);
        if (json == _savedLastActive)
            return;

        GlobalConfiguration.SetValue(ConfigurationKeys.InstanceTabGroupLastActive, json);
        _savedLastActive = json;
    }

    /// <summary>
    /// 当前标签必须始终在可见标签里。从别处（下拉列表、监视页、定时器）切到一个不在当前分组里的实例时，
    /// 把分组切到它所在的组，而不是把它藏起来。
    /// </summary>
    private void EnsureActiveTabVisible()
    {
        var tab = ActiveTab;
        if (tab is null || VisibleTabs.Contains(tab))
            return;

        var key = GroupOf(tab);
        if (key != ActiveGroupKey)
            ActivateGroupCore(key);
        else
            RefreshVisibleTabs();
    }

    // ---------------------------------------------------------------- 用户自己管理分组

    /// <summary>分组条末尾的「＋」：新建一个空分组。</summary>
    [RelayCommand]
    private void AddGroup()
    {
        AskForGroupName("TabGroupAdd".ToLocalization(), string.Empty, name => AddGroupAndAssign(name, null));
    }

    /// <summary>标签右键菜单里的「移动到分组 → 新建分组…」：建好分组并把这个实例放进去。</summary>
    public void PromptNewGroupForTab(InstanceTabViewModel tab)
    {
        AskForGroupName("TabGroupAdd".ToLocalization(), string.Empty, name => AddGroupAndAssign(name, tab));
    }

    /// <summary>分组上右键菜单里的「重命名分组」。</summary>
    public void PromptRenameGroup(InstanceGroupViewModel group)
    {
        if (IsBuiltInGroup(group.Key))
            return;

        AskForGroupName("TabGroupRename".ToLocalization(), group.Key, name => RenameGroup(group.Key, name));
    }

    private static bool IsBuiltInGroup(string key)
    {
        return key == InstanceTabGrouping.AllKey || key == InstanceTabGrouping.UngroupedKey;
    }

    private static void AskForGroupName(string title, string initialName, Func<string, bool> onConfirm)
    {
        Instances.DialogManager.CreateDialog()
            .WithTitle(title)
            .WithViewModel(dialog => new TabGroupNameDialogViewModel(dialog, title, initialName, onConfirm))
            .TryShow();
    }

    private bool AddGroupAndAssign(string name, InstanceTabViewModel? tab)
    {
        if (!InstanceTabGrouping.AddGroup(_groupDefinitions, name))
            return false;

        if (tab is not null)
            InstanceTabGrouping.Assign(_groupDefinitions, tab.InstanceId, name);

        SaveGroupDefinitions();
        RefreshGroups();
        if (tab is not null)
        {
            // 刚放进新分组的是当前标签、而它在选中的分组里看不见了（比如停在上面那个分组里），才跟着它切到新分组；
            // 选的是「全部」时它仍然看得见，不用动
            RefreshVisibleTabs();
            EnsureActiveTabVisible();
        }

        return true;
    }

    /// <summary>把一个实例放进某个分组；<paramref name="groupKey"/> 是「未分组」时把它拿出所有分组。</summary>
    public void MoveTabToGroup(InstanceTabViewModel tab, string groupKey)
    {
        if (!InstanceTabGrouping.Assign(_groupDefinitions, tab.InstanceId, groupKey))
            return;

        // 移动的要是当前标签，它就成了新分组里最后停留的那一个（原来那个分组里的记录保存时会被清掉）
        if (ReferenceEquals(ActiveTab, tab))
            _lastActiveByGroup[GroupOf(tab)] = tab.InstanceId;

        SaveGroupDefinitions();
        RefreshGroups();
        RefreshVisibleTabs();
        EnsureActiveTabVisible();
    }

    private bool RenameGroup(string oldName, string newName)
    {
        if (!InstanceTabGrouping.RenameGroup(_groupDefinitions, oldName, newName))
            return false;

        // 这个分组上次停在哪个标签，改名后还是要记得
        if (_lastActiveByGroup.Remove(oldName, out var lastActive))
            _lastActiveByGroup[newName] = lastActive;

        // 先存分组、再改「当前分组」：两步之间万一断了，存下来的也是改过名的新分组，不会白改
        var wasActive = ActiveGroupKey == oldName;
        SaveGroupDefinitions();
        if (wasActive)
        {
            ActiveGroupKey = newName;
            GlobalConfiguration.SetValue(ConfigurationKeys.InstanceTabGroup, newName);
        }

        RefreshGroups();
        return true;
    }

    /// <summary>删除分组，里面的实例回到「未分组」。</summary>
    public void RemoveGroup(InstanceGroupViewModel group)
    {
        if (IsBuiltInGroup(group.Key) || !InstanceTabGrouping.RemoveGroup(_groupDefinitions, group.Key))
            return;

        if (ActiveGroupKey == group.Key)
            ActivateGroupCore(InstanceTabGrouping.AllKey);

        SaveGroupDefinitions();
        RefreshGroups();
        RefreshVisibleTabs();
    }

    private void RefreshGroups()
    {
        // 每个分组有几个实例、其中几个在跑任务
        var stats = new Dictionary<string, (int Count, int Running)>(StringComparer.Ordinal);
        foreach (var tab in Tabs)
        {
            var key = GroupOf(tab);
            var soFar = stats.TryGetValue(key, out var found) ? found : (Count: 0, Running: 0);
            stats[key] = (soFar.Count + 1, soFar.Running + (tab.IsRunning ? 1 : 0));
        }

        // 想显示的分组依次是：「全部」、用户建的分组（按保存下来的顺序）、「未分组」（没有落单的实例时不显示）
        var wanted = new List<string> { InstanceTabGrouping.AllKey };
        wanted.AddRange(_groupDefinitions.Select(g => g.Name));
        if (stats.ContainsKey(InstanceTabGrouping.UngroupedKey))
            wanted.Add(InstanceTabGrouping.UngroupedKey);

        // 逐项增删和移动，不整体重建：分组按钮是右键菜单挂载的地方
        for (var i = Groups.Count - 1; i >= 0; i--)
        {
            if (!wanted.Contains(Groups[i].Key))
                Groups.RemoveAt(i);
        }

        for (var i = 0; i < wanted.Count; i++)
        {
            var at = -1;
            for (var j = i; j < Groups.Count; j++)
            {
                if (Groups[j].Key == wanted[i])
                {
                    at = j;
                    break;
                }
            }

            if (at < 0)
                Groups.Insert(i, new InstanceGroupViewModel(wanted[i]));
            else if (at != i)
                Groups.Move(at, i);
        }

        foreach (var group in Groups)
        {
            var stat = group.Key == InstanceTabGrouping.AllKey
                ? (Tabs.Count, Tabs.Count(t => t.IsRunning))
                : stats.TryGetValue(group.Key, out var found)
                    ? found
                    : (0, 0);
            group.Count = stat.Item1;
            group.RunningCount = stat.Item2;
            group.IsActive = group.Key == ActiveGroupKey;
            // 名字每次都重算：切换语言后，「全部」「未分组」会跟着变
            group.DisplayName = group.Key switch
            {
                InstanceTabGrouping.AllKey => "TabGroupAll".ToLocalization(),
                InstanceTabGrouping.UngroupedKey => "TabGroupUngrouped".ToLocalization(),
                _ => group.Key,
            };
        }
    }

    private void RefreshVisibleTabs()
    {
        var desired = new List<InstanceTabViewModel>();
        foreach (var tab in Tabs)
        {
            if (InstanceTabGrouping.IsVisible(ActiveGroupKey, GroupOf(tab)))
                desired.Add(tab);
        }

        // 逐项增删和移动，不整体 Clear：还在显示的标签容器得以保留，选中状态不会闪。
        // 增删的过程中标签控件会自己改选中项（先选到别的标签，再变成 null），这些都是中间状态：
        // 这段时间 OnActiveTabChanged 什么都不做，增删完只按前后的净变化处理一次。
        var previous = ActiveTab;
        _batchingVisibleTabs++;
        try
        {
            InstanceTabGrouping.SyncVisible(VisibleTabs, desired);
        }
        finally
        {
            _batchingVisibleTabs--;
        }

        if (_batchingVisibleTabs == 0 && !ReferenceEquals(previous, ActiveTab))
            OnActiveTabChanged(previous, ActiveTab);
    }

    /// <summary>
    /// 拖动标签发生在可见标签上，拖完把可见标签的先后写回 <see cref="Tabs"/>，保存下来的才是拖完的顺序。
    /// 选的是「全部」时就是整个顺序；选了某个分组时，只把它们原来占的位置按新顺序重新填入，其它分组的标签一律不动。
    /// </summary>
    public void ApplyVisibleOrderToTabs()
    {
        try
        {
            // 写回的过程中 Tabs 每变一下都会触发刷新；这期间先不刷新，写完统一刷新一次
            _syncingTabsOrder = true;
            InstanceTabGrouping.ApplyVisibleOrder(Tabs, VisibleTabs.ToList());
        }
        catch (ArgumentException)
        {
            // 可见标签和 Tabs 对不上（比如里面还留着一个已经关掉的标签）：这次不写回，保存的还是 Tabs 现在的顺序
            LoggerHelper.Warning("拖动后的标签顺序和标签列表对不上，这次不保存新的顺序。");
        }
        finally
        {
            _syncingTabsOrder = false;
        }

        RefreshGroups();
        RefreshVisibleTabs();
    }

    /// <summary>
    /// 拖拽排序后保存标签顺序
    /// </summary>
    public void SaveTabOrder()
    {
        ApplyVisibleOrderToTabs();
        var orderedIds = Tabs.Select(t => t.InstanceId);
        MaaProcessorManager.Instance.UpdateInstanceOrder(orderedIds);
    }

    partial void OnActiveTabChanged(InstanceTabViewModel? oldValue, InstanceTabViewModel? newValue)
    {
        if (_batchingVisibleTabs > 0)
            return;

        var monitorLiveViewOverrideActive =
            Instances.TryGetResolved<MonitorViewModel>(out var monitorViewModel)
            && monitorViewModel.IsLiveViewOverrideActive;

        if (newValue is not null && !_isReloading && Tabs.Contains(newValue))
        {
            _lastActiveByGroup[GroupOf(newValue)] = newValue.InstanceId;
            SaveLastActive();
            EnsureActiveTabVisible();
            if (!ReferenceEquals(_activeTab, newValue))
            {
                // 换分组时可见标签先删后加，标签控件会把选中项清空并把 ActiveTab 写成 null；这次清空不算数
                _activeTab = newValue;
            }
        }

        if (oldValue != null)
        {
            oldValue.IsActive = false;
            if (!monitorLiveViewOverrideActive)
                oldValue.TaskQueueViewModel?.PauseLiveView();
        }

        if (newValue == null)
        {
            if (!_isReloading && Tabs.Count > 0)
            {
                DispatcherHelper.PostOnMainThread(() =>
                {
                    if (ActiveTab == null && Tabs.Count > 0)
                        EnsureValidActiveTab();
                });
            }

            return;
        }

        if (newValue != null)
        {
            newValue.IsActive = true;
            newValue.TaskQueueViewModel?.ResumeLiveView();
            // 排序期间 Tabs.Move 可能导致 SelectedItem 变化触发此回调，跳过副作用
            if (_isReloading) return;
            RefreshInstancePresets();
            if (MaaProcessorManager.Instance.Current != newValue.Processor)
            {
                SwitchToInstance(newValue.Processor);
            }
            else
            {
                SyncConnectSettingsForCurrentInstance();
            }
        }
    }
    private void SwitchToInstance(MaaProcessor processor)
    {
        using var _ = BeginInstanceLogScope(
            "SwitchInstance",
            processor.InstanceId,
            MaaProcessorManager.Instance.GetInstanceName(processor.InstanceId));
        // 切换前保存当前实例的任务状态。走统一提交：排除选项行、校验并剔除等于默认的值，
        // 直接写 TaskItems 会把选项行写成 null，下次读取整队失败。
        MaaProcessorManager.Instance.Current?.ViewModel?.TrySaveTaskItems();

        if (MaaProcessorManager.Instance.SwitchCurrent(processor.InstanceId))
        {
            LoggerHelper.Info("实例切换完成");
            // ReloadConfigurationForSwitch(false) 会刷新实例级配置（ConnectSettings 等），无需重复调用 SyncConnectSettingsForCurrentInstance
            Instances.ReloadConfigurationForSwitch(false);
            DispatcherHelper.PostOnMainThread(() =>
            {
                var taskViewModel = ActiveTab?.TaskQueueViewModel;
                if (taskViewModel == null) return;

                // 运行中的实例切回前台时，不要重建控制器/资源状态。
                // 这些初始化链路可能触发 SetTasker，进而打断正在执行的任务。
                if (taskViewModel.IsRunning)
                {
                    return;
                }

                taskViewModel.InitializeControllerOptions();
                taskViewModel.UpdateResourcesForController(taskViewModel.CurrentResource);
            });
        }
    }

    /// <summary>
    /// 同步更新连接设置 ViewModel，使其反映当前实例的配置。
    /// 使用 IsSyncing 标志跳过所有副作用（SetTasker、写回配置），仅做纯内存属性赋值。
    /// </summary>
    private static void SyncConnectSettingsForCurrentInstance()
    {
        if (!Instances.IsResolved<ConnectSettingsUserControlModel>())
            return;

        var connect = Instances.ConnectSettingsUserControlModel;
        var config = ConfigurationManager.CurrentInstance;

        connect.IsSyncing = true;
        try
        {
            connect.CurrentControllerType = config.GetValue(MFAAvalonia.Configuration.ConfigurationKeys.CurrentController,
                MaaControllerTypes.Adb, MaaControllerTypes.None,
                new MFAAvalonia.Helper.Converters.UniversalEnumConverter<MaaControllerTypes>());
            connect.RememberAdb = config.GetValue(MFAAvalonia.Configuration.ConfigurationKeys.RememberAdb, true);
            connect.UseFingerprintMatching = config.GetValue(MFAAvalonia.Configuration.ConfigurationKeys.UseFingerprintMatching, true);
            connect.AdbControlScreenCapType = config.GetValue(MFAAvalonia.Configuration.ConfigurationKeys.AdbControlScreenCapType,
                MaaFramework.Binding.AdbScreencapMethods.None,
                new System.Collections.Generic.List<MaaFramework.Binding.AdbScreencapMethods>
                {
                    MaaFramework.Binding.AdbScreencapMethods.All,
                    MaaFramework.Binding.AdbScreencapMethods.Default
                }, new MFAAvalonia.Helper.Converters.UniversalEnumConverter<MaaFramework.Binding.AdbScreencapMethods>());
            connect.AdbControlInputType = config.GetValue(MFAAvalonia.Configuration.ConfigurationKeys.AdbControlInputType,
                MaaFramework.Binding.AdbInputMethods.None,
                new System.Collections.Generic.List<MaaFramework.Binding.AdbInputMethods>
                {
                    MaaFramework.Binding.AdbInputMethods.All,
                    MaaFramework.Binding.AdbInputMethods.Default
                }, new MFAAvalonia.Helper.Converters.UniversalEnumConverter<MaaFramework.Binding.AdbInputMethods>());
            connect.Win32ControlScreenCapType = config.GetValue(MFAAvalonia.Configuration.ConfigurationKeys.Win32ControlScreenCapType,
                MaaFramework.Binding.Win32ScreencapMethods.FramePool, MaaFramework.Binding.Win32ScreencapMethods.None,
                new MFAAvalonia.Helper.Converters.UniversalEnumConverter<MaaFramework.Binding.Win32ScreencapMethods>());
            connect.Win32ControlMouseType = config.GetValue(MFAAvalonia.Configuration.ConfigurationKeys.Win32ControlMouseType,
                MaaFramework.Binding.Win32InputMethod.SendMessage, MaaFramework.Binding.Win32InputMethod.None,
                new MFAAvalonia.Helper.Converters.UniversalEnumConverter<MaaFramework.Binding.Win32InputMethod>());
            connect.Win32ControlKeyboardType = config.GetValue(MFAAvalonia.Configuration.ConfigurationKeys.Win32ControlKeyboardType,
                MaaFramework.Binding.Win32InputMethod.SendMessage, MaaFramework.Binding.Win32InputMethod.None,
                new MFAAvalonia.Helper.Converters.UniversalEnumConverter<MaaFramework.Binding.Win32InputMethod>());
            connect.MacOSControlScreenCapType = config.GetValue(MFAAvalonia.Configuration.ConfigurationKeys.MacOSControlScreenCapType,
                MaaFramework.Binding.MacOSScreencapMethod.ScreenCaptureKit,
                default(MaaFramework.Binding.MacOSScreencapMethod), new MFAAvalonia.Helper.Converters.UniversalEnumConverter<MaaFramework.Binding.MacOSScreencapMethod>());
            connect.MacOSControlInputType = config.GetValue(MFAAvalonia.Configuration.ConfigurationKeys.MacOSControlInputType,
                MaaFramework.Binding.MacOSInputMethod.GlobalEvent,
                default(MaaFramework.Binding.MacOSInputMethod), new MFAAvalonia.Helper.Converters.UniversalEnumConverter<MaaFramework.Binding.MacOSInputMethod>());
            connect.GamepadControlScreenCapType = config.GetValue(MFAAvalonia.Configuration.ConfigurationKeys.GamepadControlScreenCapType,
                MaaFramework.Binding.Win32ScreencapMethods.FramePool, MaaFramework.Binding.Win32ScreencapMethods.None,
                new MFAAvalonia.Helper.Converters.UniversalEnumConverter<MaaFramework.Binding.Win32ScreencapMethods>());
            connect.GamepadType = config.GetValue(MFAAvalonia.Configuration.ConfigurationKeys.GamepadType,
                MaaFramework.Binding.GamepadType.Xbox360, default(MaaFramework.Binding.GamepadType),
                new MFAAvalonia.Helper.Converters.UniversalEnumConverter<MaaFramework.Binding.GamepadType>());
            connect.RetryOnDisconnected = config.GetValue(MFAAvalonia.Configuration.ConfigurationKeys.RetryOnDisconnected, false);
            connect.RetryOnDisconnectedWin32 = config.GetValue(MFAAvalonia.Configuration.ConfigurationKeys.RetryOnDisconnectedWin32, false);
            connect.AllowAdbRestart = config.GetValue(MFAAvalonia.Configuration.ConfigurationKeys.AllowAdbRestart, true);
            connect.AllowAdbHardRestart = config.GetValue(MFAAvalonia.Configuration.ConfigurationKeys.AllowAdbHardRestart, true);
            connect.AutoDetectOnConnectionFailed = config.GetValue(MFAAvalonia.Configuration.ConfigurationKeys.AutoDetectOnConnectionFailed, true);
            connect.AutoConnectAfterRefresh = config.GetValue(MFAAvalonia.Configuration.ConfigurationKeys.AutoConnectAfterRefresh, true);
        }
        finally
        {
            connect.IsSyncing = false;
        }
    }

    /// <summary>
    /// 通过实例ID切换到指定多开实例（供全局定时器调用）
    /// </summary>
    public void SwitchToInstanceById(string instanceId)
    {
        var tab = Tabs.FirstOrDefault(t => t.InstanceId == instanceId);
        if (tab != null)
        {
            ActiveTab = tab;
        }
    }

    public void RefreshInstancePresets()
    {
        var presets = MaaProcessor.Interface?.Preset;
        var sourceViewModel = GetNewInstanceSourceViewModel();
        HasInstancePresets = presets?.Any(preset =>
            IsPresetApplicableToSource(preset, sourceViewModel)) == true;
        InstancePresets = presets;
        RefreshFilteredInstancePresets();
    }

    [RelayCommand]
    private async Task AddInstance()
    {
        if (HasInstancePresets)
        {
            IsAddMenuOpen = true;
            return;
        }
        await AddInstanceCoreAsync(null);
    }

    [RelayCommand]
    private async Task AddInstanceWithPreset(MaaInterface.MaaInterfacePreset? preset)
    {
        IsAddMenuOpen = false;
        await AddInstanceCoreAsync(preset);
    }

    private async Task AddInstanceCoreAsync(MaaInterface.MaaInterfacePreset? preset)
    {
        using var _ = BeginInstanceLogScope("AddInstance");
        var lastTab = Tabs.LastOrDefault();

        // 先将最右侧实例的当前任务列表（含勾选状态）保存到配置
        var lastVm = lastTab?.TaskQueueViewModel;
        if (lastVm != null)
        {
            lastTab!.Processor.InstanceConfiguration.SetValue(
                ConfigurationKeys.TaskItems,
                lastVm.TaskItemViewModels.Where(m => !m.IsResourceOptionItem).Select(model => model.InterfaceItem).ToList());
        }

        // 在创建实例前，先将配置文件复制到新实例位置，确保构造函数能读到完整配置
        string? newId = null;
        if (lastTab != null)
        {
            newId = MaaProcessorManager.CreateInstanceId();
            lastTab.Processor.InstanceConfiguration.CopyToNewInstance(newId);
            var newInstanceConfig = new InstanceConfiguration(newId);

            if (preset != null && lastVm != null)
            {
                var taskItemsWithoutSpecialTasks = lastVm.TaskItemViewModels
                    .Where(m => !m.IsResourceOptionItem)
                    .Where(m => !string.IsNullOrWhiteSpace(m.InterfaceItem?.Entry)
                        ? !AddTaskDialogViewModel.SpecialActionNames.Contains(m.InterfaceItem!.Entry!)
                        : true)
                    .Select(model => model.InterfaceItem)
                    .ToList();

                newInstanceConfig.SetValue(ConfigurationKeys.TaskItems, taskItemsWithoutSpecialTasks);
                newInstanceConfig.SetValue(
                    ConfigurationKeys.CurrentTasks,
                    taskItemsWithoutSpecialTasks
                        .Where(task => !string.IsNullOrWhiteSpace(task?.Name) && !string.IsNullOrWhiteSpace(task.Entry))
                        .Select(task => $"{task!.Name}{TaskLoader.NEW_SEPARATOR}{task.Entry}")
                        .Distinct()
                        .ToList());
            }
            else
            {
                newInstanceConfig.RemoveValue(ConfigurationKeys.InstancePresetKey);
            }
        }

        var processor = newId != null
            ? MaaProcessorManager.Instance.CreateInstance(newId, false)
            : MaaProcessorManager.Instance.CreateInstance(false);

        LoggerHelper.UserAction(
            "新增实例",
            preset == null
                ? $"new={MaaProcessorManager.Instance.GetInstanceName(processor.InstanceId)} ({processor.InstanceId})"
                : $"new={MaaProcessorManager.Instance.GetInstanceName(processor.InstanceId)} ({processor.InstanceId}), preset={preset.DisplayName ?? preset.Name}",
            operation: "AddInstance",
            instanceId: processor.InstanceId,
            instanceName: MaaProcessorManager.Instance.GetInstanceName(processor.InstanceId));

        await Task.Run(() => processor.InitializeData());

        // 如果指定了预设，应用到新实例的 ViewModel，并使用预设的显示名称
        if (preset != null)
        {
            processor.ViewModel?.ApplyPresetCommand.Execute(preset);
            var presetDisplayName = preset.DisplayName;
            if (string.IsNullOrWhiteSpace(presetDisplayName) || presetDisplayName.StartsWith("$", StringComparison.Ordinal))
            {
                presetDisplayName = LanguageHelper.GetLocalizedDisplayName(
                    preset.Label,
                    !string.IsNullOrWhiteSpace(preset.DisplayName) ? preset.DisplayName : preset.Name);
            }

            if (!string.IsNullOrWhiteSpace(presetDisplayName))
            {
                MaaProcessorManager.Instance.SetInstanceName(processor.InstanceId, presetDisplayName);
            }
        }

        var tab = Tabs.FirstOrDefault(t => t.Processor == processor);
        if (tab != null)
        {
            if (preset != null)
                tab.UpdateName();
            ActiveTab = tab;
        }
    }

    [RelayCommand]
    private async Task CloseInstance(InstanceTabViewModel? tab)
    {
        if (tab == null) return;
        using var _ = BeginInstanceLogScope("CloseInstance", tab.InstanceId, tab.Name);

        if (!_closingInstanceIds.Add(tab.InstanceId))
            return;

        try
        {
            if (Tabs.Count <= 1 || !Tabs.Contains(tab))
            {
                if (Tabs.Count <= 1)
                {
                    ToastHelper.Info(LangKeys.InstanceCannotCloseLast.ToLocalization());
                    LoggerHelper.Warning("关闭实例被拒绝，因为这是最后一个实例");
                }
                return;
            }

            if (tab.IsRunning)
            {
                var result = await SukiMessageBox.ShowDialog(new SukiMessageBoxHost
                {
                    Content = LangKeys.InstanceRunningCloseConfirm.ToLocalization(),
                    ActionButtonsPreset = SukiMessageBoxButtons.YesNo,
                    IconPreset = SukiMessageBoxIcons.Warning
                }, new SukiMessageBoxOptions
                {
                    Title = LangKeys.InstanceCloseTitle.ToLocalization()
                });

                if (!result.Equals(SukiMessageBoxResult.Yes)) return;

                // Another close/reload can complete while the confirmation is open.
                if (!Tabs.Contains(tab) || Tabs.Count <= 1)
                    return;

                tab.Processor.Stop(MFATask.MFATaskStatus.STOPPED);
            }

            // 检查定时任务是否使用了该实例，若有则重新分配
            ReassignTimersFromInstance(tab.InstanceId, tab.Name);

            var configPath = tab.Processor.InstanceConfiguration.GetConfigFilePath();
            var configContent = File.Exists(configPath) ? File.ReadAllText(configPath) : string.Empty;
            var recentClosedItem = RecentClosedInstanceItem.FromTab(tab, configContent);

            if (MaaProcessorManager.Instance.RemoveInstance(tab.InstanceId))
            {
                LoggerHelper.UserAction(
                    "关闭实例",
                    $"closed={tab.Name} ({tab.InstanceId})",
                    operation: "CloseInstance",
                    instanceId: tab.InstanceId,
                    instanceName: tab.Name);
                var previousRecentItem = RecentClosedTabs.FirstOrDefault(item => item.InstanceId == tab.InstanceId);
                if (previousRecentItem != null)
                    RecentClosedTabs.Remove(previousRecentItem);
                RecentClosedTabs.Insert(0, recentClosedItem);
                while (RecentClosedTabs.Count > 12)
                {
                    RecentClosedTabs.RemoveAt(RecentClosedTabs.Count - 1);
                }

                Tabs.Remove(tab);
                RefreshFilteredTabs();
                RefreshFilteredRecentClosedTabs();
                EnsureValidActiveTab();
            }
        }
        finally
        {
            _closingInstanceIds.Remove(tab.InstanceId);
        }
    }

    /// <summary>
    /// 将使用指定实例的定时任务重新分配到当前活跃实例
    /// </summary>
    private void ReassignTimersFromInstance(string instanceId, string instanceName)
    {
        var timerModel = TimerModel.Instance;
        var reassigned = false;

        foreach (var timer in timerModel.Timers)
        {
            if (timer.TimerConfig == instanceId)
            {
                // 分配到第一个非被删除的实例
                var fallback = Tabs.FirstOrDefault(t => t.InstanceId != instanceId);
                if (fallback != null)
                {
                    timer.TimerConfig = fallback.InstanceId;
                    reassigned = true;
                }
            }
        }

        if (reassigned)
        {
            ToastHelper.Info(LangKeys.Tip.ToLocalization(), LangKeys.InstanceTimerReassigned.ToLocalizationFormatted(false, instanceName));
            timerModel.RefreshInstanceList();
        }
    }

    [RelayCommand]
    private void RenameInstance(InstanceTabViewModel? tab)
    {
        if (tab == null) return;

        Instances.DialogManager.CreateDialog()
            .WithTitle(LangKeys.TaskRename.ToLocalization())
            .WithViewModel(dialog => new RenameInstanceDialogViewModel(dialog, tab))
            .TryShow();
    }
}

public sealed partial class RecentClosedInstanceItem : ViewModelBase
{
    public string InstanceId { get; init; } = string.Empty;
    public string Name { get; init; } = string.Empty;
    [ObservableProperty] private string _metaText = string.Empty;
    [ObservableProperty] private string _timeText = string.Empty;
    public string TaskCountText { get; init; } = string.Empty;
    public string ConfigContent { get; init; } = string.Empty;

    public void UpdateLocalization()
    {
        TimeText = "InstanceDropdownJustNow".ToLocalization();
    }

    public static RecentClosedInstanceItem FromTab(InstanceTabViewModel tab, string? configContent)
    {
        var metaParts = new[]
            {
                tab.ControllerBadgeText,
                tab.ResourceBadgeText
            }
            .Where(static part => !string.IsNullOrWhiteSpace(part) && part != "-");

        return new RecentClosedInstanceItem
        {
            InstanceId = tab.InstanceId,
            Name = tab.Name,
            MetaText = string.Join(" · ", metaParts),
            TimeText = "InstanceDropdownJustNow".ToLocalization(),
            TaskCountText = tab.TaskCountText,
            ConfigContent = configContent ?? string.Empty
        };
    }
}
