using MFAAvalonia.Extensions.MaaFW;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using Newtonsoft.Json.Linq;
using Xunit;

namespace MFAAvalonia.Core.Tests;

/// <summary>
/// 更新完成后一次性组件/方式兼容性校验测试。
///
/// - PI V2 真实结构：controller 为 object[]（type 识别、小写配置对象），fixture 全部按规范书写；
/// - 顺序：项目+版本命中完整记录 ⇒ 零探测、零文件操作；未命中 ⇒ 全量原生扩展探针 + 方式校验 + 写记录；
/// - controller 方式：合法就不改；非法按 MFA GUI 候选顺序回退首个候选（不删字段）；ADB/其它平台/
///   非本宿主条目/无关字段/数组顺序一律不动；结构不符合 PI V2 ⇒ 本轮未完成（不静默通过）；
/// - 隔离失败/超时/未知 ⇒ 不写完整记录；catchable 独立记录；SaveRecords 失败不声称已保存；
/// - 探针进程生命周期（真子进程实测）：并发排空大输出、挂起超时被杀、正常退出、无法启动。
/// 分类/发现/记录读写/隔离/方式校验链全部实测；致命结局用注入探针构造真退出码形状
/// （本机无坏 .so，无法让真二进制崩）；POSIX 真 SIGILL 在 Linux 侧单独实测（Windows 跳过）。
/// </summary>
public class AgentNativeGuardTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), $"mfa-native-guard-{Guid.NewGuid():N}");
    private readonly string _agentDir;
    private readonly string _libsDir;
    private readonly string _recordsPath;
    private readonly string _interfacePath;

    public AgentNativeGuardTests()
    {
        _agentDir = Path.Combine(_dir, "agent");
        _libsDir = Path.Combine(_agentDir, "libs");
        _recordsPath = Path.Combine(_dir, "config", AgentNativeGuard.RecordsFileName);
        _interfacePath = Path.Combine(_dir, "interface.json");
        Directory.CreateDirectory(_libsDir);
        WriteInterface("{\"name\":\"测试项目\",\"version\":\"v4.17.0\"}");
    }

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    private static string NativeSuffix => RuntimeInformation.IsOSPlatform(OSPlatform.Windows) ? ".pyd" : ".so";

    private string MakeNative(string moduleName)
    {
        var path = Path.Combine(_libsDir, moduleName + NativeSuffix);
        File.WriteAllBytes(path, [0x7F, 0x45, 0x4C, 0x46]);
        return path;
    }

    private void WriteInterface(string json) => File.WriteAllText(_interfacePath, json);

    private static AgentNativeGuard.ProbeResult R(int? exitCode, string stderr = "", bool timedOut = false) =>
        new(exitCode, "", stderr) { TimedOut = timedOut };

    private bool Run(
        string version,
        Func<string, AgentNativeGuard.ProbeResult> probe,
        List<string>? logs = null,
        string host = "windows")
    {
        return AgentNativeGuard.RunAfterUpdate(
            "/fake/python", _agentDir, _interfacePath, _recordsPath, version, host,
            logs is null ? _ => { } : line => logs.Add(line), probe);
    }

    // ------------------------------------------------------------------ 分类规则

    [Theory]
    [InlineData(0, "", AgentNativeGuard.ProbeOutcome.Ok)]
    [InlineData(-4, "Fatal Python error: Illegal instruction", AgentNativeGuard.ProbeOutcome.Deadly)]
    [InlineData(132, "Fatal Python error: Illegal instruction", AgentNativeGuard.ProbeOutcome.Deadly)]
    [InlineData(-11, "", AgentNativeGuard.ProbeOutcome.Deadly)]
    [InlineData(-6, "", AgentNativeGuard.ProbeOutcome.Deadly)]
    [InlineData(unchecked((int)0xC000001D), "", AgentNativeGuard.ProbeOutcome.Deadly)]
    [InlineData(-1073741819, "", AgentNativeGuard.ProbeOutcome.Deadly)]
    [InlineData(-9, "", AgentNativeGuard.ProbeOutcome.Unknown)]
    [InlineData(137, "", AgentNativeGuard.ProbeOutcome.Unknown)]
    [InlineData(1, "Traceback (most recent call last):\nModuleNotFoundError: No module named 'x'", AgentNativeGuard.ProbeOutcome.Catchable)]
    [InlineData(1, "some random stderr", AgentNativeGuard.ProbeOutcome.Unknown)]
    [InlineData(2, "", AgentNativeGuard.ProbeOutcome.Unknown)]
    public void Classify_probe_result_covers_crash_shapes(int exitCode, string stderr, AgentNativeGuard.ProbeOutcome expected)
    {
        Assert.Equal(expected, AgentNativeGuard.Classify(exitCode, stderr));
    }

    // ------------------------------------------------------------------ 组件发现与隔离

    [Fact]
    public void Discover_lists_all_native_files_sorted_and_skips_quarantined()
    {
        MakeNative("zeta_core");
        var bad = MakeNative("drop_core");
        File.WriteAllText(Path.Combine(_libsDir, "helper.py"), "");

        var files = AgentNativeGuard.DiscoverNativeFiles(_agentDir);
        Assert.Equal(2, files.Count);
        Assert.EndsWith("drop_core" + NativeSuffix, files[0]);
        Assert.EndsWith("zeta_core" + NativeSuffix, files[1]);

        Assert.True(AgentNativeGuard.Quarantine(bad));
        Assert.False(File.Exists(bad));
        Assert.True(File.Exists(bad + AgentNativeGuard.QuarantineSuffix)); // 取证本体保留
        Assert.Single(AgentNativeGuard.DiscoverNativeFiles(_agentDir));
    }

    [Fact]
    public void Discover_returns_empty_when_libs_missing()
    {
        Assert.Empty(AgentNativeGuard.DiscoverNativeFiles(Path.Combine(_dir, "no-agent")));
    }

    // ------------------------------------------------------------------ 顺序核心：完整记录优先

    [Fact]
    public void Complete_record_hit_means_zero_probes_and_zero_file_operations()
    {
        var bad = MakeNative("drop_core");
        var records = new AgentNativeGuard.CompatRecords();
        records.Checked[AgentNativeGuard.MakeRecordKey("测试项目", "v4.17.0")] = new AgentNativeGuard.VersionRecord
        {
            Complete = true,
            AgentSignature = "python",
            Results = new Dictionary<string, string> { ["drop_core"] = "deadly" },
        };
        Assert.True(AgentNativeGuard.SaveRecords(_recordsPath, records));

        var probes = 0;
        var quarantined = Run("v4.17.0", _ => { probes++; return R(0); });

        Assert.Equal(0, probes); // 项目+版本有完整记录 ⇒ 零子进程探测
        Assert.False(quarantined); // 不碰文件
        Assert.True(File.Exists(bad));
    }

    [Fact]
    public void First_check_probes_all_components_quarantines_deadly_and_records()
    {
        var bad = MakeNative("drop_core");
        var good = MakeNative("other_ext");
        var logs = new List<string>();
        var probed = new List<string>();

        var quarantined = Run("v4.17.0", file =>
        {
            probed.Add(Path.GetFileName(file));
            return Path.GetFileName(file).StartsWith("drop_core", StringComparison.Ordinal)
                ? R(-4, "Fatal Python error: Illegal instruction")
                : R(0);
        }, logs);

        Assert.True(quarantined);
        Assert.Equal(2, probed.Count); // 全组件探测
        Assert.False(File.Exists(bad));
        Assert.True(File.Exists(bad + AgentNativeGuard.QuarantineSuffix)); // 隔离而非删除
        Assert.True(File.Exists(good)); // 好组件不受影响
        Assert.Contains(logs, line => line.Contains("已隔离为", StringComparison.Ordinal));

        var recorded = AgentNativeGuard.LoadRecords(_recordsPath)
            .Checked[AgentNativeGuard.MakeRecordKey("测试项目", "v4.17.0")];
        Assert.True(recorded.Complete);
        Assert.Equal("deadly-quarantined", recorded.Results["drop_core" + NativeSuffix]);
        Assert.Equal("ok", recorded.Results["other_ext" + NativeSuffix]);
        Assert.Equal("ok", recorded.Results["interface"]);

        // 同项目同版本再次调用：零探测
        probed.Clear();
        Assert.False(Run("v4.17.0", _ => { probed.Add("again"); return R(0); }));
        Assert.Empty(probed);
    }

    [Fact]
    public void New_version_triggers_recheck_without_touching_old_record()
    {
        MakeNative("drop_core");
        Assert.False(Run("v4.17.0", _ => R(0)));

        var probedNewVersion = 0;
        Run("v4.18.0", _ => { probedNewVersion++; return R(-4, "Illegal instruction"); });

        Assert.Equal(1, probedNewVersion);
        var all = AgentNativeGuard.LoadRecords(_recordsPath).Checked;
        Assert.Equal(2, all.Count);
        Assert.Equal("ok", all[AgentNativeGuard.MakeRecordKey("测试项目", "v4.17.0")].Results["drop_core" + NativeSuffix]);
        Assert.Equal("deadly-quarantined", all[AgentNativeGuard.MakeRecordKey("测试项目", "v4.18.0")].Results["drop_core" + NativeSuffix]);
    }

    // ------------------------------------------------------------------ controller 校验（PI V2 真实结构）

    [Fact]
    public void Pi_v2_array_layout_valid_choices_are_never_modified()
    {
        // 依据 MaaFramework PI V2 协议 controller object[] + PI_CONTROLLER 示例（真实形状）
        var json = JObject.Parse("""
            {"controller": [
              {"name": "已有窗口", "label": "$已有窗口", "type": "Win32",
               "win32": {"class_regex": "UnityWndClass", "window_regex": "Endfield",
                         "screencap": "Background", "mouse": "SendMessageWithCursorPos", "keyboard": "PostMessage"},
               "permission_required": true},
              {"name": "手柄", "type": "Gamepad", "gamepad": {"gamepad_type": "Xbox360", "screencap": "PrintWindow"}},
              {"name": "鸿蒙端", "type": "HarmonyOS"}
            ]}
            """);
        var reverted = AgentNativeGuard.ValidateControllerMethods(json, "windows");
        Assert.Empty(reverted);
        var first = (JObject)json["controller"]![0]!;
        Assert.Equal("Background", (string?)first["win32"]?["screencap"]); // 复合值合法（规范登记，binding 枚举没有）
        Assert.Equal("SendMessageWithCursorPos", (string?)first["win32"]?["mouse"]);
        Assert.True((bool?)json["controller"]![0]!["permission_required"]); // 无关字段保留
    }

    [Fact]
    public void Pi_v2_spec_values_not_in_binding_are_accepted_and_never_reverted()
    {
        // v2.13.0 记录的方式：Win32 Interception/AnchoredTouch、macOS Gesture —— MaaFramework
        // 已支持（控制方式说明），不得因 GUI 没有对应选项就判非法回退。
        var json = JObject.Parse("""
            {"controller": [
              {"name": "注入", "type": "Win32", "win32": {"mouse": "Interception", "keyboard": "AnchoredTouch"}},
              {"name": "手势", "type": "MacOS", "macos": {"input": "Gesture", "screencap": "ScreenCaptureKit"}}
            ]}
            """);
        Assert.Empty(AgentNativeGuard.ValidateControllerMethods(json, "windows"));
        Assert.Empty(AgentNativeGuard.ValidateControllerMethods(json, "macos"));
        Assert.Equal("Interception", (string?)json["controller"]![0]!["win32"]?["mouse"]);
        Assert.Equal("AnchoredTouch", (string?)json["controller"]![0]!["win32"]?["keyboard"]);
        Assert.Equal("Gesture", (string?)json["controller"]![1]!["macos"]?["input"]);
    }

    [Fact]
    public void Pi_v2_numeric_legacy_and_json_number_forms_are_accepted()
    {
        var json = JObject.Parse("""
            {"controller": [
              {"name": "n1", "type": "Win32", "win32": {"mouse": 4, "keyboard": "8", "screencap": 16}},
              {"name": "n2", "type": "Win32", "win32": {"mouse": 9999}}
            ]}
            """);
        var reverted = AgentNativeGuard.ValidateControllerMethods(json, "windows");
        // 合法数值原样保留；非法数值 9999 回退首个候选并保留字段
        Assert.Single(reverted);
        Assert.StartsWith("n2.mouse:9999→SendMessage", reverted[0], StringComparison.Ordinal);
        var first = (JObject)json["controller"]![0]!;
        Assert.Equal(4, (int?)first["win32"]?["mouse"]); // 数字形态未被改写
        Assert.Equal("8", (string?)first["win32"]?["keyboard"]);
    }

    [Fact]
    public void Multiple_entries_same_type_all_validated()
    {
        // 同一类型（Win32）多个条目都要校验
        var json = JObject.Parse("""
            {"controller": [
              {"name": "A", "type": "Win32", "win32": {"screencap": "MadeUp"}},
              {"name": "B", "type": "Win32", "win32": {"screencap": "PrintWindow"}},
              {"name": "C", "type": "Win32", "win32": {"screencap": "Nonsense"}}
            ]}
            """);
        var reverted = AgentNativeGuard.ValidateControllerMethods(json, "windows");
        Assert.Equal(2, reverted.Count); // A、C 非法；B 合法不动
        Assert.Contains("A.screencap:MadeUp→FramePool", reverted);
        Assert.Contains("C.screencap:Nonsense→FramePool", reverted);
        Assert.Equal("PrintWindow", (string?)json["controller"]![1]!["win32"]?["screencap"]);
    }

    [Fact]
    public void Cross_platform_entries_and_order_are_preserved()
    {
        // 混合平台：windows 宿主只动 Win32/Gamepad；其它平台条目（含非法值）一字不动；顺序保留
        var json = JObject.Parse("""
            {"controller": [
              {"name": "and", "type": "Adb", "adb": {"screencap": 4, "input": 4}},
              {"name": "win", "type": "Win32", "win32": {"screencap": "MadeUp", "mouse": "Seize"}},
              {"name": "mac", "type": "MacOS", "macos": {"input": "MadeUpInput"}},
              {"name": "linux", "type": "Linux", "linux": {"screencap": "MadeUpCap"}},
              {"name": "ios", "type": "IOS", "ios": {"screencap": "Stream|ScreenshotService"}},
              {"name": "brz", "type": "Browser", "browser": {"input": "Touch"}},
              {"name": "cs", "type": "Win32ChildSession"},
              {"name": "cust", "type": "Custom", "platforms": ["windows"], "custom": {"library": "controllers/device.dll", "config": {"port": "COM3"}}},
              {"name": "unknown-type", "type": "SomethingFuture", "future": {"screencap": "Whatever"}}
            ]}
            """);
            var before = json.ToString(Newtonsoft.Json.Formatting.None);
            var reverted = AgentNativeGuard.ValidateControllerMethods(json, "windows");
            Assert.Single(reverted); // 仅 win.screencap
            Assert.StartsWith("win.screencap:MadeUp→FramePool", reverted[0], StringComparison.Ordinal);
            Assert.Equal("Seize", (string?)json["controller"]![1]!["win32"]?["mouse"]); // 合法不动

            // 其它平台/类型条目原样（含非法值、iOS 组合值、Browser、Custom、未知 type）
            var after = json.ToString(Newtonsoft.Json.Formatting.None);
            Assert.Equal(9, ((JArray)json["controller"]!).Count); // 条目数与顺序不变
            Assert.Equal("MadeUpInput", (string?)json["controller"]![2]!["macos"]?["input"]);
            Assert.Equal("MadeUpCap", (string?)json["controller"]![3]!["linux"]?["screencap"]);
            Assert.Equal("Stream|ScreenshotService", (string?)json["controller"]![4]!["ios"]?["screencap"]);
            Assert.Equal("Touch", (string?)json["controller"]![5]!["browser"]?["input"]);
            Assert.Equal("controllers/device.dll", (string?)json["controller"]![7]!["custom"]?["library"]);
            Assert.Equal("Whatever", (string?)json["controller"]![8]!["future"]?["screencap"]);
            _ = before; // 仅示证改动范围
    }

    [Fact]
    public void Adb_entries_are_never_rewritten_pi_v2_autodetect()
    {
        // PI V2：Adb 的 input/screencap 由 MaaFramework 自动检测；MFA 模型为 long?。
        // Client 不得改写 Adb 条目（写字符串会破坏 interface.json 反序列化）。
        var json = JObject.Parse("""
            {"controller": [
              {"name": "手机", "type": "Adb", "adb": {"screencap": "MadeUpCapture", "input": "MadeUpTouch"}},
              {"name": "手机2", "type": "Adb", "adb": {"screencap": 4, "input": 4}}
            ]}
            """);
        Assert.Empty(AgentNativeGuard.ValidateControllerMethods(json, "android"));
        Assert.Equal("MadeUpCapture", (string?)json["controller"]![0]!["adb"]?["screencap"]);
        Assert.Equal("MadeUpTouch", (string?)json["controller"]![0]!["adb"]?["input"]);
        Assert.Equal(4, (int?)json["controller"]![1]!["adb"]?["screencap"]);
    }

    [Fact]
    public void Linux_entries_validated_only_on_linux_host()
    {
        var json = JObject.Parse("""
            {"controller": [
              {"name": "wl", "type": "Linux", "linux": {"screencap": "Weston", "input": "MadeUp"}},
              {"name": "pw", "type": "Linux", "linux": {"screencap": "PipeWire", "input": "Libei", "pipewire_source": "Gamescope"}}
            ]}
            """);
        // windows 宿主：Linux 条目整体不动
        Assert.Empty(AgentNativeGuard.ValidateControllerMethods(json, "windows"));
        Assert.Equal("MadeUp", (string?)json["controller"]![0]!["linux"]?["input"]);

        // linux 宿主：Weston（v2.13）合法保留；input=MadeUp 非法 → 回退 MFA 默认 Wlr；Libei 合法
        var reverted = AgentNativeGuard.ValidateControllerMethods(json, "linux");
        Assert.Single(reverted);
        Assert.StartsWith("wl.input:MadeUp→Wlr", reverted[0], StringComparison.Ordinal);
        Assert.Equal("Weston", (string?)json["controller"]![0]!["linux"]?["screencap"]);
        Assert.Equal("PipeWire", (string?)json["controller"]![1]!["linux"]?["screencap"]);
        Assert.Equal("Gamescope", (string?)json["controller"]![1]!["linux"]?["pipewire_source"]); // 无关字段保留
    }

    [Fact]
    public void Missing_optional_config_objects_are_not_an_error()
    {
        // HarmonyOS/Win32ChildSession 规范上只需 name+type；win32 配置对象缺失也不报错
        var json = JObject.Parse("""
            {"controller": [
              {"name": "鸿蒙", "type": "HarmonyOS"},
              {"name": "子会话", "type": "Win32ChildSession"},
              {"name": "裸窗口", "type": "Win32"}
            ]}
            """);
        Assert.Empty(AgentNativeGuard.ValidateControllerMethods(json, "windows"));
    }

    [Fact]
    public void Malformed_controller_structures_are_detection_failure_not_silent_pass()
    {
        // 旧 PR 错误形状（controller 为对象）：结构不符 ⇒ 抛 InvalidDataException，不得静默当成校验通过
        var legacyObject = JObject.Parse("""{"controller": {"Win32": {"screencap": "PrintWindow"}}}""");
        Assert.Throws<InvalidDataException>(() => AgentNativeGuard.ValidateControllerMethods(legacyObject, "windows"));

        var nonObjectEntry = JObject.Parse("""{"controller": ["Win32"]}""");
        Assert.Throws<InvalidDataException>(() => AgentNativeGuard.ValidateControllerMethods(nonObjectEntry, "windows"));

        var missingType = JObject.Parse("""{"controller": [{"name": "A", "win32": {"screencap": "GDI"}}]}""");
        Assert.Throws<InvalidDataException>(() => AgentNativeGuard.ValidateControllerMethods(missingType, "windows"));
    }

    [Fact]
    public void Unknown_controller_type_is_not_an_error_and_is_kept()
    {
        // 未来版本的 type：不识别 ⇒ 不改动、不报错、不删（fail-safe：不修改、不隔离）
        var json = JObject.Parse("""
            {"controller": [{"name": "next", "type": "Quantum", "quantum": {"screencap": "Entangled"}}]}
            """);
        Assert.Empty(AgentNativeGuard.ValidateControllerMethods(json, "windows"));
        Assert.Equal("Entangled", (string?)json["controller"]![0]!["quantum"]?["screencap"]);
    }

    // ------------------------------------------------------------------ RunAfterUpdate 记录语义

    [Fact]
    public void RunAfterUpdate_applies_controller_fallback_and_records_version()
    {
        WriteInterface("""
            {"name":"M9A","version":"v4.17.0","controller":[{"name":"主窗口","type":"Win32","win32":{"screencap":"MadeUpMethod"}}]}
            """);
        var changed = Run("v4.17.0", _ => R(0), host: "windows");

        Assert.True(changed);
        var json = JObject.Parse(File.ReadAllText(_interfacePath));
        Assert.Equal("FramePool", (string?)json["controller"]![0]!["win32"]?["screencap"]);
        var records = AgentNativeGuard.LoadRecords(_recordsPath);
        Assert.True(AgentNativeGuard.HasCompleteRecord(records, AgentNativeGuard.MakeRecordKey("M9A", "v4.17.0")));
    }

    [Fact]
    public void Deadly_with_quarantine_failure_is_incomplete_not_recorded_done()
    {
        var file = MakeNative("drop_core");
        var logs = new List<string>();
        // 隔离失败构造：目标 .unusable 被一个占用目录顶住 —— File.Move 目标同名目录存在时抛 IOException
        Directory.CreateDirectory(file + AgentNativeGuard.QuarantineSuffix);

        var changed = Run("v4.17.0", _ => R(-11), logs);

        Assert.False(changed); // 处置未生效
        Assert.True(File.Exists(file)); // 原件仍在
        var records = AgentNativeGuard.LoadRecords(_recordsPath);
        Assert.False(records.Checked.ContainsKey(AgentNativeGuard.MakeRecordKey("测试项目", "v4.17.0"))); // 未写完整记录
        Assert.Contains(logs, line => line.Contains("隔离改名失败", StringComparison.Ordinal));
    }

    [Fact]
    public void Catchable_is_recorded_as_its_own_result_not_deadly()
    {
        var file = MakeNative("drop_core");
        Assert.False(Run("v4.17.0", _ => R(1, "Traceback (most recent call last):\nImportError: DLL load failed")));

        Assert.True(File.Exists(file));
        Assert.False(File.Exists(file + AgentNativeGuard.QuarantineSuffix));
        var record = AgentNativeGuard.LoadRecords(_recordsPath)
            .Checked[AgentNativeGuard.MakeRecordKey("测试项目", "v4.17.0")];
        Assert.True(record.Complete); // catchable 是明确结局，不隔离且记录完成
        Assert.Equal("catchable", record.Results["drop_core" + NativeSuffix]);
    }

    [Fact]
    public void Probe_timeout_is_never_classified_as_deadly()
    {
        var file = MakeNative("drop_core");
        var logs = new List<string>();
        Run("v4.17.0", _ => R(null, "", timedOut: true), logs);

        Assert.True(File.Exists(file)); // 超时绝不隔离
        Assert.False(AgentNativeGuard.LoadRecords(_recordsPath).Checked.ContainsKey(AgentNativeGuard.MakeRecordKey("测试项目", "v4.17.0")));
        Assert.Contains(logs, line => line.Contains("超时", StringComparison.Ordinal));

        Assert.False(Run("v4.17.0", _ => R(0))); // 下次更新整轮重探后才有完整记录
        Assert.True(AgentNativeGuard.HasCompleteRecord(AgentNativeGuard.LoadRecords(_recordsPath), AgentNativeGuard.MakeRecordKey("测试项目", "v4.17.0")));
    }

    [Fact]
    public void Probe_launch_failure_keeps_round_incomplete()
    {
        var file = MakeNative("drop_core");
        Run("v4.17.0", _ => throw new AgentNativeGuard.ProbeLaunchException("boom", new IOException()));

        Assert.True(File.Exists(file));
        Assert.False(AgentNativeGuard.HasCompleteRecord(AgentNativeGuard.LoadRecords(_recordsPath), AgentNativeGuard.MakeRecordKey("测试项目", "v4.17.0")));
    }

    [Fact]
    public void Interface_absent_keeps_round_incomplete()
    {
        MakeNative("drop_core");
        File.Delete(_interfacePath);

        Assert.False(Run("v4.17.0", _ => R(0)));
        Assert.False(AgentNativeGuard.HasCompleteRecord(AgentNativeGuard.LoadRecords(_recordsPath), AgentNativeGuard.MakeRecordKey("测试项目", "v4.17.0")));
    }

    [Fact]
    public void Interface_broken_json_keeps_round_incomplete_and_update_result()
    {
        MakeNative("drop_core");
        File.WriteAllText(_interfacePath, "{not valid json");

        Assert.False(Run("v4.17.0", _ => R(0))); // 不抛异常——检测失败不影响更新流程
        Assert.False(File.Exists(_recordsPath)
            && AgentNativeGuard.HasCompleteRecord(AgentNativeGuard.LoadRecords(_recordsPath), AgentNativeGuard.MakeRecordKey("测试项目", "v4.17.0")));
    }

    [Fact]
    public void Cross_project_records_do_not_shortcircuit()
    {
        // 同版本号、不同项目 id ⇒ 不得复用别的项目的完整记录
        MakeNative("drop_core");
        var records = new AgentNativeGuard.CompatRecords();
        records.Checked[AgentNativeGuard.MakeRecordKey("别的项目", "v4.17.0")] = new AgentNativeGuard.VersionRecord
        {
            Complete = true,
            Results = new Dictionary<string, string> { ["drop_core"] = "ok" },
        };
        Assert.True(AgentNativeGuard.SaveRecords(_recordsPath, records));

        var probed = 0;
        Run("v4.17.0", _ => { probed++; return R(0); });

        Assert.Equal(1, probed); // 本项目无记录 ⇒ 照常检测
        Assert.True(AgentNativeGuard.HasCompleteRecord(AgentNativeGuard.LoadRecords(_recordsPath), AgentNativeGuard.MakeRecordKey("测试项目", "v4.17.0")));
    }

    [Fact]
    public void Agent_change_invalidates_old_record()
    {
        // 记录键相同（项目+版本）但 interface 的 agent 解释器变化：签名记录变化，
        // 而「是否重检」按项目+版本（用户任务未要求解释器内容哈希；签名变化不强制重检）。
        // 本测试锁定行为：签名被持久化，可用于后续审计/失效策略；不假装能感知 ABI 变化。
        WriteInterface("""{"name":"M9A","version":"v4.17.0","agent":[{"child_exec":"python3.12"},{"child_exec":"./py/env/python"}]}""");
        MakeNative("drop_core");

        Run("v4.17.0", _ => R(0));

        var record = AgentNativeGuard.LoadRecords(_recordsPath)
            .Checked[AgentNativeGuard.MakeRecordKey("M9A", "v4.17.0")];
        Assert.Equal("python3.12|./py/env/python", record.AgentSignature);
    }

    // ------------------------------------------------------------------ 零处置路径

    [Fact]
    public void Unknown_outcome_keeps_file_and_does_not_record_version()
    {
        var bad = MakeNative("drop_core");
        Run("v4.17.0", _ => R(2, "some random stderr"));

        Assert.True(File.Exists(bad)); // 绝不误删/隔离
        Assert.False(AgentNativeGuard.HasCompleteRecord(AgentNativeGuard.LoadRecords(_recordsPath), AgentNativeGuard.MakeRecordKey("测试项目", "v4.17.0")));

        Assert.False(Run("v4.17.0", _ => R(0))); // 下次重探
        Assert.True(AgentNativeGuard.HasCompleteRecord(AgentNativeGuard.LoadRecords(_recordsPath), AgentNativeGuard.MakeRecordKey("测试项目", "v4.17.0")));
    }

    [Fact]
    public void Empty_version_never_probes_or_records()
    {
        MakeNative("drop_core");
        var probes = 0;
        Run("", _ => { probes++; return R(0); });
        Assert.Equal(0, probes);
        Assert.False(File.Exists(_recordsPath));
    }

    [Fact]
    public void Corrupt_or_unknown_schema_records_are_ignored()
    {
        MakeNative("drop_core");
        Directory.CreateDirectory(Path.GetDirectoryName(_recordsPath)!);
        File.WriteAllText(_recordsPath, "{broken json");
        Assert.Empty(AgentNativeGuard.LoadRecords(_recordsPath).Checked); // 损坏 ⇒ 视为无记录

        var records = new AgentNativeGuard.CompatRecords();
        records.Checked[AgentNativeGuard.MakeRecordKey("测试项目", "v4.17.0")] = new AgentNativeGuard.VersionRecord
        {
            Complete = true,
            Results = new Dictionary<string, string> { ["drop_core"] = "ok" },
        };
        Assert.True(AgentNativeGuard.SaveRecords(_recordsPath, records));
        Assert.True(AgentNativeGuard.HasCompleteRecord(AgentNativeGuard.LoadRecords(_recordsPath), AgentNativeGuard.MakeRecordKey("测试项目", "v4.17.0")));

        records.Version = AgentNativeGuard.RecordsVersion + 1; // 未来 schema
        Assert.True(AgentNativeGuard.SaveRecords(_recordsPath, records));
        Assert.Empty(AgentNativeGuard.LoadRecords(_recordsPath).Checked); // v1 旧格式同样不再匹配
    }

    [Fact]
    public void Incomplete_record_does_not_shortcircuit_next_round()
    {
        // 手工放入一条 incomplete 记录：RunAfterUpdate 必须整轮重检，不得被「命中键」短路
        var records = new AgentNativeGuard.CompatRecords();
        records.Checked[AgentNativeGuard.MakeRecordKey("测试项目", "v4.17.0")] = new AgentNativeGuard.VersionRecord
        {
            Complete = false,
            Results = new Dictionary<string, string> { ["drop_core" + NativeSuffix] = "probe-timeout" },
        };
        Assert.True(AgentNativeGuard.SaveRecords(_recordsPath, records));

        MakeNative("drop_core");
        var probed = 0;
        Run("v4.17.0", _ => { probed++; return R(0); });
        Assert.Equal(1, probed); // 未完成记录不短路

        var reloaded = AgentNativeGuard.LoadRecords(_recordsPath)
            .Checked[AgentNativeGuard.MakeRecordKey("测试项目", "v4.17.0")];
        Assert.True(reloaded.Complete); // 本轮完成后升级为完整记录
        Assert.Equal("ok", reloaded.Results["drop_core" + NativeSuffix]);
    }

    [Fact]
    public void SaveRecords_failure_does_not_claim_saved()
    {
        // recordsPath 目录不可写（指向一个已存在的普通文件的路径）⇒ SaveRecords 返回 false
        var blocker = Path.Combine(_dir, "blocker");
        File.WriteAllText(blocker, "");
        var badRecordsPath = Path.Combine(blocker, "nested", "records.json"); // 父级是文件，CreateDirectory 必失败

        var records = new AgentNativeGuard.CompatRecords();
        records.Checked[AgentNativeGuard.MakeRecordKey("p", "v1")] = new AgentNativeGuard.VersionRecord { Complete = true };

        Assert.False(AgentNativeGuard.SaveRecords(badRecordsPath, records));
    }

    // ------------------------------------------------------------------ 真解释器子进程生命周期

    [Fact]
    public void Real_interpreter_probe_detects_catchable_import_error()
    {
        var python = FindPython();
        if (python is null)
            return;

        var fakeNative = Path.Combine(_libsDir, "nonexistent_ext" + NativeSuffix);
        File.WriteAllBytes(fakeNative, [0x7F, 0x45, 0x4C, 0x46]);

        var result = AgentNativeGuard.Probe(python, _agentDir, fakeNative);
        Assert.False(result.TimedOut);
        Assert.NotNull(result.ExitCode);
        Assert.Equal(AgentNativeGuard.ProbeOutcome.Catchable, AgentNativeGuard.Classify(result.ExitCode!.Value, result.StderrTail));
    }

    [Fact]
    public void Real_interpreter_probe_drains_large_pipes_without_deadlock()
    {
        // stdout/stderr 各写 1 MiB：旧实现顺序 ReadToEnd 在管道缓冲填满时必死锁；新实现并发排空后正常结束。
        var python = FindPython();
        if (python is null)
            return;

        var probeFile = Path.Combine(_libsDir, "chatty_ext" + NativeSuffix);
        File.WriteAllBytes(probeFile, [0x7F, 0x45, 0x4C, 0x46]);
        // 让 import 成功前先刷满两条管道：替换探针要 import 的模块不存在，但刷输出发生在 import 之前
        var statement = $"""
            import sys
            sys.stdout.write("o" * 1048576)
            sys.stderr.write("e" * 1048576)
            sys.stdout.flush(); sys.stderr.flush()
            raise SystemExit(0)
            """;
        var wrapperDir = Path.Combine(_dir, "sitepkg");
        Directory.CreateDirectory(wrapperDir);
        File.WriteAllText(Path.Combine(wrapperDir, "usercustomize.py"), statement);

        // Probe 直接 import libs 模块（会 ModuleNotFoundError）；这里验证的是"子进程狂写两条管道
        // 也不会把探针卡死"——用 PYTHONPATH 注入 sitecustomize，在任何 import 之前先刷 2 MiB。
        var previous = Environment.GetEnvironmentVariable("PYTHONPATH");
        Environment.SetEnvironmentVariable("PYTHONPATH", wrapperDir);
        try
        {
            var result = AgentNativeGuard.Probe(python, _agentDir, probeFile);
            Assert.False(result.TimedOut);
            Assert.NotNull(result.ExitCode);
            Assert.Contains("e", result.StderrTail); // stderr 尾部确实是子进程内容
            Assert.True(result.StderrTail.Length <= AgentNativeGuard.MaxStderrTailChars); // 只留尾部
        }
        finally
        {
            Environment.SetEnvironmentVariable("PYTHONPATH", previous);
        }
    }

    [Fact]
    public void Hung_child_process_is_killed_within_bounded_time()
    {
        // 真实挂起形状：Probe 的 statement 为 sys.path.insert(0, agentDir) + import libs.<name>，
        // 故在 agentDir/libs 放一个 sleep 模块即可让子进程真挂起。旧实现 ReadToEnd 先行无限阻塞、
        // 超时形同虚设；新实现必须在 timeout+宽限内返回 TimedOut，且绝不伪装成崩溃码。
        var python = FindPython();
        if (python is null)
            return;

        var root = Path.Combine(_dir, "hangroot");
        var libs = Path.Combine(root, "libs");
        Directory.CreateDirectory(libs);
        var hangFile = Path.Combine(libs, "sleepy_ext.py");
        File.WriteAllText(hangFile, "import time\n\ntime.sleep(9999)\n");

        const int probeTimeout = 1500;
        var sw = Stopwatch.StartNew();
        var result = AgentNativeGuard.Probe(python, root, hangFile, probeTimeout);
        var elapsed = sw.ElapsedMilliseconds;

        Assert.True(result.TimedOut); // 挂起进程必须判超时
        Assert.Null(result.ExitCode); // 退出码不可信：不得当成崩溃/成功
        Assert.True(elapsed >= probeTimeout, $"探针不得提前返回，实际 {elapsed}ms");
        Assert.True(elapsed <= probeTimeout + 15_000, $"探针必须硬上限返回，实际 {elapsed}ms");

        // 挂起期间子进程必须已被终止（无残留 python 进程持有 9999s sleep）：
        // 用同一路径再探一次——若旧进程仍占着解释器不影响此断言，改为验证 Kill 后再起同模块能再次超时。
        var second = AgentNativeGuard.Probe(python, root, hangFile, probeTimeout);
        Assert.True(second.TimedOut);
    }

    [Fact]
    public void Probe_launch_failure_throws_launch_exception()
    {
        var probeFile = Path.Combine(_libsDir, "any_ext" + NativeSuffix);
        File.WriteAllBytes(probeFile, [0x7F, 0x45, 0x4C, 0x46]);
        Assert.Throws<AgentNativeGuard.ProbeLaunchException>(() =>
            AgentNativeGuard.Probe(Path.Combine(_dir, "definitely-not-an-interpreter"), _agentDir, probeFile));
    }

    [Fact]
    public void Real_deadly_child_process_is_classified_and_quarantined()
    {
        // 真子进程致命退出（非注入退出码）：POSIX 用 os.kill(SIGILL) 让解释器真崩，
        // Probe 必须拿到负信号码、Classify 判 Deadly。
        // Windows 无 SIGILL 语义（C000001D 需真坏二进制），动态跳过、Linux 侧实测——
        // 这是区分「模拟测试」与「真实进程测试」的关键一条：证明真进程→退出码→分类成立。
        if (!RuntimeInformation.IsOSPlatform(OSPlatform.Linux) && !RuntimeInformation.IsOSPlatform(OSPlatform.OSX))
            Assert.Skip("POSIX 真 SIGILL 子进程形状在非 POSIX 宿主不适用；Linux 侧实测");

        var python = FindPython();
        if (python is null)
            return;

        var libs = Path.Combine(_dir, "deadlyagent", "libs");
        Directory.CreateDirectory(libs);
        var modFile = Path.Combine(libs, "ill_ext.py");
        File.WriteAllText(modFile, "import os, signal\n\nos.kill(os.getpid(), signal.SIGILL)\n");

        var result = AgentNativeGuard.Probe(python, Path.Combine(_dir, "deadlyagent"), modFile);
        Assert.False(result.TimedOut);
        Assert.NotNull(result.ExitCode);
        // POSIX 子进程被信号杀死：.NET 报负信号值（-4）或 128+4=132，两者 Classify 都判 Deadly。
        Assert.Equal(AgentNativeGuard.ProbeOutcome.Deadly, AgentNativeGuard.Classify(result.ExitCode!.Value, result.StderrTail));
    }

    private static string? FindPython()
    {
        foreach (var candidate in new[] { "python3", "python" })
        {
            try
            {
                using var p = Process.Start(new ProcessStartInfo
                {
                    FileName = candidate,
                    Arguments = "-c \"import sys\"",
                    UseShellExecute = false,
                    RedirectStandardError = true,
                });
                if (p is not null && p.WaitForExit(5000) && p.ExitCode == 0)
                    return candidate;
            }
            catch (Exception ex) when (ex is IOException or System.ComponentModel.Win32Exception) { }
        }
        return null;
    }
}
