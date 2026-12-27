using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Lang.Avalonia.MarkupExtensions;
using MFAAvalonia.Controls;
using MFAAvalonia.Configuration;
using MFAAvalonia.Extensions.MaaFW;
using MFAAvalonia.Extensions;
using MFAAvalonia.Helper;
using SukiUI.Controls;
using SukiUI.MessageBox;
using MFAAvalonia.ViewModels.Other;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace MFAAvalonia.Views.UserControls;

public partial class InstanceTabBar : UserControl
{
    public InstanceTabBar()
    {
        InitializeComponent();
    }

    private void InitializeComponent()
    {
        AvaloniaXamlLoader.Load(this);
        var content = this.FindControl<Grid>("InstanceContent")!;
        var pages = new InstancePageHost<InstanceTabViewModel>(content,
            tab => new MFAAvalonia.Views.Pages.TaskQueueView { DataContext = tab.TaskQueueViewModel },
            (view, active) => ((MFAAvalonia.Views.Pages.TaskQueueView)view).SetPageActive(active));
        InstanceTabBarViewModel? source = null;

        bool preparationPending = false;
        void SchedulePreparation()
        {
            if (preparationPending || source?.CanPreparePages != true || !pages.HasRoom
                || TopLevel.GetTopLevel(content) is not { } window) return;
            preparationPending = true;
            // One neighbour per frame, below rendering and input. Resolve the live selection
            // here rather than retaining stale tabs across a close or a group change.
            window.RequestAnimationFrame(_ => Dispatcher.UIThread.Post(() =>
            {
                preparationPending = false;
                if (!content.IsEffectivelyVisible || !content.IsLoaded || !pages.HasRoom ||
                    source is not { ActiveTab: { } active } vm || active != pages.Current) return;
                // Do not build a third task view during the two-page slide.
                if (pages.IsTransitioning)
                {
                    SchedulePreparation();
                    return;
                }
                var tabs = vm.VisibleTabs;
                var index = tabs.IndexOf(active);
                if (index < 0) return;
                try
                {
                    for (var distance = 1; distance < tabs.Count; distance++)
                    {
                        if ((index + distance < tabs.Count && pages.TryPrepare(tabs[index + distance])) ||
                            (index >= distance && pages.TryPrepare(tabs[index - distance])))
                        {
                            SchedulePreparation();
                            break;
                        }
                    }
                }
                catch (Exception ex)
                {
                    LoggerHelper.Warning($"Instance page preparation failed: {ex.Message}");
                }
            }, DispatcherPriority.ContextIdle));
        }

        void ShowSelection(bool animate)
        {
            if (source is not { ActiveTab: { } tab } vm || !vm.Tabs.Contains(tab)) return;
            var from = pages.Current;
            if (from == tab) return;
            var direction = animate && from != null ? Math.Sign(vm.Tabs.IndexOf(tab) - vm.Tabs.IndexOf(from)) : 0;
            pages.Show(tab, direction);
            SchedulePreparation();
        }

        void SelectionChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs args)
        {
            if (args.PropertyName == nameof(InstanceTabBarViewModel.CanPreparePages)) SchedulePreparation();
            if (args.PropertyName == nameof(InstanceTabBarViewModel.ActiveTab)) ShowSelection(true);
        }

        void VisibleTabsChanged(object? sender, System.Collections.Specialized.NotifyCollectionChangedEventArgs args)
            => SchedulePreparation();

        void TabsChanged(object? sender, System.Collections.Specialized.NotifyCollectionChangedEventArgs args)
        {
            if (source == null) return;
            pages.Prune(source.Tabs.Contains);
            ShowSelection(false);
        }

        void BindPages(InstanceTabBarViewModel? vm)
        {
            if (source == vm) return;
            if (source != null)
            {
                source.PropertyChanged -= SelectionChanged;
                source.Tabs.CollectionChanged -= TabsChanged;
                source.VisibleTabs.CollectionChanged -= VisibleTabsChanged;
            }
            pages.FinishTransition();
            source = vm;
            if (vm == null) return;
            vm.PropertyChanged += SelectionChanged;
            vm.Tabs.CollectionChanged += TabsChanged;
            vm.VisibleTabs.CollectionChanged += VisibleTabsChanged;
            pages.Prune(vm.Tabs.Contains);
            SchedulePreparation();
            ShowSelection(false);
        }

