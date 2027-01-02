using Avalonia.Controls;
using Avalonia.Threading;
using MFAAvalonia.Configuration;
using MFAAvalonia.Extensions.MaaFW;
using MFAAvalonia.Extensions.MfaUI;
using System.Text.Json;
using MFAAvalonia.Helper.ValueType;
using MFAAvalonia.ViewModels.Pages;
using System;
using System.Collections.ObjectModel;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using Xunit;

namespace MFAAvalonia.OptionDefaults.Tests;

public partial class OptionControlsTests
{
    [Fact]
    public Task DashboardAdaptsWithoutReplacingInputsOrCoveringResourceOptions() => Run(() =>
    {
        using var context = new OptionControlsTestContext();
        Avalonia.Application.Current!.Resources["MdXamlPlugin"] = new Markdown.Avalonia.MdAvPlugins();
        var view = new MFAAvalonia.Views.Pages.TaskQueueView();
        var device = view.FindControl<Grid>("DeviceSelectorPanel")!;
        var controller = view.FindControl<ComboBox>("ControllerComboBox")!;
        var actions = view.FindControl<StackPanel>("ConnectionButtonsPanel")!;
        var arrange = view.GetType().GetMethod("ArrangeToolbar", BindingFlags.NonPublic | BindingFlags.Instance)!;
        foreach (var (width, hasDevice, row) in new[] { (1200d, true, 0), (750d, true, 1), (500d, true, 2), (750d, false, 0) })
        {
            arrange.Invoke(view, [width, hasDevice, false]);
            Assert.Equal(row, Grid.GetRow(actions));
            Assert.Same(controller, view.FindControl<ComboBox>("ControllerComboBox"));
            if (hasDevice) Assert.Equal(width >= 900 ? 0 : 1, Grid.GetRow(device));
        }

        var list = view.FindControl<ListBox>("TaskListBox")!;
        var empty = view.FindControl<ScrollViewer>("QueueEmptyState")!;
        var refresh = view.GetType().GetMethod("UpdateTaskItemContainerVisibility", BindingFlags.NonPublic | BindingFlags.Instance)!;
        var options = TaskEditFixture.CreateRow(new() { Name = "options" });
        options.IsResourceOptionItem = true;
        list.ItemsSource = new[] { options };
        refresh.Invoke(view, null);
        Assert.True(empty.IsVisible);
        Assert.Equal(1, Grid.GetRowSpan(list));
        list.ItemsSource = new[] { options, TaskEditFixture.CreateRow(new() { Name = "A" }) };
        refresh.Invoke(view, null);
        Assert.False(empty.IsVisible);
        Assert.Equal(2, Grid.GetRowSpan(list));
    });

