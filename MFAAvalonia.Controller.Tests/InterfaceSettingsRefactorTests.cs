using MFAAvalonia.Configuration;
using MFAAvalonia.Extensions;
using MFAAvalonia.Extensions.MaaFW;
using MFAAvalonia.Helper;
using MFAAvalonia.Helper.ValueType;
using MFAAvalonia.ViewModels.Pages;
using MFAAvalonia.ViewModels.UsersControls.Settings;
using Newtonsoft.Json.Linq;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using Xunit;

namespace MFAAvalonia.Controller.Tests;

// These tests touch process-wide MaaProcessor state and load native modules.
[CollectionDefinition("Processor settings", DisableParallelization = true)]
public sealed class ProcessorSettingsCollection { }

[Collection("Processor settings")]
public class InterfaceSettingsRefactorTests
{
    private static MaaInterface CreateTestInterface()
    {
        return new MaaInterface
        {
            GlobalOption = ["shared_global", "ungrouped_global"],
            Setting =
            [
                new MaaInterface.MaaInterfaceSetting
                {
                    Name = "general",
                    Label = "General Settings",
                    Description = "Common options",
                    DefaultExpand = false,
                    Option = ["shared_global", "setting_only"]
                }
            ],
            Option = new Dictionary<string, MaaInterface.MaaInterfaceOption>
            {
                ["shared_global"] = new()
                {
                    DefaultCases = ["A"],
                    Cases =
                    [
                        new() { Name = "A", PipelineOverride = new Dictionary<string, JToken> { ["Node"] = JObject.Parse("{\"v\":\"A\"}") } },
                        new() { Name = "B", PipelineOverride = new Dictionary<string, JToken> { ["Node"] = JObject.Parse("{\"v\":\"B\"}") } }
                    ]
                },
                ["ungrouped_global"] = new()
                {
                    DefaultCases = ["X"],
                    Cases =
                    [
                        new() { Name = "X" },
                        new() { Name = "Y" }
                    ]
                },
                ["setting_only"] = new()
                {
                    DefaultCases = ["S1"],
                    Cases =
                    [
                        new() { Name = "S1", PipelineOverride = new Dictionary<string, JToken> { ["SettingNode"] = JObject.Parse("{\"s\":\"S1\"}") } },
                        new() { Name = "S2", PipelineOverride = new Dictionary<string, JToken> { ["SettingNode"] = JObject.Parse("{\"s\":\"S2\"}") } }
                    ]
                },
                ["res_opt"] = new()
                {
                    DefaultCases = ["R1"],
                    Cases = [new() { Name = "R1" }]
                },
                ["ctrl_opt"] = new()
                {
                    DefaultCases = ["C1"],
                    Cases = [new() { Name = "C1" }]
                }
            },
            Resource =
            [
                new MaaInterface.MaaInterfaceResource
                {
                    Name = "ResMain",
                    Path = ["."],
                    Option = ["res_opt"]
                }
            ],
            Controller =
            [
                new MaaInterface.MaaResourceController
                {
                    Name = "CtrlAdb",
                    Type = "adb",
                    Option = ["ctrl_opt"]
                }
            ],
            Task =
            [
                new MaaInterface.MaaInterfaceTask
                {
                    Name = "DailyTask",
                    Entry = "DailyEntry",
                    Check = true
                }
            ]
        };
    }

