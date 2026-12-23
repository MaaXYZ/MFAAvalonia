using MFAAvalonia.Extensions.MaaFW;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using System;
using System.Collections.Generic;
using System.Linq;
using Xunit;

namespace MFAAvalonia.OptionDefaults.Tests;

/// <summary>Option selections to pipeline overrides, independent of a running processor.</summary>
public class OptionParameterMergerTests
{
    private const string OptionsJson = """
        {
          "Mode": {"type":"select","default_case":"B","cases":[
            {"name":"A","pipeline_override":{"N":{"mode":"A"}}},
            {"name":"B","pipeline_override":{"N":{"mode":"B"}},"option":["Count"]}]},
          "Enabled": {"type":"switch","cases":[
            {"name":"Yes","pipeline_override":{"N":{"enabled":true}}},
            {"name":"No","pipeline_override":{"N":{"enabled":false}}}]},
          "Flags": {"type":"checkbox","default_case":["x","y"],"cases":[
            {"name":"x","pipeline_override":{"N":{"x":1}}},
            {"name":"y","pipeline_override":{"N":{"y":1}}},
            {"name":"z","pipeline_override":{"N":{"z":1}}}]},
          "Count": {"type":"input","inputs":[
            {"name":"count","default":"3","pipeline_type":"int","verify":"^\\d+$"},
            {"name":"text","default":""}],
            "pipeline_override":{"N":{"count":"{count}","text":"{text}"}}},
          "Keys": {"type":"hotkey","hotkeys":[{"name":"start","default":"Ctrl+F6"}],
            "pipeline_override":{"N":{"key":"{start}"}}},
          "PcOnly": {"type":"switch","controller":["Win32"],"cases":[
            {"name":"Yes","pipeline_override":{"N":{"pc":true}}},
            {"name":"No"}]}
        }
        """;

    private static readonly MaaInterface Interface = new()
    {
        Option = JsonConvert.DeserializeObject<Dictionary<string, MaaInterface.MaaInterfaceOption>>(OptionsJson)
    };

    [Fact]
    public void SelectedCaseMergesItsOverrideAndActiveSubOption()
    {
        var mode = Select("Mode", "B");
        mode.SubOptions = [Fields("Count", ("count", "5"), ("text", "t"))];

        var output = Merge(mode);

        Assert.Equal(2, output.Count);
        Assert.Equal("B", output[0]["N"]!["mode"]!.Value<string>());
        Assert.Equal(5, output[1]["N"]!["count"]!.Value<long>());
        Assert.Equal("t", output[1]["N"]!["text"]!.Value<string>());
    }

    [Fact]
    public void InactiveSubOptionIsIgnored()
    {
        var mode = Select("Mode", "A");
        mode.SubOptions = [Fields("Count", ("count", "5"), ("text", "t"))];

        var output = Merge(mode);

        Assert.Equal("A", Assert.Single(output)["N"]!["mode"]!.Value<string>());
    }

    [Fact]
    public void MissingActiveSubOptionUsesDefaults()
    {
        var output = Merge(Select("Mode", "B"));

        Assert.Equal(2, output.Count);
        Assert.Equal(3, output[1]["N"]!["count"]!.Value<long>());
        Assert.Equal(string.Empty, output[1]["N"]!["text"]!.Value<string>());
    }

    [Fact]
    public void CheckboxMergesSelectedCasesInDefinitionOrder()
    {
        var output = Merge(Cases("Flags", "z", "x"));

        Assert.Equal(["x", "z"], output.Select(item => ((JObject)item["N"]!).Properties().Single().Name));
    }

    [Fact]
    public void ExplicitEmptyCheckboxMergesNothing()
        => Assert.Empty(Merge(Cases("Flags")));

    [Fact]
    public void InvalidSavedSelectionMergesNothing()
        => Assert.Empty(Merge(Select("Mode", "Gone")));

