using MFAAvalonia.Configuration;
using MFAAvalonia.Helper;
using MFAAvalonia.Helper.ValueType;
using MFAAvalonia.ViewModels.Other;
using MFAAvalonia.ViewModels.Pages;
using MFAAvalonia.ViewModels.UsersControls.Settings;
using Newtonsoft.Json;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;

namespace MFAAvalonia.Extensions.MaaFW;

/// <summary>
/// 任务加载器
/// </summary>
public class TaskLoader(MaaInterface? maaInterface, TaskQueueViewModel taskQueueViewModel)
{
    public const string NEW_SEPARATOR = "<|||>";
    public const string OLD_SEPARATOR = ":";


    /// <summary>
    /// 加载任务列表
    /// </summary>
    private static readonly string ClientLaunchId = Guid.NewGuid().ToString("N");
    private bool _initialLoadAttempted;

    public void UpdateInterface(MaaInterface? value) => maaInterface = value;

    internal sealed record Prepared(object Identity, MaaInterface Catalogue, int SkippedNullTasks,
        TaskQueueReconciler.Result Result, List<MaaInterface.MaaInterfaceTask> Templates)
    {
        internal bool Matches(InstanceConfiguration config, MaaInterface? catalogue) =>
            !config.IsDeleted && Identity == config.TaskStateIdentity && Catalogue == catalogue;
    }

    internal static async System.Threading.Tasks.Task<Prepared?> PrepareInitialAsync(InstanceConfiguration config, MaaInterface? catalogue)
    {
        if (catalogue?.Task == null || config.IsDeleted) return null;
        var identity = config.TaskStateIdentity;
        // Resolve legacy fallbacks on the caller thread, then work only on detached task data.
        if (!config.TryReadTaskState(out var saved, out _)) return null;
        try
        {
            return await System.Threading.Tasks.Task.Run(() =>
            {
                var result = TaskQueueReconciler.ReconcileDetached(saved, catalogue, ClientLaunchId, true,
                    AddTaskDialogViewModel.SpecialActionNames);
                var templates = catalogue.Task.Select(t => t.Clone()).ToList();
                return new Prepared(identity, catalogue, saved.SkippedNullTasks, result, templates);
            });
        }
        catch (Exception)
        {
            // Let the regular load path classify failures and preserve the original queue.
            return null;
        }
    }