    [Fact]
    public void BuildSectionsDeduplicatesGlobalOptionsAndRespectsDefaultExpand()
    {
        var maaInterface = CreateTestInterface();
        var vm = (TaskQueueViewModel)RuntimeHelpers.GetUninitializedObject(typeof(TaskQueueViewModel));
        typeof(TaskQueueViewModel).GetField("_currentResource", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(vm, "ResMain");

        var sharedGlobal = new MaaInterface.MaaInterfaceSelectOption { Name = "shared_global", SelectedCase = "A" };
        var ungroupedGlobal = new MaaInterface.MaaInterfaceSelectOption { Name = "ungrouped_global" };
        var settingOnly = new MaaInterface.MaaInterfaceSelectOption { Name = "setting_only", SelectedCase = "S2" };

        vm.GlobalSelectOptions = [sharedGlobal, ungroupedGlobal];
        vm.SettingSectionOptions = new Dictionary<string, List<MaaInterface.MaaInterfaceSelectOption>>(StringComparer.Ordinal)
        {
            ["general"] = [settingOnly]
        };

        var sections = InterfaceSettingsUserControlModel.BuildSections(vm, maaInterface);

        Assert.Equal(2, sections.Count);

        // First section: declared PI v2.8.0 setting
        var general = sections[0];
        Assert.Equal("general", general.Key);
        Assert.Equal("General Settings", general.Title);
        Assert.Equal("Common options", general.Description);
        Assert.False(general.DefaultExpand);
        Assert.Equal(2, general.Options.Count);
        // Single source of truth: exact same object reference as GlobalSelectOptions
        Assert.Same(sharedGlobal, general.Options[0]);
        Assert.Same(settingOnly, general.Options[1]);

        // Cross-section deduplication: a second setting referencing the same setting_only option must not duplicate it
        maaInterface.Setting!.Add(new MaaInterface.MaaInterfaceSetting
        {
            Name = "duplicate_section",
            Label = "Duplicate",
            Option = ["setting_only"]
        });
        vm.SettingSectionOptions["duplicate_section"] = [new MaaInterface.MaaInterfaceSelectOption { Name = "setting_only", SelectedCase = "S1" }];
        var sectionsWithDup = InterfaceSettingsUserControlModel.BuildSections(vm, maaInterface);
        Assert.DoesNotContain(sectionsWithDup, s => s.Key == "duplicate_section");

        // Second section: fallback ungrouped global_option only (shared_global is NOT duplicated)
        var fallback = sections[1];
        Assert.Equal("__GlobalOption__", fallback.Key);
        Assert.True(fallback.DefaultExpand);
        Assert.Single(fallback.Options);
        Assert.Same(ungroupedGlobal, fallback.Options[0]);

        // Editing through the setting section mutates the same object merged by OptionParameterMerger
        general.Options[0].SelectedCase = "B";
        Assert.Equal("B", sharedGlobal.SelectedCase);
        var merged = new Dictionary<string, JToken>().ToMaaToken();
        OptionParameterMerger.MergeScopes(merged, maaInterface, null, "ResMain", vm.GlobalSelectOptions, null, null, null);
        var mergedJson = JArray.Parse(merged.ToString());
        Assert.Equal("B", mergedJson.First(t => t["Node"] != null)["Node"]?["v"]?.Value<string>());
    }

    [Fact]
    public void BuildSectionsReturnsEmptyWhenNoSettingOrGlobalOptionsExist()
    {
        var maaInterface = new MaaInterface
        {
            Option = new Dictionary<string, MaaInterface.MaaInterfaceOption>(),
            Task = [new MaaInterface.MaaInterfaceTask { Name = "T1", Entry = "E1" }]
        };
        var vm = (TaskQueueViewModel)RuntimeHelpers.GetUninitializedObject(typeof(TaskQueueViewModel));
        vm.GlobalSelectOptions = [];
        vm.SettingSectionOptions = new Dictionary<string, List<MaaInterface.MaaInterfaceSelectOption>>(StringComparer.Ordinal);

        var sections = InterfaceSettingsUserControlModel.BuildSections(vm, maaInterface);
        Assert.Empty(sections);
    }

    [Fact]
    public void BuildPreTaskOptionJsonRespectsScopePrecedenceAndIncludesSettingOnly()
    {
        var maaInterface = CreateTestInterface();
        var processor = (MaaProcessor)RuntimeHelpers.GetUninitializedObject(typeof(MaaProcessor));
        var vm = (TaskQueueViewModel)RuntimeHelpers.GetUninitializedObject(typeof(TaskQueueViewModel));
        vm.GlobalSelectOptions = [new MaaInterface.MaaInterfaceSelectOption { Name = "shared_global", SelectedCase = "A" }];
        vm.SettingSectionOptions = new Dictionary<string, List<MaaInterface.MaaInterfaceSelectOption>>(StringComparer.Ordinal)
        {
            // Old configurations can contain a second, stale value for the same global option.
            ["general"] =
            [
                new MaaInterface.MaaInterfaceSelectOption { Name = "shared_global", SelectedCase = "B" },
                new MaaInterface.MaaInterfaceSelectOption { Name = "setting_only", SelectedCase = "S2" }
            ]
        };
        // Resource option overrides global_option for the same option name "shared_global"
        var resourceOverrideRow = new DragItemViewModel(new MaaInterface.MaaInterfaceResource
        {
            Name = "ResMain",
            SelectOptions = [new MaaInterface.MaaInterfaceSelectOption { Name = "shared_global", SelectedCase = "B" }]
        });
        vm.TaskItemViewModels = new ObservableCollection<DragItemViewModel> { resourceOverrideRow };

        var instanceId = $"test_pretask_{Guid.NewGuid():N}";
        typeof(MaaProcessor).GetField("<InstanceId>k__BackingField", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(processor, instanceId);
        var viewModelsField = typeof(MaaProcessorManager).GetField("_viewModels", BindingFlags.Instance | BindingFlags.NonPublic)!;
        var viewModelsDict = (System.Collections.IDictionary)viewModelsField.GetValue(MaaProcessorManager.Instance)!;
        viewModelsDict[instanceId] = vm;

        var interfaceField = typeof(MaaProcessor).GetField("<Interface>k__BackingField", BindingFlags.Static | BindingFlags.NonPublic)!;
        var previousInterface = MaaProcessor.Interface;
        try
        {
            interfaceField.SetValue(null, maaInterface);
            var method = typeof(MaaProcessor).GetMethod("BuildPreTaskOptionJson", BindingFlags.Instance | BindingFlags.NonPublic)!;
            var json = (string)method.Invoke(processor, [new[] { "shared_global", "setting_only" }, "CtrlAdb", "ResMain"])!;
            var obj = JObject.Parse(json);
            Assert.Equal("B", obj["shared_global"]?.Value<string>());
            Assert.Equal("S2", obj["setting_only"]?.Value<string>());

            // Verify GetEffectiveGlobalSelectOptions merges setting-only options into pipeline overrides
            var effectiveMethod = typeof(MaaProcessor).GetMethod("GetEffectiveGlobalSelectOptions", BindingFlags.Instance | BindingFlags.NonPublic)!;
            var effectiveGlobals = (List<MaaInterface.MaaInterfaceSelectOption>?)effectiveMethod.Invoke(processor, null);
            Assert.Same(vm.GlobalSelectOptions[0], Assert.Single(effectiveGlobals!, o => o.Name == "shared_global"));
            var merged = new Dictionary<string, JToken>().ToMaaToken();
            OptionParameterMerger.MergeScopes(merged, maaInterface, "CtrlAdb", "ResMain", effectiveGlobals, null, null, null);
            var mergedJson = JArray.Parse(merged.ToString());
            Assert.Equal("S2", mergedJson.First(t => t["SettingNode"] != null)["SettingNode"]?["s"]?.Value<string>());
        }
        finally
        {
            viewModelsDict.Remove(instanceId);
            interfaceField.SetValue(null, previousInterface);
        }
    }

    [Fact]
    public async Task StartInternalReleasesTaskRunActiveWhenInitializeDataThrows()
    {
        var processor = (MaaProcessor)RuntimeHelpers.GetUninitializedObject(typeof(MaaProcessor));
        // An unregistered ID keeps this partial processor independent of the default UI instance.
        typeof(MaaProcessor).GetField("<InstanceId>k__BackingField", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(processor, "unregistered-task-start-test");
        var gate = new TaskRunGate();
        Assert.True(gate.TryBegin(out var runId));
        typeof(MaaProcessor).GetField("_taskRunGate", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(processor, gate);

        // The partially initialized processor fails before the task chain takes ownership.
        var interfaceField = typeof(MaaProcessor).GetField("<Interface>k__BackingField", BindingFlags.Static | BindingFlags.NonPublic)!;
        var previousInterface = MaaProcessor.Interface;
        try
        {
            interfaceField.SetValue(null, CreateTestInterface());
            var startInternal = typeof(MaaProcessor).GetMethod("StartInternal", BindingFlags.Instance | BindingFlags.NonPublic)!;
            var task = (Task)startInternal.Invoke(processor, [runId, null, false, false, false, false, false])!;
            await task;
        }
        finally
        {
            interfaceField.SetValue(null, previousInterface);
        }

        var statusField = typeof(MaaProcessor).GetField("Status", BindingFlags.Instance | BindingFlags.NonPublic)!;
        Assert.Equal(MFATask.MFATaskStatus.FAILED, (MFATask.MFATaskStatus)statusField.GetValue(processor)!);
        Assert.False(processor.IsTaskRunActive);
    }

    [Fact]
    public void CaptureAndRestorePreserveGlobalAndSettingSectionOptions()
    {
        var maaInterface = CreateTestInterface();
        var vm = (TaskQueueViewModel)RuntimeHelpers.GetUninitializedObject(typeof(TaskQueueViewModel));
        vm.TaskItemViewModels = new ObservableCollection<DragItemViewModel>
        {
            new(maaInterface.Task![0].Clone()) { OwnerViewModel = vm }
        };
        vm.GlobalSelectOptions =
        [
            new MaaInterface.MaaInterfaceSelectOption { Name = "shared_global", SelectedCase = "B" },
            new MaaInterface.MaaInterfaceSelectOption { Name = "ungrouped_global" }
        ];
        vm.SettingSectionOptions = new Dictionary<string, List<MaaInterface.MaaInterfaceSelectOption>>(StringComparer.Ordinal)
        {
            ["general"] = [new MaaInterface.MaaInterfaceSelectOption { Name = "setting_only", SelectedCase = "S2" }]
        };

        var captureMethod = typeof(TaskQueueViewModel).GetMethod("CaptureOptionState", BindingFlags.Instance | BindingFlags.NonPublic)!;
        var state = new TaskQueueState { Tasks = [maaInterface.Task![0].Clone()] };
        captureMethod.Invoke(vm, [state, vm.TaskItemViewModels]);

        var savedGlobals = Assert.IsType<List<MaaInterface.MaaInterfaceSelectOption>>(state.ExtraValues[ConfigurationKeys.GlobalOptionItems]);
        Assert.Equal("B", savedGlobals.Single(o => o.Name == "shared_global").SelectedCase);

        var savedResources = Assert.IsType<Dictionary<string, List<MaaInterface.MaaInterfaceSelectOption>>>(state.ExtraValues[ConfigurationKeys.ResourceOptionItems]);
        Assert.True(savedResources.ContainsKey("__Setting__general"));
        Assert.Equal("S2", savedResources["__Setting__general"].Single(o => o.Name == "setting_only").SelectedCase);

        // Mutate in-memory values and verify RestoreGlobalAndSettingOptionState restores them
        vm.GlobalSelectOptions[0].SelectedCase = "A";
        vm.SettingSectionOptions["general"][0].SelectedCase = "S1";

        var restoreMethod = typeof(TaskQueueViewModel).GetMethod("RestoreGlobalAndSettingOptionState", BindingFlags.Instance | BindingFlags.NonPublic)!;
        restoreMethod.Invoke(vm, [state, maaInterface]);

        Assert.Equal("B", vm.GlobalSelectOptions.Single(o => o.Name == "shared_global").SelectedCase);
        Assert.Equal("S2", vm.SettingSectionOptions["general"].Single(o => o.Name == "setting_only").SelectedCase);
    }
}