    [Theory]
    [InlineData("Win32", true)]
    [InlineData("Adb", false)]
    public void ControllerRestrictedOptionOnlyAppliesToItsController(string controller, bool applied)
    {
        var token = new MaaToken();

        OptionParameterMerger.Apply(token, Interface, controller, null, [Select("PcOnly", "Yes")]);

        Assert.Equal(applied ? 1 : 0, JArray.Parse(token.ToString()).Count);
    }

    [Fact]
    public void ScopesMergeFromGlobalToTask()
    {
        var token = new MaaToken();

        OptionParameterMerger.MergeScopes(token, Interface, "Adb", null,
            [Select("Enabled", "Yes")], null, [], [Select("Enabled", "No")]);

        Assert.Equal([true, false], JArray.Parse(token.ToString()).Select(item => item["N"]!["enabled"]!.Value<bool>()));
    }

    [Fact]
    public void HotkeyOptionsUseAndroidKeyCodes()
        => Assert.Equal(137, Assert.Single(Merge(Fields("Keys", ("start", "Ctrl+F7"))))["N"]!["key"]!.Value<int>());

    [Theory]
    [InlineData("Win32", false, 65, 17, 16)]
    [InlineData("Adb", false, 29, 113, 59)]
    [InlineData("Linux", false, 30, 29, 42)]
    [InlineData("Linux", true, 65, 17, 16)]
    public void NamedControllerResolvesBothPlaceholderForms(string type, bool vk, int key, int ctrl, int shift)
    {
        var pi = new MaaInterface
        {
            Controller = [new() { Name = "target", Type = type, Linux = new() { UseWin32VkCode = vk } }],
            Option = JsonConvert.DeserializeObject<Dictionary<string, MaaInterface.MaaInterfaceOption>>(
                OptionsJson.Replace("\"{start}\"", "[\"{start}.primary\",\"{start.modifier1}\",\"{start}.modifier2\"]"))
        };
        var token = new MaaToken();
        OptionParameterMerger.Apply(token, pi, "target", null, [Fields("Keys", ("start", "Ctrl+Shift+A"))]);
        Assert.Equal([key, ctrl, shift], JArray.Parse(token.ToString())[0]["N"]!["key"]!.Values<int>());
        Assert.Throws<System.IO.InvalidDataException>(() => OptionParameterMerger.Apply(new MaaToken(), pi,
            "target", null, [Fields("Keys", ("start", "A"))]));
    }

    [Fact]
    public void PreTaskJsonCombinesSavedValuesWithDefaults()
    {
        var output = PreTask(["Mode", "Flags", "Count", "Enabled", "Keys"],
            Select("Mode", "A"), Fields("Count", ("count", "5")));

        Assert.Equal("A", output["Mode"]!.Value<string>());
        Assert.Equal(["x", "y"], output["Flags"]!.Values<string>());
        Assert.Equal("5", output["Count"]!["count"]!.Value<string>());
        Assert.Equal(string.Empty, output["Count"]!["text"]!.Value<string>());
        Assert.Equal("Yes", output["Enabled"]!.Value<string>());
        Assert.Equal("Ctrl+F6", output["Keys"]!["start"]!.Value<string>());
    }

    [Fact]
    public void PreTaskJsonSkipsOptionsForOtherControllers()
        => Assert.Null(PreTask(["PcOnly"])["PcOnly"]);

    [Fact]
    public void PreTaskJsonRejectsInvalidSavedSelection()
        => Assert.Throws<InvalidOperationException>(() => PreTask(["Mode"], Select("Mode", "Gone")));

    // Values without a saved selection follow the current default (baseline merged nothing, kept the
    // placeholder, let null override the default and validated a missing field as empty).

    [Fact]
    public void CheckboxWithoutSavedValueUsesDefaultCases()
    {
        var output = Merge(new MaaInterface.MaaInterfaceSelectOption { Name = "Flags" });

        Assert.Equal(["x", "y"], output.Select(item => ((JObject)item["N"]!).Properties().Single().Name));
    }