    internal bool LoadTasks(
        List<MaaInterface.MaaInterfaceTask> tasks,
        Prepared? prepared,
        ref bool firstTask,
        IList<DragItemViewModel>? oldDrags = null)
    {
        var allowRemoval = !_initialLoadAttempted;
        _initialLoadAttempted = true;
        var config = taskQueueViewModel.Processor.InstanceConfiguration;
        using var publication = taskQueueViewModel.SuppressTaskStateSaving();
        var failureKey = LangKeys.TaskConfigurationReadFailed;
        try
        {
            if (!allowRemoval || oldDrags != null || prepared?.Matches(config, maaInterface) != true) prepared = null;
            TaskQueueState saved = new();
            if (prepared == null && !config.TryReadTaskState(out saved, out var readError))
                throw new InvalidOperationException(readError);
            failureKey = LangKeys.TaskConfigurationDefinitionsNotLoaded;
            if (maaInterface?.Task == null)
                throw new InvalidOperationException("资源任务定义未完整加载，已保留原任务配置。");
            if (oldDrags != null)
                saved.Tasks = oldDrags.Where(item => !item.IsResourceOptionItem && item.InterfaceItem != null)
                    .Select(item => item.InterfaceItem!.Clone()).ToList();

            failureKey = LangKeys.TaskConfigurationDefinitionsInvalid;
            var result = prepared?.Result ?? TaskQueueReconciler.ReconcileDetached(saved, maaInterface, ClientLaunchId,
                allowRemoval, AddTaskDialogViewModel.SpecialActionNames);
            failureKey = LangKeys.TaskConfigurationSaveFailed;
            if (!config.TryCommitTaskState(result.State, out var saveError))
            {
                failureKey = TaskConfigurationFeedback.GetSaveFailureKey(config);
                throw new InvalidOperationException(saveError);
            }
            failureKey = LangKeys.TaskConfigurationSyncFailed;
            taskQueueViewModel.IsTaskConfigurationValid = true;
            if (result.FollowingDefaultCount > 0)
                LoggerHelper.Info($"选项值等于当前资源默认，已改为跟随默认：{result.FollowingDefaultCount} 项");
            var skipped = prepared?.SkippedNullTasks ?? saved.SkippedNullTasks;
            if (skipped > 0)
                LoggerHelper.Warning($"任务配置中有 {skipped} 个空任务项（旧版本切换实例时误写），已忽略并清除");

            if (firstTask)
            {
                InitializeResources();
                firstTask = false;
            }
            var previousRows = (oldDrags ?? taskQueueViewModel.TaskItemViewModels)
                .Where(item => !item.IsResourceOptionItem)
                .GroupBy(item => (item.InterfaceItem?.Name,
                    item.InterfaceItem?.Entry != null && AddTaskDialogViewModel.SpecialActionNames.Contains(item.InterfaceItem.Entry)))
                .ToDictionary(group => group.Key, group => new Queue<DragItemViewModel>(group));
            var drags = result.State.Tasks.Select(task =>
            {
                var item = new DragItemViewModel(task) { OwnerViewModel = taskQueueViewModel };
                var isSpecial = task.Entry != null && AddTaskDialogViewModel.SpecialActionNames.Contains(task.Entry);
                if (previousRows.TryGetValue((task.Name, isSpecial), out var previous) && previous.Count > 0)
                    item.CopyRuntimeStateFrom(previous.Dequeue());
                item.IsDefinitionAvailable = isSpecial || !result.MissingNames.Contains(task.Name ?? string.Empty);
                item.UnavailableReasonKey = item.IsDefinitionAvailable ? null : result.CircuitBroken
                    ? LangKeys.TaskCleanupPaused
                    : LangKeys.TaskMissingFromResource;
                if (isSpecial) task.Description = AddTaskDialogViewModel.GetSpecialTaskDescription(task.Entry!);
                return item;
            }).ToList();
            UpdateViewModels(drags, prepared?.Templates ?? tasks.Select(t => t.Clone()).ToList());
            if (result.CircuitBroken)
                ToastHelper.Warn(LangKeys.TaskConfigurationTitle.ToLocalization(), LangKeys.TaskCleanupPaused.ToLocalization());
            foreach (var group in result.RemovedNames.GroupBy(name => name))
                LoggerHelper.Info($"自动移除仍缺失的资源任务：{group.Key}，数量={group.Count()}");
            return true;
        }
        catch (Exception ex)
        {
            taskQueueViewModel.IsTaskConfigurationValid = false;
            LoggerHelper.Error("任务配置同步失败，未初始化或覆盖原任务队列。", ex);
            ToastHelper.Warn(LangKeys.TaskConfigurationTitle.ToLocalization(), failureKey.ToLocalization());
            return false;
        }
    }