    [Fact]
    public Task QueueReloadKeepsSettingsOnTheSelectedTask() => Run(() =>
    {
        using var context = new OptionControlsTestContext();
        var vm = context.TaskQueue;

        DragItemViewModel CreateRow(string name, string document)
        {
            var row = TaskEditFixture.CreateRow(new() { Name = name, Entry = name, Document = [document] });
            row.OwnerViewModel = vm;
            row.IsTaskSupported = true;
            return row;
        }
        var second = CreateRow("B", "Second task");
        vm.TaskItemViewModels = [CreateRow("A", "First task"), second];

        Avalonia.Application.Current!.Resources["MdXamlPlugin"] = new Markdown.Avalonia.MdAvPlugins();
        var view = new MFAAvalonia.Views.Pages.TaskQueueView { DataContext = vm };
        var list = view.FindControl<ListBox>("TaskListBox")!;
        var introduction = view.FindControl<Markdown.Avalonia.MarkdownScrollViewer>("Introduction")!;
        // Exercise the real queue controls without rendering the surrounding dashboard templates.
        view.GetType().GetMethod("UpdateViewModelSubscription", BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(view, [vm]);
        list.SelectedItem = second;
        Assert.True(second.EnableSetting);
        Assert.Equal("Second task", introduction.Markdown);

        var previousRows = vm.TaskItemViewModels;
        var reloaded = CreateRow("B", "Second task");
        vm.TaskItemViewModels = [CreateRow("A", "First task"), reloaded];
        TaskLoader.RestoreSettingsSelection(previousRows, vm.TaskItemViewModels, second);
        view.GetType().GetMethod("ClearUnsupportedSelection", BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(view, null);
        Dispatcher.UIThread.RunJobs();

        Assert.Same(reloaded, list.SelectedItem);
        Assert.True(reloaded.EnableSetting);
        Assert.False(vm.TaskItemViewModels[0].EnableSetting);
        Assert.Equal("Second task", introduction.Markdown);
    });

    [Fact]
    public void TaskRunDetailsReflectIterationsAndFailure()
    {
        var row = TaskEditFixture.CreateRow(new() { Name = "A" });
        row.RunState = TaskRunState.Running;
        row.TotalRunCount = 1;
        Assert.False(row.ShowRunProgress);
        row.TotalRunCount = 12;
        row.CompletedRunCount = 3;
        Assert.True(row.ShowRunProgress);
        Assert.Equal("3/12", row.IterationLabel);
        row.RunState = TaskRunState.Failed;
        Assert.False(row.ShowRunProgress);
        Assert.False(row.ShowRunFailure);
        row.RunErrorMessage = "failure";
        Assert.True(row.ShowRunFailure);
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public Task DropRestoresSelectionAndAnimatesOnlyCommittedRows(bool animate, bool canSave) => Run(() =>
    {
        using var context = new OptionControlsTestContext();
        using var fixture = new TaskEditFixture();
        var vm = fixture.ViewModel;
        var original = vm.TaskItemViewModels;
        var moved = original[0];
        var neighbor = TaskEditFixture.CreateRow(new() { Name = "B", Entry = "EntryB" });
        using (vm.SuppressTaskStateSaving()) original.Add(neighbor);
        if (!canSave) Directory.CreateDirectory(fixture.Path + TaskConfigurationWriter.BackupSuffix);

        var list = new ListBox { DataContext = vm };
        list.Bind(ItemsControl.ItemsSourceProperty,
            new Avalonia.Data.Binding(nameof(TaskQueueViewModel.TaskItemViewModels)));
        MFAAvalonia.Extensions.DragDropExtensions.SetEnableAnimation(list, animate);
        list.SelectedItem = moved;
        context.Show(list);
        typeof(MFAAvalonia.Extensions.DragDropExtensions).GetMethod("ApplyReorder",
            BindingFlags.NonPublic | BindingFlags.Static)!.Invoke(null, [list, original, 0, 2]);
        list.UpdateLayout();

        Assert.Same(moved, list.SelectedItem);
        Assert.Same(moved, vm.TaskItemViewModels[canSave ? 1 : 0]);
        Assert.Same(neighbor, vm.TaskItemViewModels[canSave ? 0 : 1]);
        Assert.Equal(animate && canSave, list.ContainerFromIndex(0)!.RenderTransform is Avalonia.Media.TranslateTransform);
        Assert.Equal(animate && canSave, list.ContainerFromIndex(1)!.RenderTransform is Avalonia.Media.TranslateTransform);
        if (!canSave) Assert.Same(original, vm.TaskItemViewModels);
    });

    [Fact]
    public Task ResetClearsStoredPresetAndAllowsNewTasksAfterReopeningConfiguration() => Run(() =>
    {
        using var fixture = new TaskEditFixture("""
            {"TaskItems":[{"name":"A","entry":"EntryA"}],
             "CurrentTasks":["A<|||>EntryA"],"InstancePresetKey":"daily"}
            """);

        Assert.True(fixture.ViewModel.TryApplyTaskEdit(fixture.ViewModel.TaskItemViewModels,
            resetHistory: true, setPreset: true));

        var reopened = fixture.OpenConfiguration();
        Assert.True(reopened.TryReadTaskState(out var saved, out var error), error);
        Assert.Null(saved.PresetKey);
        var catalogue = new MaaInterface
        {
            Task = [new() { Name = "A", Entry = "EntryA" }, new() { Name = "B", Entry = "EntryB" }]
        };
        var reconciled = TaskQueueReconciler.Reconcile(saved, catalogue, "next-launch", true, new HashSet<string>());
        Assert.Equal(new[] { "A", "B" }, reconciled.State.Tasks.Select(task => task.Name));
    });

    [Fact]
    public Task TaskEditPublishesOnlyAfterCompleteStateIsWritten() => Run(() =>
    {
        using var fixture = new TaskEditFixture();
        var published = false;
        fixture.ViewModel.PropertyChanged += (sender, args) =>
        {
            if (args.PropertyName != nameof(TaskQueueViewModel.TaskItemViewModels)) return;
            Assert.True(fixture.Configuration.TryReadTaskState(out var saved, out _));
            Assert.Empty(saved.Tasks);
            Assert.Contains("A", saved.DeletedTaskNames);
            Assert.True(saved.KeepEmpty);
            published = true;
        };

        Assert.True(fixture.ViewModel.TryApplyTaskEdit([], deletedName: "A"));
        Assert.True(published);
        Assert.Empty(fixture.ViewModel.TaskItemViewModels);
    });

    [Fact]
    public Task FailedTaskEditKeepsOriginalCollectionAndConfiguration() => Run(() =>
    {
        using var fixture = new TaskEditFixture();
        Directory.CreateDirectory(fixture.Path + TaskConfigurationWriter.BackupSuffix);
        var originalCollection = fixture.ViewModel.TaskItemViewModels;
        var originalFile = File.ReadAllText(fixture.Path);

        Assert.False(fixture.ViewModel.TryApplyTaskEdit([], deletedName: "A"));
        Assert.Single(fixture.Errors);

        Assert.Same(originalCollection, fixture.ViewModel.TaskItemViewModels);
        Assert.Single(fixture.ViewModel.TaskItemViewModels);
        Assert.Equal(originalFile, File.ReadAllText(fixture.Path));
        Assert.True(fixture.Configuration.TryReadTaskState(out var saved, out _));
        Assert.Single(saved.Tasks);
        Assert.Empty(saved.DeletedTaskNames);
    });

    [Fact]
    public Task NestedPublishingScopesSuppressCheckboxWritesAndReleaseExactlyOnce() => Run(() =>
    {
        using var fixture = new TaskEditFixture();
        var originalFile = File.ReadAllText(fixture.Path);
        using (fixture.ViewModel.SuppressTaskStateSaving())
        {
            var inner = fixture.ViewModel.SuppressTaskStateSaving();
            fixture.ViewModel.TaskItemViewModels[0].IsChecked = false;
            inner.Dispose();
            inner.Dispose();
            Assert.True(fixture.ViewModel.IsPublishingTaskState);
            Assert.Equal(originalFile, File.ReadAllText(fixture.Path));
        }
        Assert.False(fixture.ViewModel.IsPublishingTaskState);
        Assert.True(fixture.ViewModel.TrySaveTaskItems());
        Assert.True(fixture.Configuration.TryReadTaskState(out var saved, out _));
        Assert.False(Assert.Single(saved.Tasks).Check);
    });

    [Fact]
    public Task ReplacingPublishedCollectionDoesNotImplicitlyEraseStoredQueue() => Run(() =>
    {
        using var fixture = new TaskEditFixture();
        var originalFile = File.ReadAllText(fixture.Path);
        fixture.ViewModel.TaskItemViewModels = [];
        Assert.Equal(originalFile, File.ReadAllText(fixture.Path));
        Assert.True(fixture.Configuration.TryReadTaskState(out var saved, out _));
        Assert.Single(saved.Tasks);
    });

    [Fact]
    public Task FailedOptionSaveRestoresSelectionInPublishedTaskModel() => Run(() =>
    {
        using var fixture = new TaskEditFixture();
        Directory.CreateDirectory(fixture.Path + TaskConfigurationWriter.BackupSuffix);
        fixture.ViewModel.TaskItemViewModels[0].InterfaceItem!.Option =
            [new() { Name = "mode", SelectedCase = "changed", Index = 3 }];
        Assert.False(fixture.ViewModel.TrySaveTaskItems());
        var restored = Assert.Single(fixture.ViewModel.TaskItemViewModels).InterfaceItem!;
        Assert.Equal("B", Assert.Single(restored.Option!).SelectedCase);
        Assert.Equal(1, restored.Option![0].Index);
    });

    [Fact]
    public Task CurrentResourceSavePreservesOtherResourceAndControllerBuckets() => Run(() =>
    {
        using var fixture = new TaskEditFixture("""
            {"TaskItems":[{"name":"A","entry":"EntryA"}],
             "ResourceOptionItems":{"R1":[{"name":"mode","selected_case":"old"}],"R2":[{"name":"mode","selected_case":"keep-resource"}]},
             "ControllerOptionItems":{"PC":[{"name":"mode","selected_case":"keep-controller"}]}}
            """);
        var resourceItem = (DragItemViewModel)RuntimeHelpers.GetUninitializedObject(typeof(DragItemViewModel));
        resourceItem.IsResourceOptionItem = true;
        resourceItem.ResourceItem = new MaaInterface.MaaInterfaceResource
        {
            Name = "R1", SelectOptions = [new() { Name = "mode", SelectedCase = "new" }]
        };
        fixture.ViewModel.TaskItemViewModels.Insert(0, resourceItem);

        Assert.True(fixture.ViewModel.TrySaveTaskItems());
        Assert.True(fixture.Configuration.TryReadTaskState(out var saved, out _));
        var resources = (Dictionary<string, List<MaaInterface.MaaInterfaceSelectOption>>)saved.ExtraValues[ConfigurationKeys.ResourceOptionItems]!;
        var controllers = (Dictionary<string, List<MaaInterface.MaaInterfaceSelectOption>>)saved.ExtraValues[ConfigurationKeys.ControllerOptionItems]!;
        Assert.Equal("new", resources["R1"][0].SelectedCase);
        Assert.Equal("keep-resource", resources["R2"][0].SelectedCase);
        Assert.Equal("keep-controller", controllers["PC"][0].SelectedCase);
    });

    [Fact]
    public Task FailedSharedOptionSaveRestoresCurrentBucketWithoutTouchingOtherBuckets() => Run(() =>
    {
        using var fixture = new TaskEditFixture("""
            {"TaskItems":[{"name":"A","entry":"EntryA"}],
             "ResourceOptionItems":{"R1":[{"name":"mode","selected_case":"old"}],"R2":[{"name":"mode","selected_case":"keep"}]}}
            """);
        var resourceItem = (DragItemViewModel)RuntimeHelpers.GetUninitializedObject(typeof(DragItemViewModel));
        resourceItem.IsResourceOptionItem = true;
        resourceItem.ResourceItem = new MaaInterface.MaaInterfaceResource
        {
            Name = "R1", SelectOptions = [new() { Name = "mode", SelectedCase = "unsaved" }]
        };
        fixture.ViewModel.TaskItemViewModels.Insert(0, resourceItem);
        Directory.CreateDirectory(fixture.Path + TaskConfigurationWriter.BackupSuffix);

        Assert.False(fixture.ViewModel.TrySaveTaskItems());
        Assert.Equal("old", resourceItem.ResourceItem.SelectOptions![0].SelectedCase);
        Assert.True(fixture.Configuration.TryReadTaskState(out var saved, out _));
        var resources = (Dictionary<string, List<MaaInterface.MaaInterfaceSelectOption>>)saved.ExtraValues[ConfigurationKeys.ResourceOptionItems]!;
        Assert.Equal("keep", resources["R2"][0].SelectedCase);
    });

    [Fact]
    public async Task InitialPreparationIsDetachedAndInvalidatedByTaskEdits()
    {
        using var fixture = new TaskEditFixture();
        fixture.Catalogue.Task = [new() { Name = "A", Entry = "EntryA" }];
        var original = File.ReadAllText(fixture.Path);
        var prepared = await TaskLoader.PrepareInitialAsync(fixture.Configuration, fixture.Catalogue);
        Assert.NotNull(prepared);
        Assert.True(prepared.Matches(fixture.Configuration, fixture.Catalogue));
        Assert.False(prepared.Matches(fixture.Configuration, new MaaInterface()));
        Assert.NotSame(fixture.Catalogue.Task[0], Assert.Single(prepared.Templates));
        Assert.NotSame(prepared.Templates[0], Assert.Single(prepared.Result.State.Tasks));
        Assert.Equal(original, File.ReadAllText(fixture.Path));
        fixture.Configuration.SetValue(ConfigurationKeys.TaskItems, new List<MaaInterface.MaaInterfaceTask>());
        Assert.False(prepared.Matches(fixture.Configuration, fixture.Catalogue));
    }

    [Fact]
    public Task PageQueueEditsKeepRowIdentityAndRejectAmbiguousTaskNames() => Run(() =>
    {
        using var context = new OptionControlsTestContext();
        using var fixture = new TaskEditFixture();
        var vm = fixture.ViewModel;
        var original = vm.TaskItemViewModels[0];
        original.IsDefinitionAvailable = true;
        var id = PageTasks.Id(original);
        Assert.True(PageTasks.Check(vm, original, false));
        Assert.Same(original, PageTasks.Find(vm, id));
        Assert.False(original.IsChecked);
        Assert.True(fixture.OpenConfiguration().TryReadTaskState(out var saved, out _));
        Assert.False(Assert.Single(saved.Tasks).Check);
        var second = TaskEditFixture.CreateRow(new() { Name = "A", Entry = "EntryA" });
        using (vm.SuppressTaskStateSaving()) vm.TaskItemViewModels.Add(second);
        Assert.Throws<PageError>(() => PageTasks.Find(vm, "A"));
        var order = JsonSerializer.SerializeToElement(new[] { PageTasks.Id(second), id });
        var rows = PageTasks.ResolveMany(vm, order);
        Assert.Same(second, rows[0]);
        Assert.Same(original, vm.TaskItemViewModels[0]);
        Assert.Throws<PageError>(() => PageTasks.ResolveMany(vm, JsonSerializer.SerializeToElement(new[] { id, id })));
        Assert.True(PageTasks.Reorder(vm, rows));
        Assert.Same(second, vm.TaskItemViewModels[0]);
    });

    [Fact]
    public Task PageBatchValidatesBeforeSavingAndKeepsOriginalOnFailure() => Run(() =>
    {
        using var context = new OptionControlsTestContext();
        using var fixture = new TaskEditFixture();
        var vm = fixture.ViewModel;
        var row = vm.TaskItemViewModels[0];
        fixture.Catalogue.Option!["count"] = new()
        {
            Type = "input", Inputs = [new() { Name = "value", Default = "1", Verify = "^[1-9]$" }]
        };
        row.InterfaceItem!.Option = [new() { Name = "mode", SelectedCase = "B" }, new() { Name = "count" }];
        var original = File.ReadAllText(fixture.Path);
        object Set(int count) => PageOptions.Execute(vm, row, "option.setMany",
            JsonSerializer.SerializeToElement(new { values = new { mode = "A", count } }));
        Assert.Equal("validation_failed", Assert.Throws<PageError>(() => Set(20)).Message);
        Assert.Equal(original, File.ReadAllText(fixture.Path));
        Assert.Equal("B", row.InterfaceItem.Option[0].SelectedCase);
        Assert.True((bool)Set(3));
        Assert.Equal(1, vm.DefinitionRevision);
        Assert.Equal("3", row.InterfaceItem.Option[1].Data!["value"]);
        Assert.True(fixture.OpenConfiguration().TryReadTaskState(out var saved, out _));
        Assert.Equal("3", Assert.Single(saved.Tasks).Option![1].Data!["value"]);
    });

    [Fact]
    public Task PageNestedOptionsFollowFinalCasesAndPersistAtomically() => Run(() =>
    {
        using var context = new OptionControlsTestContext();
        using var fixture = new TaskEditFixture();
        var vm = fixture.ViewModel;
        var row = vm.TaskItemViewModels[0];
        var defs = fixture.Catalogue.Option!;
        defs["mode"].Cases![0].Option = ["group"];
        defs["group"] = new() { Type = "checkbox", Cases = [new() { Name = "on", Option = ["count", "mode"] }] };
        defs["count"] = new() { Type = "input", Inputs = [new() { Name = "n", Default = "1", Verify = "^[1-9]$" }] };
        row.InterfaceItem!.Option = [new() { Name = "mode", SelectedCase = "B" }];
        JsonElement Schema() => JsonSerializer.SerializeToElement(PageOptions.Execute(vm, row, "option.schema", default))[0];
        var schema = Schema();
        Assert.Equal("/mode/group", schema.GetProperty("choices")[0].GetProperty("options")[0].GetString());
        Assert.False(schema.GetProperty("children")[0].GetProperty("active").GetBoolean());
        Assert.Null(row.InterfaceItem.Option[0].SubOptions);
        object Update(int n, string mode) => PageOptions.Execute(vm, row, "option.setMany",
            JsonSerializer.SerializeToElement(new { values = new { count = n, group = new[] { "on" }, mode } }));
        var original = File.ReadAllText(fixture.Path);
        Assert.Equal("inactive_option", Assert.Throws<PageError>(() => Update(3, "B")).Message);
        Assert.Equal("validation_failed", Assert.Throws<PageError>(() => Update(30, "A")).Message);
        Assert.Equal(original, File.ReadAllText(fixture.Path));
        Assert.True((bool)Update(3, "A"));
        Assert.True(Schema().GetProperty("children")[0].GetProperty("children")[0].GetProperty("active").GetBoolean());
        Assert.Equal("/mode/group/count", PageOptions.ActivePath(vm, row, "/mode/group/count"));
        Assert.True(fixture.OpenConfiguration().TryReadTaskState(out var saved, out _));
        Assert.Equal("3", Assert.Single(saved.Tasks).Option![0].SubOptions![0].SubOptions![0].Data!["n"]);
    });

    [Fact]
    public Task PageSchemaCountsExpandedPathsNotCases() => Run(() =>
    {
        using var context = new OptionControlsTestContext();
        using var fixture = new TaskEditFixture();
        var vm = fixture.ViewModel;
        var row = vm.TaskItemViewModels[0];
        var defs = fixture.Catalogue.Option!;
        defs["mode"].Cases = Enumerable.Range(0, 3727).Select(i =>
            new MaaInterface.MaaInterfaceOptionCase { Name = $"case{i}", Option = ["shared"] }).ToList();
        defs["shared"] = new() { Type = "input", Inputs = [new() { Name = "n" }] };
        row.InterfaceItem!.Option = [new() { Name = "mode" }];
        for (int i = 0; i < 708; i++)
        {
            var key = $"other{i}";
            defs[key] = defs["shared"];
            row.InterfaceItem.Option.Add(new() { Name = key });
        }
        JsonElement Schema() => JsonSerializer.SerializeToElement(PageOptions.Execute(vm, row, "option.schema", default));
        var tree = Schema();
        Assert.Equal(709, tree.GetArrayLength());
        Assert.Equal(3727, tree[0].GetProperty("choices").GetArrayLength());
        Assert.Equal(1, tree[0].GetProperty("children").GetArrayLength());
        defs["other0"] = new() { Type = "select", Cases = [new() { Name = "on", Option = ["shared"] }] };
        Assert.Equal("/other0/shared", Schema()[1].GetProperty("children")[0].GetProperty("path").GetString());
    });

    private sealed class TaskEditFixture : IDisposable
    {
        private readonly string _directory = System.IO.Path.Combine(System.IO.Path.GetTempPath(),
            "MFAATaskEditTests-" + Guid.NewGuid().ToString("N"));
        public string Path => System.IO.Path.Combine(_directory, "instance.json");
        public InstanceConfiguration Configuration { get; }
        public TaskQueueViewModel ViewModel { get; }
        public List<string?> Errors { get; } = [];
        public MaaInterface Catalogue { get; }
        public List<DragItemViewModel> Templates { get; } = [];

        public TaskEditFixture(string? content = null)
        {
            Directory.CreateDirectory(_directory);
            File.WriteAllText(Path, content ?? "{\"TaskItems\":[{\"name\":\"A\",\"entry\":\"EntryA\",\"default_check\":true,\"option\":[{\"name\":\"mode\",\"index\":1,\"selected_case\":\"B\"}]}],\"CurrentTasks\":[\"A<|||>EntryA\"]}");
            Configuration = OpenConfiguration();
            ViewModel = (TaskQueueViewModel)RuntimeHelpers.GetUninitializedObject(typeof(TaskQueueViewModel));
            ViewModel.IsTaskConfigurationValid = true;
            var catalogue = Catalogue = new MaaInterface
            {
                Option = new()
                {
                    ["mode"] = new()
                    {
                        Type = "select", Cases = new[] { "A", "B", "old", "new", "keep", "keep-resource", "keep-controller" }
                            .Select(name => new MaaInterface.MaaInterfaceOptionCase { Name = name }).ToList()
                    }
                }
            };
            var contextType = typeof(TaskQueueViewModel).GetNestedType("TaskStateEditingContext", BindingFlags.NonPublic)!;
            var context = Activator.CreateInstance(contextType,
                (Func<InstanceConfiguration>)(() => Configuration),
                (Func<MaaInterface?>)(() => catalogue),
                (Func<bool>)(() => false),
                (Action<DragItemViewModel>)(_ => { }),
                (Action<string?>)(message => Errors.Add(message)),
                (Func<MaaInterface.MaaInterfaceTask, DragItemViewModel>)CreateRow,
                (Action<DragItemViewModel, MaaInterface.MaaInterfaceTask>)UpdateRow,
                (Func<IEnumerable<DragItemViewModel>>)(() => Templates));
            typeof(TaskQueueViewModel).GetField("_taskStateEditingContext", BindingFlags.Instance | BindingFlags.NonPublic)!
                .SetValue(ViewModel, context);
            var item = CreateRow(new MaaInterface.MaaInterfaceTask { Name = "A", Entry = "EntryA", Check = true });
            item.OwnerViewModel = ViewModel;
            using (ViewModel.SuppressTaskStateSaving())
                ViewModel.TaskItemViewModels = new ObservableCollection<DragItemViewModel> { item };
        }

        public static DragItemViewModel CreateRow(MaaInterface.MaaInterfaceTask task)
        {
            var item = (DragItemViewModel)RuntimeHelpers.GetUninitializedObject(typeof(DragItemViewModel));
            UpdateRow(item, task);
            return item;
        }

        public InstanceConfiguration OpenConfiguration() =>
            (InstanceConfiguration)Activator.CreateInstance(typeof(InstanceConfiguration),
                BindingFlags.Instance | BindingFlags.NonPublic, null,
                new object[] { "test", Path, new MFAConfiguration("test", "unused-test-config", new()) }, null)!;

        private static void UpdateRow(DragItemViewModel item, MaaInterface.MaaInterfaceTask task)
        {
            typeof(DragItemViewModel).GetField("_interfaceItem", BindingFlags.Instance | BindingFlags.NonPublic)!
                .SetValue(item, task);
            typeof(DragItemViewModel).GetField("_isInitialized", BindingFlags.Instance | BindingFlags.NonPublic)!
                .SetValue(item, true);
            typeof(DragItemViewModel).GetField("_isCheckedWithNull", BindingFlags.Instance | BindingFlags.NonPublic)!
                .SetValue(item, task.Check);
        }

        public void Dispose()
        {
            var resolved = System.IO.Path.GetFullPath(_directory);
            if (!resolved.StartsWith(System.IO.Path.GetFullPath(System.IO.Path.GetTempPath()), StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Test directory escaped the temporary root.");
            Directory.Delete(resolved, recursive: true);
        }
    }
}