    [Fact]
    public void SelectWithoutSavedValueUsesDefaultCase()
        => Assert.Equal("B", Merge(new MaaInterface.MaaInterfaceSelectOption { Name = "Mode" })[0]["N"]!["mode"]!.Value<string>());

    [Fact]
    public void InputWithoutSavedValueUsesDefaults()
    {
        var output = Merge(new MaaInterface.MaaInterfaceSelectOption { Name = "Count" });

        Assert.Equal(3, Assert.Single(output)["N"]!["count"]!.Value<long>());
        Assert.Equal(string.Empty, output[0]["N"]!["text"]!.Value<string>());
    }

    [Fact]
    public void MissingFieldWithEmptyDefaultBecomesEmptyString()
    {
        var output = Merge(Fields("Count", ("count", "5")));

        Assert.Equal(string.Empty, Assert.Single(output)["N"]!["text"]!.Value<string>());
    }

    [Fact]
    public void ExplicitNullFieldMarkerStillProducesJsonNull()
    {
        var output = Merge(Fields("Count", ("count", "5"), ("text", MaaInterface.MaaInterfaceOption.ExplicitNullMarker)));

        Assert.Equal(JTokenType.Null, Assert.Single(output)["N"]!["text"]!.Type);
    }

    [Fact]
    public void PreTaskNullFieldUsesDefault()
    {
        var output = PreTask(["Count"], Fields("Count", ("count", null)));

        Assert.Equal("3", output["Count"]!["count"]!.Value<string>());
    }

    [Theory]
    [InlineData(null, true)]
    [InlineData("7", true)]
    [InlineData("", false)]
    [InlineData("x", false)]
    public void InputValidationChecksTheDefaultForMissingFields(string? saved, bool valid)
    {
        var data = saved == null ? new Dictionary<string, string?>() : new Dictionary<string, string?> { ["count"] = saved };

        Assert.Equal(valid, Interface.Option!["Count"].ValidateAllInputs(data).IsValid);
    }

    [Fact]
    public void MergingDoesNotChangeSavedSelections()
    {
        var options = new[]
        {
            new MaaInterface.MaaInterfaceSelectOption { Name = "Mode" },
            new MaaInterface.MaaInterfaceSelectOption { Name = "Mode", Index = 0 },
            new MaaInterface.MaaInterfaceSelectOption { Name = "Count" },
            Fields("Count", ("count", null)),
            new MaaInterface.MaaInterfaceSelectOption { Name = "Flags" },
            new MaaInterface.MaaInterfaceSelectOption { Name = "Enabled" }
        };
        var before = options.Select(JsonConvert.SerializeObject).ToList();

        foreach (var option in options)
        {
            Merge(option);
            PreTask([option.Name!], option);
        }

        Assert.Equal(before, options.Select(JsonConvert.SerializeObject).ToList());
    }

    private static JArray Merge(params MaaInterface.MaaInterfaceSelectOption[] options)
    {
        var token = new MaaToken();
        OptionParameterMerger.Apply(token, Interface, "Adb", null, options.ToList());
        return JArray.Parse(token.ToString());
    }

    private static JObject PreTask(string[] names, params MaaInterface.MaaInterfaceSelectOption[] saved)
        => JObject.Parse(OptionParameterMerger.BuildPreTaskOptionJson(Interface,
            saved.ToDictionary(option => option.Name!), names, "Adb", null));

    private static MaaInterface.MaaInterfaceSelectOption Select(string name, string selectedCase)
        => new() { Name = name, SelectedCase = selectedCase };

    private static MaaInterface.MaaInterfaceSelectOption Cases(string name, params string[] cases)
        => new() { Name = name, SelectedCases = cases.ToList() };

    private static MaaInterface.MaaInterfaceSelectOption Fields(string name, params (string Name, string? Value)[] values)
        => new() { Name = name, Data = values.ToDictionary(item => item.Name, item => item.Value) };
}