    private void InitializeResources()
    {
        var allResources = maaInterface?.Resources.Values.Count > 0
            ? maaInterface.Resources.Values.ToList()
            :
            [
                new()
                {
                    Name = "Default",
                    Path = [MaaProcessor.ResourceBase]
                }
            ];

        // 获取当前控制器的名称
        var currentControllerName = GetCurrentControllerName();

        // 根据控制器过滤资源
        var filteredResources = FilterResourcesByController(allResources, currentControllerName);

        foreach (var resource in filteredResources)
        {
            resource.InitializeDisplayName();
            // 初始化资源的 SelectOptions
            InitializeResourceSelectOptions(resource, maaInterface, taskQueueViewModel.Processor.InstanceConfiguration);
        }
        taskQueueViewModel.CurrentResources = new ObservableCollection<MaaInterface.MaaInterfaceResource>(filteredResources);
        taskQueueViewModel.CurrentResource = taskQueueViewModel.Processor.InstanceConfiguration.GetValue(ConfigurationKeys.Resource, string.Empty);
        if (taskQueueViewModel.CurrentResources.Count > 0 && taskQueueViewModel.CurrentResources.All(r => r.Name != taskQueueViewModel.CurrentResource))
            taskQueueViewModel.CurrentResource = taskQueueViewModel.CurrentResources[0].Name ?? "Default";

        // 初始化 global_option 与 setting 的 SelectOptions（存放于当前实例的 TaskQueueViewModel，展示于设置页）
        InitializeGlobalSelectOptions();
        InitializeSettingSectionOptions();

        // 初始化当前控制器的 SelectOptions（供 OptionParameterMerger.MergeScopes 使用）
        InitializeControllerSelectOptions();
    }

    /// <summary>
    /// 初始化 global_option 的 SelectOptions，写入当前实例并同步到 Interface.GlobalSelectOptions
    /// </summary>
    private void InitializeGlobalSelectOptions()
    {
        if (maaInterface == null || maaInterface.GlobalOption == null || maaInterface.GlobalOption.Count == 0)
        {
            taskQueueViewModel.GlobalSelectOptions = [];
            if (maaInterface != null)
                maaInterface.GlobalSelectOptions = null;
            return;
        }

        var config = taskQueueViewModel.Processor.InstanceConfiguration;
        var savedGlobalOptions = config.GetValue(
            ConfigurationKeys.GlobalOptionItems,
            new List<MaaInterface.MaaInterfaceSelectOption>());
        var savedDict = savedGlobalOptions?.ToDictionary(o => o.Name ?? string.Empty)
            ?? new Dictionary<string, MaaInterface.MaaInterfaceSelectOption>();

        var existingDict = (taskQueueViewModel.GlobalSelectOptions ?? [])
            .Where(o => !string.IsNullOrWhiteSpace(o.Name))
            .GroupBy(o => o.Name!)
            .ToDictionary(g => g.Key, g => g.First());

        var initialized = maaInterface.GlobalOption.Select(optionName =>
        {
            if (savedDict.TryGetValue(optionName, out var saved))
            {
                var savedOption = new MaaInterface.MaaInterfaceSelectOption
                {
                    Name = saved.Name,
                    Index = saved.Index,
                    SelectedCases = saved.SelectedCases != null ? new List<string>(saved.SelectedCases) : null,
                    SubOptions = saved.SubOptions != null ? CloneSubOptions(saved.SubOptions) : null,
                };
                savedOption.CopySelectionFrom(saved);
                savedOption.CopyInputDataFrom(saved);
                PrepareOption(maaInterface, savedOption);
                return savedOption;
            }
            if (existingDict.TryGetValue(optionName, out var existing))
            {
                PrepareOption(maaInterface, existing);
                return existing;
            }
            var opt = new MaaInterface.MaaInterfaceSelectOption { Name = optionName };
            PrepareOption(maaInterface, opt);
            return opt;
        }).ToList();

        taskQueueViewModel.GlobalSelectOptions = initialized;
        maaInterface.GlobalSelectOptions = initialized;
    }

