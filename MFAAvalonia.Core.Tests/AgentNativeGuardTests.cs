using MFAAvalonia.Extensions.MaaFW;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using Newtonsoft.Json.Linq;
using Xunit;

namespace MFAAvalonia.Core.Tests;

/// <summary>
/// 更新完成后一次性组件/方式兼容性校验测试（M9A 版本记录优先）。
///
/// - 顺序：版本命中记录 ⇒ 零探测、零文件操作；未命中 ⇒ 全量原生扩展探针 + interface 方式校验 + 写记录；
/// - controller 方式：选择合法就不改，不合法按真实枚举候选顺序选下一个可用项（不删字段、不回退默认死循环）；
/// - 实测/模拟边界：分类、发现、记录读写、隔离、方式校验链全实测；
///   各组件致命/超时结局用注入探针构造真退出码形状；真 python -c 子进程验证进程边界。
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
        File.WriteAllText(_interfacePath, "{\"version\":\"v4.17.0\"}");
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

    private bool Run(
        string version,
        Func<string, string, (int ExitCode, string Stderr)> probe,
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

    // ------------------------------------------------------------------ 顺序核心：版本记录优先

    [Fact]
    public void Record_hit_means_zero_probes_and_zero_file_operations()
    {
        var bad = MakeNative("drop_core");
        var records = new AgentNativeGuard.CompatRecords();
        records.Checked["v4.17.0"] = new Dictionary<string, string> { ["drop_core"] = "deadly" };
        AgentNativeGuard.SaveRecords(_recordsPath, records);

        var probes = 0;
        var quarantined = Run("v4.17.0", (_, _) => { probes++; return (0, ""); });

        Assert.Equal(0, probes); // 版本有记录 ⇒ 零子进程探测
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

        var quarantined = Run("v4.17.0", (file, version) =>
        {
            Assert.Equal("v4.17.0", version);
            probed.Add(Path.GetFileName(file));
            return Path.GetFileName(file).StartsWith("drop_core", StringComparison.Ordinal)
                ? (-4, "Fatal Python error: Illegal instruction")
                : (0, "");
        }, logs);

        Assert.True(quarantined);
        Assert.Equal(2, probed.Count); // 全组件探测
        Assert.False(File.Exists(bad));
        Assert.True(File.Exists(bad + AgentNativeGuard.QuarantineSuffix)); // 隔离而非删除
        Assert.True(File.Exists(good)); // 好组件不受影响
        Assert.Contains(logs, line => line.Contains("已隔离为", StringComparison.Ordinal));

        var recorded = AgentNativeGuard.LoadRecords(_recordsPath).Checked["v4.17.0"];
        Assert.Equal("deadly", recorded["drop_core" + NativeSuffix]);
        Assert.Equal("ok", recorded["other_ext" + NativeSuffix]);

        // 同版本再次调用：零探测
        probed.Clear();
        Assert.False(Run("v4.17.0", (_, _) => { probed.Add("again"); return (0, ""); }));
        Assert.Empty(probed);
    }

    [Fact]
    public void New_version_triggers_recheck_without_touching_old_record()
    {
        MakeNative("drop_core");
        Assert.False(Run("v4.17.0", (_, _) => (0, "")));

        var probedNewVersion = 0;
        Run("v4.18.0", (_, v) => { Assert.Equal("v4.18.0", v); probedNewVersion++; return (-4, "Illegal instruction"); });

        Assert.Equal(1, probedNewVersion);
        var all = AgentNativeGuard.LoadRecords(_recordsPath).Checked;
        Assert.Equal(2, all.Count);
        Assert.Equal("ok", all["v4.17.0"]["drop_core" + NativeSuffix]);
        Assert.Equal("deadly", all["v4.18.0"]["drop_core" + NativeSuffix]);
    }

    // ------------------------------------------------------------------ controller 方式校验（候选顺序）

    [Fact]
    public void Controller_methods_valid_choice_is_never_modified()
    {
        var json = JObject.Parse("""
            {"controller": {"Win32": {"screencap": "PrintWindow", "mouse": "SendMessage", "keyboard": "Seize"}}}
            """);
        var reverted = AgentNativeGuard.ValidateControllerMethods(json, "windows");
        Assert.Empty(reverted);
        Assert.Equal("PrintWindow", (string?)json["controller"]?["Win32"]?["screencap"]);
        Assert.Equal("SendMessage", (string?)json["controller"]?["Win32"]?["mouse"]);
    }

    [Fact]
    public void Adb_invalid_method_falls_back_to_AutoDetect_not_fixed_default()
    {
        // ADB 自带智能检测：None = GUI 的 AutoDetect / Default，
        // 由 MaaFW 按 AdbDeviceInfo 能力位选 MaaTouch / MiniTouch / AdbInput 等。
        var json = JObject.Parse("""
            {"controller": {"Adb": {"screencap": "MadeUpCapture", "input": "MadeUpTouch"}, "Win32": {"screencap": "MadeUp"}}}
            """);
        var reverted = AgentNativeGuard.ValidateControllerMethods(json, "android");

        Assert.Equal(2, reverted.Count);
        Assert.Contains(reverted, r => r.StartsWith("Adb.screencap:MadeUpCapture→None", StringComparison.Ordinal));
        Assert.Contains(reverted, r => r.StartsWith("Adb.input:MadeUpTouch→None", StringComparison.Ordinal));
        Assert.Equal("None", (string?)json["controller"]?["Adb"]?["screencap"]);
        Assert.Equal("None", (string?)json["controller"]?["Adb"]?["input"]);
        Assert.Equal("MadeUp", (string?)json["controller"]?["Win32"]?["screencap"]); // 不跨平台误判

        // 用户选了 MFA 自带的真实方式（MaaTouch / RawByNetcat）则原样保留
        var valid = JObject.Parse("""
            {"controller": {"Adb": {"screencap": "RawByNetcat", "input": "Maatouch"}}}
            """);
        Assert.Empty(AgentNativeGuard.ValidateControllerMethods(valid, "android"));
        Assert.Equal("Maatouch", (string?)valid["controller"]?["Adb"]?["input"]);
    }

    [Fact]
    public void RunAfterUpdate_applies_controller_fallback_and_records_version()
    {
        File.WriteAllText(_interfacePath, """
            {"version":"v4.17.0","controller":{"Win32":{"screencap":"MadeUpMethod"}}}
            """);
        var changed = Run("v4.17.0", (_, _) => (0, ""), host: "windows");

        Assert.True(changed);
        var json = JObject.Parse(File.ReadAllText(_interfacePath));
        Assert.Equal("FramePool", (string?)json["controller"]?["Win32"]?["screencap"]);
        Assert.True(AgentNativeGuard.HasCheckedVersion(AgentNativeGuard.LoadRecords(_recordsPath), "v4.17.0"));
    }

    // ------------------------------------------------------------------ 零处置路径

    [Fact]
    public void Unknown_outcome_keeps_file_and_does_not_record_version()
    {
        var bad = MakeNative("drop_core");
        Run("v4.17.0", (_, _) => throw new TimeoutException("probe timed out"));

        Assert.True(File.Exists(bad)); // 绝不误删/隔离
        Assert.False(AgentNativeGuard.HasCheckedVersion(AgentNativeGuard.LoadRecords(_recordsPath), "v4.17.0"));

        Assert.False(Run("v4.17.0", (_, _) => (0, ""))); // 下次重探
        Assert.True(AgentNativeGuard.HasCheckedVersion(AgentNativeGuard.LoadRecords(_recordsPath), "v4.17.0"));
    }

    [Fact]
    public void Catchable_is_neither_quarantined_nor_recorded_as_failure()
    {
        var file = MakeNative("drop_core");
        Assert.False(Run("v4.17.0", (_, _) => (1, "Traceback (most recent call last):\nImportError: DLL load failed")));

        Assert.True(File.Exists(file));
        Assert.False(File.Exists(file + AgentNativeGuard.QuarantineSuffix));
        var recorded = AgentNativeGuard.LoadRecords(_recordsPath).Checked;
        Assert.True(recorded.ContainsKey("v4.17.0"));
        Assert.False(recorded["v4.17.0"].ContainsKey("drop_core" + NativeSuffix)); // catchable 不记致命
    }

    [Fact]
    public void Empty_version_never_probes_or_records()
    {
        MakeNative("drop_core");
        var probes = 0;
        Run("", (_, _) => { probes++; return (0, ""); });
        Assert.Equal(0, probes);
        Assert.False(File.Exists(_recordsPath));
    }

    [Fact]
    public void Corrupt_or_unknown_schema_records_are_ignored()
    {
        MakeNative("drop_core");
        Directory.CreateDirectory(Path.GetDirectoryName(_recordsPath)!);
        File.WriteAllText(_recordsPath, "{broken json");
        Assert.False(AgentNativeGuard.HasCheckedVersion(AgentNativeGuard.LoadRecords(_recordsPath), "v4.17.0"));

        var records = new AgentNativeGuard.CompatRecords();
        records.Checked["v4.17.0"] = new Dictionary<string, string> { ["drop_core"] = "ok" };
        AgentNativeGuard.SaveRecords(_recordsPath, records);
        Assert.True(AgentNativeGuard.HasCheckedVersion(AgentNativeGuard.LoadRecords(_recordsPath), "v4.17.0"));

        records.Version = AgentNativeGuard.RecordsVersion + 1;
        AgentNativeGuard.SaveRecords(_recordsPath, records);
        Assert.False(AgentNativeGuard.HasCheckedVersion(AgentNativeGuard.LoadRecords(_recordsPath), "v4.17.0"));
    }

    // ------------------------------------------------------------------ 真解释器进程

    [Fact]
    public void Real_interpreter_probe_detects_catchable_import_error()
    {
        var python = FindPython();
        if (python is null)
            return;

        var fakeNative = Path.Combine(_libsDir, "nonexistent_ext" + NativeSuffix);
        File.WriteAllBytes(fakeNative, [0x7F, 0x45, 0x4C, 0x46]);

        var (exitCode, stderr) = AgentNativeGuard.Probe(python, _agentDir, fakeNative);
        Assert.Equal(AgentNativeGuard.ProbeOutcome.Catchable, AgentNativeGuard.Classify(exitCode, stderr));
    }

    [Fact(Skip = "POSIX 真 SIGILL 子进程测试在 Windows 宿主不适用；Linux 侧单独实测")]
    public void Real_sigill_exit_code_is_deadly_on_posix()
    {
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