        Loaded += (_, _) => BindPages(DataContext as InstanceTabBarViewModel);
        Unloaded += (_, _) => BindPages(null);
        DataContextChanged += (_, _) =>
        {
            if (IsLoaded) BindPages(DataContext as InstanceTabBarViewModel);
            if (DataContext is not InstanceTabBarViewModel) pages.Prune(_ => false);
        };

        var tabsControl = this.FindControl<InstanceTabsControl>("TabsControl");
        var instanceDropdown = this.FindControl<Popup>("InstanceDropdown");
        var dropdownButton = this.FindControl<Button>("DropdownButton");
        var caption = this.FindControl<Border>("WorkspaceCaption")!;
        SizeChanged += (_, e) => caption.IsVisible = e.NewSize.Width >= 560;
        var groupItems = this.FindControl<ItemsControl>("GroupSelector");
        if (groupItems != null)
        {
            // 分组按钮做好后给它挂右键菜单（重命名、删除）
            groupItems.ContainerPrepared += OnGroupContainerPrepared;
        }

        if (tabsControl != null)
        {
            tabsControl.ContainerPrepared += OnContainerPrepared;
            tabsControl.TabOrderChanged += OnTabOrderChanged;

            // 溢出按钮点击 → 打开下拉框
            tabsControl.OverflowButtonClicked += () =>
            {
                if (instanceDropdown != null)
                    instanceDropdown.PlacementTarget = tabsControl.OverflowButton ?? dropdownButton;

                if (DataContext is InstanceTabBarViewModel vm)
                    vm.ToggleDropdownCommand.Execute(null);
            };

            if (dropdownButton != null && instanceDropdown != null)
            {
                dropdownButton.Click += (_, _) =>
                {
                    // 左侧展开按钮点击时，确保下拉框从左侧按钮下方弹出
                    instanceDropdown.PlacementTarget = dropdownButton;
                };
            }

            // 将外部的 TabBarBackground Border 传给 InstanceTabsControl 用于 Clip 计算
            var tabBarBg = this.FindControl<Border>("TabBarBackgroundBorder");
            if (tabBarBg != null)
                tabsControl.SetExternalTabBarBackground(tabBarBg);

            // 模板应用后，将 PART_AddItemButton 设为预设菜单 Popup 的 PlacementTarget
            tabsControl.TemplateApplied += (_, _) =>
            {
                var addBtn = tabsControl.GetTemplateDescendants()
                    .OfType<Button>()
                    .FirstOrDefault(b => b.Name == "PART_AddItemButton");
                var popup = this.FindControl<Popup>("PresetMenuPopup");
                if (addBtn != null && popup != null)
                    popup.PlacementTarget = addBtn;
            };
        }
    }

    private void OnTabOrderChanged()
    {
        if (DataContext is InstanceTabBarViewModel vm)
            vm.SaveTabOrder();
    }

    private void OnContainerPrepared(object? sender, ContainerPreparedEventArgs e)
    {
        if (e.Container is DragTabItem dragTabItem)
        {
            dragTabItem.ContextMenu = CreateTabContextMenu(dragTabItem);
        }
    }

    private void OnGroupClicked(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: InstanceGroupViewModel group } && DataContext is InstanceTabBarViewModel vm)
            vm.SelectGroup(group);
    }

    private void OnGroupContainerPrepared(object? sender, ContainerPreparedEventArgs e)
    {
        if (e.Container is Control { DataContext: InstanceGroupViewModel group })
        {
            // 容器是复用的：从用户建的分组换成「全部」「未分组」时要把菜单清掉
            e.Container.ContextMenu = IsBuiltInGroup(group) ? null : CreateGroupContextMenu(group);
        }
    }

    /// <summary>「全部」「未分组」不是用户建的分组：不能重命名，也不能删除。</summary>
    private static bool IsBuiltInGroup(InstanceGroupViewModel group)
    {
        return group.Key == InstanceTabGrouping.AllKey || group.Key == InstanceTabGrouping.UngroupedKey;
    }

    /// <summary>
    /// 用户建的分组上面的右键菜单：重命名、删除。
    /// </summary>
    private ContextMenu CreateGroupContextMenu(InstanceGroupViewModel group)
    {
        var renameItem = new MenuItem
        {
            Header = "TabGroupRename".ToLocalization(),
            Icon = CreateMenuIcon(FluentIcons.Common.Icon.Edit)
        };
        renameItem.Click += (_, _) => (DataContext as InstanceTabBarViewModel)?.PromptRenameGroup(group);

        var removeItem = new MenuItem
        {
            Header = "TabGroupRemove".ToLocalization(),
            Icon = CreateMenuIcon(FluentIcons.Common.Icon.Dismiss)
        };
        removeItem.Click += async (_, _) =>
        {
            if (DataContext is not InstanceTabBarViewModel vm) return;

            var answer = await SukiMessageBox.ShowDialog(new SukiMessageBoxHost
            {
                Content = "TabGroupRemoveMessage".ToLocalizationFormatted(false, group.DisplayName),
                ActionButtonsPreset = SukiMessageBoxButtons.YesNo,
                IconPreset = SukiMessageBoxIcons.Warning
            }, new SukiMessageBoxOptions
            {
                Title = "TabGroupRemove".ToLocalization()
            });
            if (answer.Equals(SukiMessageBoxResult.Yes))
                vm.RemoveGroup(group);
        };

        return new ContextMenu
        {
            Items = { renameItem, removeItem }
        };
    }

    private ContextMenu CreateTabContextMenu(DragTabItem container)
    {
        var addItem = new MenuItem();
        addItem.Header = "新建标签页";
        addItem.Icon = new FluentIcons.Avalonia.Fluent.FluentIcon
        {
            Icon = FluentIcons.Common.Icon.Add,
            IconSize = FluentIcons.Common.IconSize.Size16,
            IconVariant = FluentIcons.Common.IconVariant.Regular
        };
        addItem.Click += async (_, _) =>
        {
            if (DataContext is InstanceTabBarViewModel vm)
                await vm.AddInstanceCommand.ExecuteAsync(null);
        };

        var copyItem = new MenuItem();
        copyItem.Header = "复制标签页";
        copyItem.Icon = new FluentIcons.Avalonia.Fluent.FluentIcon
        {
            Icon = FluentIcons.Common.Icon.Copy,
            IconSize = FluentIcons.Common.IconSize.Size16,
            IconVariant = FluentIcons.Common.IconVariant.Regular
        };
        copyItem.Click += async (_, _) =>
        {
            if (DataContext is not InstanceTabBarViewModel vm) return;
            if (container.DataContext is not InstanceTabViewModel tab) return;
            await DuplicateInstanceAsync(vm, tab);
        };

        var copyIdItem = new MenuItem
        {
            Header = "CopyInstanceId".ToLocalization(),
            Icon = new FluentIcons.Avalonia.Fluent.FluentIcon
            {
                Icon = FluentIcons.Common.Icon.Clipboard,
                IconSize = FluentIcons.Common.IconSize.Size16,
                IconVariant = FluentIcons.Common.IconVariant.Regular
            }
        };
        copyIdItem.Click += async (_, _) =>
        {
            if (container.DataContext is not InstanceTabViewModel tab) return;
            var clipboard = TopLevel.GetTopLevel(this)?.Clipboard;
            if (clipboard == null) return;

            await clipboard.SetTextAsync(tab.InstanceId);
            ToastHelper.Info(LangKeys.CopiedToClipboard.ToLocalization());
        };

        var exportItem = new MenuItem
        {
            Header = LangKeys.ExportInstanceConfig.ToLocalization(),
            Icon = CreateMenuIcon(FluentIcons.Common.Icon.Copy)
        };
        var exportClipboardItem = new MenuItem
        {
            Header = LangKeys.ExportToClipboard.ToLocalization(),
            Icon = CreateMenuIcon(FluentIcons.Common.Icon.Clipboard)
        };
        exportClipboardItem.Click += async (_, _) =>
        {
            if (container.DataContext is InstanceTabViewModel tab)
                await ExportInstanceToClipboardAsync(tab);
        };
        var exportFileItem = new MenuItem
        {
            Header = LangKeys.ExportToFile.ToLocalization(),
            Icon = CreateMenuIcon(FluentIcons.Common.Icon.FolderArrowLeft)
        };
        exportFileItem.Click += async (_, _) =>
        {
            if (container.DataContext is InstanceTabViewModel tab)
                await ExportInstanceToFileAsync(tab);
        };
        exportItem.Items.Add(exportClipboardItem);
        exportItem.Items.Add(exportFileItem);

        var importItem = new MenuItem
        {
            Header = LangKeys.ImportInstanceConfig.ToLocalization(),
            Icon = CreateMenuIcon(FluentIcons.Common.Icon.FolderArrowLeft)
        };
        var importClipboardItem = new MenuItem
        {
            Header = LangKeys.ImportFromClipboard.ToLocalization(),
            Icon = CreateMenuIcon(FluentIcons.Common.Icon.Clipboard)
        };
        importClipboardItem.Click += async (_, _) =>
        {
            if (container.DataContext is not InstanceTabViewModel tab) return;
            var clipboard = TopLevel.GetTopLevel(this)?.Clipboard;
            if (clipboard == null) return;
            await ImportInstanceAsync(await clipboard.TryGetTextAsync() ?? string.Empty, tab);
        };
        var importFileItem = new MenuItem
        {
            Header = LangKeys.ImportFromFile.ToLocalization(),
            Icon = CreateMenuIcon(FluentIcons.Common.Icon.FolderArrowLeft)
        };
        importFileItem.Click += async (_, _) =>
        {
            if (container.DataContext is InstanceTabViewModel tab)
                await ImportInstanceFromFileAsync(tab);
        };
        importItem.Items.Add(importClipboardItem);
        importItem.Items.Add(importFileItem);

        var renameItem = new MenuItem();
        renameItem.Header = "重命名";
        renameItem.Icon = new FluentIcons.Avalonia.Fluent.FluentIcon
        {
            Icon = FluentIcons.Common.Icon.Edit,
            IconSize = FluentIcons.Common.IconSize.Size16,
            IconVariant = FluentIcons.Common.IconVariant.Regular
        };
        renameItem.Click += (_, _) =>
        {
            if (DataContext is InstanceTabBarViewModel vm)
            {
                var tab = container.DataContext as InstanceTabViewModel;
                if (tab != null)
                    vm.RenameInstanceCommand.Execute(tab);
            }
        };

        // 移动到分组：子菜单在每次打开时按当前的分组重新填
        var moveToGroupItem = new MenuItem
        {
            Header = "TabGroupMoveTo".ToLocalization(),
            Icon = CreateMenuIcon(FluentIcons.Common.Icon.FolderArrowRight)
        };

        var closeItem = new MenuItem();
        closeItem.Header = "关闭标签页";
        closeItem.Icon = new FluentIcons.Avalonia.Fluent.FluentIcon
        {
            Icon = FluentIcons.Common.Icon.Dismiss,
            IconSize = FluentIcons.Common.IconSize.Size16,
            IconVariant = FluentIcons.Common.IconVariant.Regular
        };
        closeItem.Click += async (_, _) =>
        {
            if (DataContext is not InstanceTabBarViewModel vm) return;
            if (container.DataContext is not InstanceTabViewModel tab) return;
            await vm.CloseInstanceCommand.ExecuteAsync(tab);
        };

        var closeOthersItem = new MenuItem
        {
            Header = "关闭其他标签页",
            Icon = new FluentIcons.Avalonia.Fluent.FluentIcon
            {
                Icon = FluentIcons.Common.Icon.DismissCircle,
                IconSize = FluentIcons.Common.IconSize.Size16,
                IconVariant = FluentIcons.Common.IconVariant.Regular
            }
        };
        closeOthersItem.Click += async (_, _) =>
        {
            if (DataContext is not InstanceTabBarViewModel vm) return;
            if (container.DataContext is not InstanceTabViewModel currentTab) return;

            var toClose = vm.Tabs.Where(t => t != currentTab).ToList();
            foreach (var tab in toClose)
                await vm.CloseInstanceCommand.ExecuteAsync(tab);
        };

        var closeRightItem = new MenuItem
        {
            Header = "关闭右侧标签页",
            Icon = new FluentIcons.Avalonia.Fluent.FluentIcon
            {
                Icon = FluentIcons.Common.Icon.ArrowExit,
                IconSize = FluentIcons.Common.IconSize.Size16,
                IconVariant = FluentIcons.Common.IconVariant.Regular
            }
        };
        closeRightItem.Click += async (_, _) =>
        {
            if (DataContext is not InstanceTabBarViewModel vm) return;
            if (container.DataContext is not InstanceTabViewModel currentTab) return;

            // 「右侧」按标签栏上看得见的标签算：选了某个分组时，别的分组不在屏幕上
            var currentIndex = vm.VisibleTabs.IndexOf(currentTab);
            if (currentIndex < 0) return;

            var toClose = vm.VisibleTabs.Skip(currentIndex + 1).ToList();
            foreach (var tab in toClose)
                await vm.CloseInstanceCommand.ExecuteAsync(tab);
        };

        var menu = new ContextMenu
        {
            Items =
            {
                addItem,
                copyItem,
                copyIdItem,
                exportItem,
                importItem,
                renameItem,
                moveToGroupItem,
                new Separator(),
                closeItem,
                closeOthersItem,
                closeRightItem
            }
        };

        menu.Opening += (_, _) => FillMoveToGroupMenu(moveToGroupItem, container);

        menu.Opening += (_, _) =>
        {
            if (DataContext is not InstanceTabBarViewModel vm)
            {
                closeOthersItem.IsEnabled = false;
                closeRightItem.IsEnabled = false;
                return;
            }

            if (container.DataContext is not InstanceTabViewModel currentTab)
            {
                closeOthersItem.IsEnabled = false;
                closeRightItem.IsEnabled = false;
                return;
            }

            var currentIndex = vm.VisibleTabs.IndexOf(currentTab);
            var hasRight = currentIndex >= 0 && currentIndex < vm.VisibleTabs.Count - 1;

            closeOthersItem.IsEnabled = vm.Tabs.Count > 1;
            closeRightItem.IsEnabled = hasRight;
        };

        return menu;
    }

    /// <summary>
    /// 「移动到分组」子菜单：每个用户建的分组一项（这个实例现在所在的分组前面打勾），然后是「未分组」，最后是「新建分组…」。
    /// </summary>
    private void FillMoveToGroupMenu(MenuItem moveToGroupItem, DragTabItem container)
    {
        moveToGroupItem.Items.Clear();
        if (DataContext is not InstanceTabBarViewModel vm
            || container.DataContext is not InstanceTabViewModel tab)
        {
            moveToGroupItem.IsEnabled = false;
            return;
        }

        moveToGroupItem.IsEnabled = true;
        var current = vm.GroupOfTab(tab);
        foreach (var group in vm.Groups)
        {
            if (IsBuiltInGroup(group))
                continue;

            var target = group.Key;
            var item = new MenuItem { Header = (target == current ? "✓ " : "") + group.DisplayName };
            item.Click += (_, _) => vm.MoveTabToGroup(tab, target);
            moveToGroupItem.Items.Add(item);
        }

        // 「未分组」要单独加：分组条上没有落单的实例时不显示这一格，但要把实例拿出分组时总得有地方放。
        // 这个实例本来就在「未分组」里时不列，再列一项没有意义。
        if (current != InstanceTabGrouping.UngroupedKey)
        {
            var ungrouped = new MenuItem { Header = "TabGroupUngrouped".ToLocalization() };
            ungrouped.Click += (_, _) => vm.MoveTabToGroup(tab, InstanceTabGrouping.UngroupedKey);
            moveToGroupItem.Items.Add(ungrouped);
        }

        moveToGroupItem.Items.Add(new Separator());
        var newItem = new MenuItem { Header = "TabGroupAdd".ToLocalization() + "…" };
        newItem.Click += (_, _) => vm.PromptNewGroupForTab(tab);
        moveToGroupItem.Items.Add(newItem);
    }

    private static FluentIcons.Avalonia.Fluent.FluentIcon CreateMenuIcon(FluentIcons.Common.Icon icon) => new()
    {
        Icon = icon,
        IconSize = FluentIcons.Common.IconSize.Size16,
        IconVariant = FluentIcons.Common.IconVariant.Regular
    };

    private static string GetShareProjectName() =>
        string.IsNullOrWhiteSpace(MaaProcessor.Interface?.Name) ? "MFAAvalonia" : MaaProcessor.Interface.Name;

    private static string BuildInstanceExportText(InstanceTabViewModel tab)
    {
        var vm = tab.TaskQueueViewModel;
        vm.PersistConfigurationState();
        var config = tab.Processor.InstanceConfiguration;
        var payload = new InstanceConfigSharePayload
        {
            ControllerType = vm.CurrentController.ToString(),
            ControllerName = vm.GetCurrentControllerName(),
            ResourceName = vm.CurrentResource,
            Tasks = vm.TaskItemViewModels
                .Where(item => !item.IsResourceOptionItem && item.InterfaceItem != null)
                .Select(item => item.InterfaceItem!)
                .ToList(),
            GlobalOptions = config.GetValue(ConfigurationKeys.GlobalOptionItems, new List<MaaInterface.MaaInterfaceSelectOption>()),
            ControllerOptions = config.GetValue(ConfigurationKeys.ControllerOptionItems,
                new Dictionary<string, List<MaaInterface.MaaInterfaceSelectOption>>()),
            ResourceOptions = config.GetValue(ConfigurationKeys.ResourceOptionItems,
                new Dictionary<string, List<MaaInterface.MaaInterfaceSelectOption>>())
        };
        return InstanceConfigShareService.BuildExportText(GetShareProjectName(), tab.Name, payload);
    }

    private async Task ExportInstanceToClipboardAsync(InstanceTabViewModel tab)
    {
        try
        {
            var clipboard = TopLevel.GetTopLevel(this)?.Clipboard;
            if (clipboard == null) throw new InvalidOperationException("Clipboard is unavailable.");
            await clipboard.SetTextAsync(BuildInstanceExportText(tab));
            ToastHelper.Success(LangKeys.ExportInstanceConfig.ToLocalization(), LangKeys.ExportInstanceConfigSuccess.ToLocalization());
        }
        catch (Exception ex)
        {
            LoggerHelper.Error("Failed to export instance configuration to clipboard.", ex);
            ToastHelper.Error(LangKeys.ExportInstanceConfig.ToLocalization(), LangKeys.ExportInstanceConfigFailed.ToLocalization());
        }
    }

    private async Task ExportInstanceToFileAsync(InstanceTabViewModel tab)
    {
        try
        {
            var storageProvider = TopLevel.GetTopLevel(this)?.StorageProvider;
            if (storageProvider == null) throw new InvalidOperationException("Storage provider is unavailable.");
            var projectName = GetShareProjectName();
            var file = await storageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                Title = LangKeys.ExportInstanceConfig.ToLocalization(),
                DefaultExtension = "txt",
                SuggestedFileName = $"{InstanceConfigShareService.SanitizeFileName(projectName)}-{InstanceConfigShareService.SanitizeFileName(tab.Name)}.txt",
                FileTypeChoices = [new FilePickerFileType("Text") { Patterns = ["*.txt"] }]
            });
            if (file == null) return;

            await using var stream = await file.OpenWriteAsync();
            stream.SetLength(0);
            await using var writer = new StreamWriter(stream, new UTF8Encoding(false));
            await writer.WriteAsync(BuildInstanceExportText(tab));
            ToastHelper.Success(LangKeys.ExportInstanceConfig.ToLocalization(), LangKeys.ExportInstanceConfigSuccess.ToLocalization());
        }
        catch (Exception ex)
        {
            LoggerHelper.Error("Failed to export instance configuration to file.", ex);
            ToastHelper.Error(LangKeys.ExportInstanceConfig.ToLocalization(), LangKeys.ExportInstanceConfigFailed.ToLocalization());
        }
    }

    private async Task ImportInstanceFromFileAsync(InstanceTabViewModel? templateTab = null)
    {
        var storageProvider = TopLevel.GetTopLevel(this)?.StorageProvider;
        if (storageProvider == null) return;
        var files = await storageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = LangKeys.ImportInstanceConfig.ToLocalization(),
            AllowMultiple = false,
            FileTypeFilter = [new FilePickerFileType("Text") { Patterns = ["*.txt"] }]
        });
        if (files.Count == 0) return;

        try
        {
            await using var stream = await files[0].OpenReadAsync();
            using var reader = new StreamReader(stream, Encoding.UTF8, true);
            await ImportInstanceAsync(await reader.ReadToEndAsync(), templateTab);
        }
        catch (Exception ex)
        {
            LoggerHelper.Error("Failed to read instance configuration file.", ex);
            ToastHelper.Error(LangKeys.ImportInstanceConfig.ToLocalization(), LangKeys.ImportInstanceConfigInvalid.ToLocalization());
        }
    }

    private async Task ImportInstanceAsync(string rawText, InstanceTabViewModel? templateTab = null)
    {
        string? createdInstanceId = null;
        try
        {
            var result = InstanceConfigShareService.ParseImportText(GetShareProjectName(), rawText);
            var payload = result.Payload;
            var interfaceTasks = MaaProcessor.Interface?.Task ?? [];
            var exactKeys = interfaceTasks.Select(task => (task.Name, task.Entry)).ToHashSet();
            var entries = interfaceTasks.Where(task => !string.IsNullOrWhiteSpace(task.Entry))
                .Select(task => task.Entry!).ToHashSet(StringComparer.Ordinal);
            var filteredTasks = payload.Tasks.Where(task =>
                    exactKeys.Contains((task.Name, task.Entry))
                    || (!string.IsNullOrWhiteSpace(task.Entry) && entries.Contains(task.Entry!))
                    || (!string.IsNullOrWhiteSpace(task.Entry) && ViewModels.UsersControls.Settings.AddTaskDialogViewModel.SpecialActionNames.Contains(task.Entry!)))
                .ToList();

            var currentTasks = interfaceTasks
                .Where(task => !string.IsNullOrWhiteSpace(task.Name) && !string.IsNullOrWhiteSpace(task.Entry))
                .Select(task => $"{task.Name}{TaskLoader.NEW_SEPARATOR}{task.Entry}")
                .ToList();
            currentTasks.AddRange(filteredTasks
                .Where(task => !string.IsNullOrWhiteSpace(task.Name) && !string.IsNullOrWhiteSpace(task.Entry))
                .Select(task => $"{task.Name}{TaskLoader.NEW_SEPARATOR}{task.Entry}"));

            if (DataContext is not InstanceTabBarViewModel vm)
                throw new InvalidOperationException("Instance tab bar is unavailable.");

            templateTab ??= vm.ActiveTab ?? vm.Tabs.LastOrDefault();
            var newId = MaaProcessorManager.CreateInstanceId();
            createdInstanceId = newId;
            templateTab?.TaskQueueViewModel.PersistConfigurationState();
            templateTab?.Processor.InstanceConfiguration.CopyToNewInstance(newId);

            var config = new InstanceConfiguration(newId);
            config.SetValues(new Dictionary<string, object>
            {
                [ConfigurationKeys.CurrentController] = payload.ControllerType ?? MaaControllerTypes.Adb.ToString(),
                [ConfigurationKeys.CurrentControllerName] = payload.ControllerName ?? string.Empty,
                [ConfigurationKeys.Resource] = payload.ResourceName ?? string.Empty,
                [ConfigurationKeys.TaskItems] = filteredTasks,
                [ConfigurationKeys.CurrentTasks] = currentTasks.Distinct().ToList(),
                [ConfigurationKeys.GlobalOptionItems] = payload.GlobalOptions ?? [],
                [ConfigurationKeys.ControllerOptionItems] = payload.ControllerOptions ?? [],
                [ConfigurationKeys.ResourceOptionItems] = payload.ResourceOptions ?? []
            });
            config.RemoveValue(ConfigurationKeys.InstancePresetKey);

            var processor = MaaProcessorManager.Instance.CreateInstance(newId, false);
            var instanceName = string.IsNullOrWhiteSpace(result.InstanceName)
                ? MaaProcessorManager.Instance.GetInstanceName(newId)
                : result.InstanceName;
            MaaProcessorManager.Instance.SetInstanceName(newId, instanceName);
            if (!await processor.InitializeDataAsync())
                throw new InvalidOperationException("Failed to initialize the imported instance configuration.");

            LoggerHelper.UserAction(
                "导入实例配置",
                $"new={instanceName} ({newId}), tasks={filteredTasks.Count}",
                operation: "ImportInstanceConfig",
                instanceId: newId,
                instanceName: instanceName);

            vm.ReloadTabs();
            var importedTab = vm.Tabs.FirstOrDefault(item => item.Processor == processor);
            if (importedTab != null)
            {
                importedTab.UpdateName();
                vm.ActiveTab = importedTab;
            }
            vm.IsAddMenuOpen = false;
            createdInstanceId = null;
            ToastHelper.Success(LangKeys.ImportInstanceConfig.ToLocalization(),
                LangKeys.ImportInstanceConfigSuccess.ToLocalizationFormatted(false, filteredTasks.Count.ToString()));
        }
        catch (InstanceConfigImportException ex)
        {
            RollbackImportedInstance(createdInstanceId);
            var message = ex.Error switch
            {
                InstanceConfigImportError.ProjectMismatch => LangKeys.ImportInstanceConfigProjectMismatch,
                InstanceConfigImportError.UnsupportedVersion => LangKeys.ImportInstanceConfigUnsupportedVersion,
                _ => LangKeys.ImportInstanceConfigInvalid
            };
            ToastHelper.Error(LangKeys.ImportInstanceConfig.ToLocalization(), message.ToLocalization());
        }
        catch (Exception ex)
        {
            RollbackImportedInstance(createdInstanceId);
            LoggerHelper.Error("Failed to import instance configuration.", ex);
            ToastHelper.Error(LangKeys.ImportInstanceConfig.ToLocalization(), LangKeys.ImportInstanceConfigInvalid.ToLocalization());
        }
    }

    private static void RollbackImportedInstance(string? instanceId)
    {
        if (string.IsNullOrWhiteSpace(instanceId)) return;
        if (!MaaProcessorManager.Instance.RemoveInstance(instanceId))
            new InstanceConfiguration(instanceId).DeleteConfigFile();
    }

    private async void OnImportInstanceFromClipboardClick(object? sender, RoutedEventArgs e)
    {
        var clipboard = TopLevel.GetTopLevel(this)?.Clipboard;
        if (clipboard == null) return;
        await ImportInstanceAsync(await clipboard.TryGetTextAsync() ?? string.Empty);
    }

    private async void OnImportInstanceFromFileClick(object? sender, RoutedEventArgs e)
    {
        await ImportInstanceFromFileAsync();
    }

    private static void OnPresetDescriptionTogglePointerPressed(object? sender, PointerPressedEventArgs e)
        => e.Handled = true;

    private static void OnPresetDescriptionTogglePointerReleased(object? sender, PointerReleasedEventArgs e)
        => e.Handled = true;

    private static void OnPresetDescriptionToggleClick(object? sender, RoutedEventArgs e)
        => e.Handled = true;

    private static async Task DuplicateInstanceAsync(InstanceTabBarViewModel vm, InstanceTabViewModel sourceTab)
    {
        var sourceVm = sourceTab.TaskQueueViewModel;
        if (sourceVm != null)
        {
            sourceTab.Processor.InstanceConfiguration.SetValue(
                Configuration.ConfigurationKeys.TaskItems,
                sourceVm.TaskItemViewModels
                    .Where(m => !m.IsResourceOptionItem)
                    .Select(model => model.InterfaceItem)
                    .ToList());
        }

        var newId = MaaProcessorManager.CreateInstanceId();
        sourceTab.Processor.InstanceConfiguration.CopyToNewInstance(newId);
        new InstanceConfiguration(newId).RemoveValue(Configuration.ConfigurationKeys.InstancePresetKey);

        var processor = MaaProcessorManager.Instance.CreateInstance(newId, false);
        await processor.InitializeDataAsync();

        vm.ReloadTabs();
        var tab = vm.Tabs.FirstOrDefault(t => t.Processor == processor);
        if (tab != null)
            vm.ActiveTab = tab;
    }

    private void OnDropdownItemPressed(object? sender, PointerPressedEventArgs e)
    {
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;

        if (sender is Border border && border.DataContext is InstanceTabViewModel tab)
        {
            if (DataContext is InstanceTabBarViewModel viewModel)
            {
                viewModel.SelectInstanceCommand.Execute(tab);
            }
        }
    }

    private void OnDropdownCloseClicked(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        e.Handled = true;

        if (sender is Button btn && btn.DataContext is InstanceTabViewModel tab)
        {
            if (DataContext is InstanceTabBarViewModel vm)
                vm.CloseInstanceCommand.Execute(tab);
        }
    }

    private void OnRecentClosedItemPressed(object? sender, PointerPressedEventArgs e)
    {
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;

        if (sender is Border border && border.DataContext is RecentClosedInstanceItem item)
        {
            if (DataContext is InstanceTabBarViewModel viewModel)
            {
                viewModel.ReopenRecentClosedCommand.Execute(item);
            }
        }
    }
}