    /// <summary>
    /// 初始化 PI v2.8.0 setting 分区中未归属于 global_option 的专属选项（线程安全，不触碰 UI）
    /// </summary>
    private void InitializeSettingSectionOptions()
    {
        if (maaInterface?.Setting is not { Count: > 0 })
        {
            taskQueueViewModel.SettingSectionOptions = new Dictionary<string, List<MaaInterface.MaaInterfaceSelectOption>>(StringComparer.Ordinal);
            return;
        }

        var claimedOptionNames = new HashSet<string>(maaInterface.GlobalOption ?? [], StringComparer.Ordinal);
        var config = taskQueueViewModel.Processor.InstanceConfiguration;
        var savedBuckets = config.GetValue(
            ConfigurationKeys.ResourceOptionItems,
            new Dictionary<string, List<MaaInterface.MaaInterfaceSelectOption>>());

        var nextSections = new Dictionary<string, List<MaaInterface.MaaInterfaceSelectOption>>(StringComparer.Ordinal);

        foreach (var setting in maaInterface.Setting)
        {
            if (string.IsNullOrWhiteSpace(setting.Name) || setting.Option is not { Count: > 0 })
                continue;

            var settingOnlyNames = setting.Option
                .Where(name => !string.IsNullOrWhiteSpace(name) && claimedOptionNames.Add(name))
                .ToList();

            if (settingOnlyNames.Count == 0)
                continue;

            var bucketKey = $"__Setting__{setting.Name}";
            Dictionary<string, MaaInterface.MaaInterfaceSelectOption>? savedDict = null;
            if (savedBuckets.TryGetValue(bucketKey, out var savedList) && savedList != null)
            {
                savedDict = savedList
                    .Where(o => !string.IsNullOrWhiteSpace(o.Name))
                    .GroupBy(o => o.Name!)
                    .ToDictionary(g => g.Key, g => g.First());
            }

            Dictionary<string, MaaInterface.MaaInterfaceSelectOption>? existingDict = null;
            if (taskQueueViewModel.SettingSectionOptions?.TryGetValue(setting.Name, out var existingList) == true)
            {
                existingDict = existingList
                    .Where(o => !string.IsNullOrWhiteSpace(o.Name))
                    .GroupBy(o => o.Name!)
                    .ToDictionary(g => g.Key, g => g.First());
            }

            nextSections[setting.Name] = settingOnlyNames.Select(optionName =>
            {
                if (savedDict?.TryGetValue(optionName, out var saved) == true)
                {
                    var cloned = new MaaInterface.MaaInterfaceSelectOption
                    {
                        Name = saved.Name,
                        Index = saved.Index,
                        SelectedCases = saved.SelectedCases != null ? new List<string>(saved.SelectedCases) : null,
                        SubOptions = saved.SubOptions != null ? CloneSubOptions(saved.SubOptions) : null,
                    };
                    cloned.CopySelectionFrom(saved);
                    cloned.CopyInputDataFrom(saved);
                    PrepareOption(maaInterface, cloned);
                    return cloned;
                }
                if (existingDict?.TryGetValue(optionName, out var existing) == true)
                {
                    PrepareOption(maaInterface, existing);
                    return existing;
                }
                var opt = new MaaInterface.MaaInterfaceSelectOption { Name = optionName };
                PrepareOption(maaInterface, opt);
                return opt;
            }).ToList();
        }

        taskQueueViewModel.SettingSectionOptions = nextSections;
    }

    /// <summary>
    /// 初始化资源的 SelectOptions（从 Option 字符串列表转换为 MaaInterfaceSelectOption 列表）
    /// 只初始化顶级选项，子选项会在运行时由 UpdateSubOptions 动态创建
    /// 会保留已有的值并从配置中恢复保存的值
    /// </summary>
    public static void InitializeResourceSelectOptions(MaaInterface.MaaInterfaceResource resource, MaaInterface? maaInterface, InstanceConfiguration config)
    {
        if (resource.Option == null || resource.Option.Count == 0)
        {
            resource.SelectOptions = null;
            return;
        }

        // 收集所有子选项名称（这些选项不应该在顶级初始化）
        var subOptionNames = new HashSet<string>();
        foreach (var optionName in resource.Option)
        {
            if (maaInterface?.Option?.TryGetValue(optionName, out var interfaceOption) == true)
            {
                if (interfaceOption.Cases != null)
                {
                    foreach (var caseOption in interfaceOption.Cases)
                    {
                        if (caseOption.Option != null)
                        {
                            foreach (var subOptionName in caseOption.Option)
                            {
                                subOptionNames.Add(subOptionName);
                            }
                        }
                    }
                }
            }
        }

        // 获取已保存的配置
        var savedResourceOptions = config.GetValue(
            ConfigurationKeys.ResourceOptionItems,
            new Dictionary<string, List<MaaInterface.MaaInterfaceSelectOption>>());

        Dictionary<string, MaaInterface.MaaInterfaceSelectOption>? savedDict = null;
        if (savedResourceOptions.TryGetValue(resource.Name ?? string.Empty, out var savedOptions) && savedOptions != null)
        {
            savedDict = savedOptions.ToDictionary(o => o.Name ?? string.Empty);
        }

        // 保留已有的 SelectOptions 值
        var existingDict = resource.SelectOptions?.ToDictionary(o => o.Name ?? string.Empty)
            ?? new Dictionary<string, MaaInterface.MaaInterfaceSelectOption>();

        // 只初始化顶级选项（不是子选项的选项）
        resource.SelectOptions = resource.Option
            .Where(optionName => !subOptionNames.Contains(optionName))
            .Select(optionName =>
            {
                // 配置文件中的值属于当前实例，应优先于 Interface 上其他实例留下的运行时状态。
                if (savedDict?.TryGetValue(optionName, out var savedOpt) == true)
                {
                    // 克隆保存的选项，避免引用问题
                    var clonedOpt = new MaaInterface.MaaInterfaceSelectOption
                    {
                        Name = savedOpt.Name,
                        Index = savedOpt.Index,
                        SubOptions = savedOpt.SubOptions != null ? CloneSubOptions(savedOpt.SubOptions) : null,
                        SelectedCases = savedOpt.SelectedCases != null ? new List<string>(savedOpt.SelectedCases) : null,
                    };
                    clonedOpt.CopySelectionFrom(savedOpt);
                    clonedOpt.CopyInputDataFrom(savedOpt);
                    PrepareOption(maaInterface, clonedOpt);
                    return clonedOpt;
                }
                if (existingDict.TryGetValue(optionName, out var existingOpt))
                {
                    PrepareOption(maaInterface, existingOpt);
                    return existingOpt;
                }
                // 最后创建新的，只带名字，取值跟随当前默认
                var selectOption = new MaaInterface.MaaInterfaceSelectOption
                {
                    Name = optionName
                };
                PrepareOption(maaInterface, selectOption);
                return selectOption;
            }).ToList();
    }

    /// <summary>
    /// 克隆子选项列表
    /// </summary>
    private static List<MaaInterface.MaaInterfaceSelectOption> CloneSubOptions(List<MaaInterface.MaaInterfaceSelectOption> subOptions)
    {
        return subOptions.Select(opt =>
        {
            var clone = new MaaInterface.MaaInterfaceSelectOption
            {
                Name = opt.Name,
                Index = opt.Index,
                SubOptions = opt.SubOptions != null ? CloneSubOptions(opt.SubOptions) : null,
                SelectedCases = opt.SelectedCases != null ? new List<string>(opt.SelectedCases) : null,
            };
            clone.CopySelectionFrom(opt);
            clone.CopyInputDataFrom(opt);
            return clone;
        }).ToList();
    }
    /// <summary>
    /// 获取当前控制器的名称
    /// </summary>
    public string? GetCurrentControllerName()
    {
        return GetControllerName(taskQueueViewModel.CurrentController, maaInterface, taskQueueViewModel.GetCurrentControllerName());
    }

    public static string? GetControllerName(MaaControllerTypes currentControllerType, MaaInterface? maaInterface,
        string? controllerName)
    {
        return MaaInterfaceActivationHelper.ResolveControllerName(maaInterface, currentControllerType, controllerName);
    }

    /// <summary>
    /// 根据控制器过滤资源
    /// </summary>
    /// <param name="resources">所有资源列表</param>
    /// <param name="controllerName">当前控制器名称</param>
    /// <returns>过滤后的资源列表</returns>
    public static List<MaaInterface.MaaInterfaceResource> FilterResourcesByController(
        List<MaaInterface.MaaInterfaceResource> resources,
        string? controllerName)
    {
        return resources.Where(r =>
        {
            // 如果资源没有指定 controller，则支持所有控制器
            if (r.Controller == null || r.Controller.Count == 0)
                return true;

            // 如果当前控制器名称为空，则显示所有资源
            if (string.IsNullOrWhiteSpace(controllerName))
                return true;

            // 检查资源是否支持当前控制器
            return r.Controller.Any(c =>
                c.Equals(controllerName, StringComparison.OrdinalIgnoreCase));
        }).ToList();
    }

    /// <summary>
    /// 准备一个已保存或新建的选项：登记密码字段，并按当前定义把等于默认的值改为跟随默认、把合法旧序号补写为名称。
    /// 不写入任何默认值，也不预建子选项；没有用户值的项在读取时由 OptionValues 取当前默认。
    /// </summary>
    /// <returns>改为跟随默认的已存值个数。</returns>
    public static int PrepareOption(MaaInterface? @interface, MaaInterface.MaaInterfaceSelectOption option)
    {
        if (@interface?.Option == null) return 0;
        option.ProtectInputData(@interface.Option);
        return OptionValues.Normalize(@interface.Option, option);
    }

    private void UpdateViewModels(IList<DragItemViewModel> drags, List<MaaInterface.MaaInterfaceTask> tasks)
    {
        // 克隆任务对象，避免多实例共享同一个 MaaInterfaceTask 对象
        var newItems = tasks.Select(t => new DragItemViewModel(t) { OwnerViewModel = taskQueueViewModel }).ToList();
        foreach (var item in newItems)
        {
            if (item.InterfaceItem?.Option != null && !drags.Any())
                item.InterfaceItem.Option.ForEach(option => PrepareOption(maaInterface, option));
        }

        // 检查当前资源是否有全局选项配置
        var currentResourceName = taskQueueViewModel.CurrentResource;
        var currentResource = taskQueueViewModel.CurrentResources
            .FirstOrDefault(r => r.Name == currentResourceName);

        // 创建最终的任务列表（setting 与 global_option 已迁移至设置页，任务列表仅保留 resource.option、controller.option 与普通任务）
        var finalItems = new List<DragItemViewModel>();

        // 如果当前资源有 option 配置，置顶添加资源设置项
        if (currentResource?.Option is {Count: > 0})
        {
            var resourceOptionItem = CreateResourceOptionItem(currentResource, drags);
            if (resourceOptionItem != null)
            {
                finalItems.Add(resourceOptionItem);
            }
        }

        // 如果当前控制器有 option 配置，在资源选项后添加控制器设置项
        var currentControllerObj = GetCurrentControllerObject();
        if (currentControllerObj?.Option is { Count: > 0 } && currentControllerObj.SelectOptions is { Count: > 0 })
        {
            var controllerOptionItem = CreateControllerOptionItem(currentControllerObj, drags);
            if (controllerOptionItem != null)
                finalItems.Add(controllerOptionItem);
        }

        // An explicitly empty queue stays empty; seeding is owned by the reconciler.
        finalItems.AddRange(drags.Where(item => !item.IsResourceOptionItem));

        // UI 线程更新集合，确保 TaskList 刷新
        DispatcherHelper.RunOnMainThread(() =>
        {
            using var publication = taskQueueViewModel.SuppressTaskStateSaving();
            // 启动任务时会重建列表，发布前读取用户当前打开的设置项。
            var previousItems = taskQueueViewModel.TaskItemViewModels;
            var selected = previousItems.FirstOrDefault(item => item.EnableSetting && item.IsTaskSupported);

            taskQueueViewModel.Processor.TasksSource = new(newItems);
            taskQueueViewModel.TaskItemViewModels = new(finalItems);

            // 根据当前资源更新任务的可见性
            taskQueueViewModel.UpdateTasksForResource(currentResourceName);
            RestoreSettingsSelection(previousItems, taskQueueViewModel.TaskItemViewModels, selected);
        });
    }

    internal static void RestoreSettingsSelection(IEnumerable<DragItemViewModel> previousItems,
        IEnumerable<DragItemViewModel> currentItems, DragItemViewModel? selected)
    {
        if (selected == null) return;

        var replacement = selected.IsResourceOptionItem
            ? currentItems.FirstOrDefault(item => item.IsResourceOptionItem && item.ResourceItem?.Name == selected.ResourceItem?.Name)
            : TaskRunSelection.Rebind(previousItems, currentItems, [selected]).FirstOrDefault();
        if (replacement?.IsTaskSupported == true)
            replacement.EnableSetting = true;
    }

    /// <summary>
    /// 获取当前控制器对象
    /// </summary>
    private MaaInterface.MaaResourceController? GetCurrentControllerObject()
    {
        return MaaInterfaceActivationHelper.ResolveControllerDefinition(
            maaInterface?.Controller, taskQueueViewModel.CurrentController, taskQueueViewModel.GetCurrentControllerName());
    }

    /// <summary>
    /// 初始化当前控制器的 SelectOptions，供 OptionParameterMerger.MergeScopes 使用
    /// </summary>
    private void InitializeControllerSelectOptions()
    {
        var controller = GetCurrentControllerObject();
        if (controller?.Option == null || controller.Option.Count == 0)
        {
            if (controller != null) controller.SelectOptions = null;
            return;
        }

        var config = taskQueueViewModel.Processor.InstanceConfiguration;
        var savedOptions = config.GetValue(
            ConfigurationKeys.ControllerOptionItems,
            new Dictionary<string, List<MaaInterface.MaaInterfaceSelectOption>>());

        Dictionary<string, MaaInterface.MaaInterfaceSelectOption>? savedDict = null;
        if (savedOptions.TryGetValue(controller.Name ?? string.Empty, out var savedList) && savedList != null)
            savedDict = savedList.ToDictionary(o => o.Name ?? string.Empty);

        var existingDict = controller.SelectOptions?.ToDictionary(o => o.Name ?? string.Empty)
            ?? new Dictionary<string, MaaInterface.MaaInterfaceSelectOption>();

        controller.SelectOptions = controller.Option.Select(optionName =>
        {
            if (savedDict?.TryGetValue(optionName, out var saved) == true)
            {
                var savedOption = new MaaInterface.MaaInterfaceSelectOption
                {
                    Name = saved.Name,
                    Index = saved.Index,
                    SelectedCases = saved.SelectedCases != null ? new List<string>(saved.SelectedCases) : null,
                    SubOptions = saved.SubOptions != null ? CloneSubOptions(saved.SubOptions) : null,
                };
                savedOption.CopySelectionFrom(saved);
                savedOption.CopyInputDataFrom(saved);
                PrepareOption(maaInterface, savedOption);
                return savedOption;
            }
            if (existingDict.TryGetValue(optionName, out var existing))
            {
                PrepareOption(maaInterface, existing);
                return existing;
            }
            var opt = new MaaInterface.MaaInterfaceSelectOption { Name = optionName };
            PrepareOption(maaInterface, opt);
            return opt;
        }).ToList();
    }

    /// <summary>
    /// 创建控制器级别选项的置顶任务项
    /// </summary>
    private DragItemViewModel? CreateControllerOptionItem(MaaInterface.MaaResourceController controller, IList<DragItemViewModel>? existingDrags)
    {
        if (controller.SelectOptions == null || controller.SelectOptions.Count == 0)
            return null;

        var syntheticName = $"__ControllerOption__{controller.Name}";
        var existing = existingDrags?.FirstOrDefault(d =>
            d.IsResourceOptionItem && d.ResourceItem?.Name == syntheticName);
        if (existing != null)
            return existing;

        // Name 固定为 "__ControllerOption__{controllerName}"，由 DragItemViewModel 按 Name 处理 i18n 显示
        var syntheticResource = new MaaInterface.MaaInterfaceResource
        {
            Name = syntheticName,
            SelectOptions = controller.SelectOptions,
        };
        syntheticResource.InitializeDisplayName();

        var item = new DragItemViewModel(syntheticResource) { OwnerViewModel = taskQueueViewModel };
        item.IsVisible = true;
        return item;
    }

    /// <summary>
    /// 创建资源全局选项的任务项
    /// </summary>
    private DragItemViewModel? CreateResourceOptionItem(MaaInterface.MaaInterfaceResource resource, IList<DragItemViewModel>? existingDrags)
    {
        if (resource.Option == null || resource.Option.Count == 0)
            return null;

        // 从配置中加载已保存的资源选项
        var savedResourceOptions = taskQueueViewModel.Processor.InstanceConfiguration.GetValue(
            ConfigurationKeys.ResourceOptionItems,
            new Dictionary<string, List<MaaInterface.MaaInterfaceSelectOption>>());

        // 检查是否已经存在对应的资源设置项
        var existingResourceItem = existingDrags?.FirstOrDefault(d =>
            d.IsResourceOptionItem && d.ResourceItem?.Name == resource.Name);

        if (existingResourceItem != null)
        {
            // 更新已存在的资源设置项的 SelectOptions
            if (resource.SelectOptions != null && existingResourceItem.ResourceItem != null)
            {
                // 合并已保存的选项值
                MergeResourceSelectOptions(existingResourceItem.ResourceItem, resource);
            }
            return existingResourceItem;
        }

        // 如果配置中有保存的选项值，恢复它们
        if (savedResourceOptions.TryGetValue(resource.Name ?? string.Empty, out var savedOptions) && savedOptions != null)
        {
            // 恢复配置中保存的选项值到 resource.SelectOptions
            if (resource.SelectOptions != null)
            {
                var savedDict = savedOptions.ToDictionary(o => o.Name ?? string.Empty);
                foreach (var opt in resource.SelectOptions)
                {
                    if (savedDict.TryGetValue(opt.Name ?? string.Empty, out var savedOpt))
                    {
                        opt.CopySelectionFrom(savedOpt);
                        opt.CopyInputDataFrom(savedOpt);
                        opt.SubOptions = savedOpt.SubOptions == null ? null : CloneSubOptions(savedOpt.SubOptions);
                        opt.SelectedCases = savedOpt.SelectedCases != null ? new List<string>(savedOpt.SelectedCases) : null;
                        PrepareOption(maaInterface, opt);
                    }
                }
            }
        }

        // 创建新的资源设置项
        var resourceItem = new DragItemViewModel(resource) { OwnerViewModel = taskQueueViewModel };

        // 设置 IsVisible 为 true，因为资源设置项有选项需要显示
        resourceItem.IsVisible = true;

        return resourceItem;
    }

    /// <summary>
    /// 合并资源的 SelectOptions（保留用户已选择的值）
    /// </summary>
    private void MergeResourceSelectOptions(MaaInterface.MaaInterfaceResource existingResource, MaaInterface.MaaInterfaceResource newResource)
    {
        if (newResource.SelectOptions == null)
        {
            existingResource.SelectOptions = null;
            return;
        }

        var existingDict = existingResource.SelectOptions?.ToDictionary(o => o.Name ?? string.Empty)
            ?? new Dictionary<string, MaaInterface.MaaInterfaceSelectOption>();

        existingResource.SelectOptions = newResource.SelectOptions.Select(newOpt =>
        {
            if (existingDict.TryGetValue(newOpt.Name ?? string.Empty, out var existingOpt))
            {
                // 保留用户选择的值
                newOpt.CopySelectionFrom(existingOpt);
                newOpt.CopyInputDataFrom(existingOpt);
                newOpt.SelectedCases = existingOpt.SelectedCases == null ? null : new(existingOpt.SelectedCases);
                newOpt.SubOptions = existingOpt.SubOptions == null ? null : CloneSubOptions(existingOpt.SubOptions);
                PrepareOption(maaInterface, newOpt);
            }
            return newOpt;
        }).ToList();
    }
}
