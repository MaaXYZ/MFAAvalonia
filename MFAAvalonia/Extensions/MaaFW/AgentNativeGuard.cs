// 更新完成后的一次性原生组件与 controller 配置兼容性校验。
//
// 触发时机（用户 2026-12-26 定）：**只在 M9A 版本更新完成后**，由 VersionChecker
// 在 updateTransaction.Commit() 之后调用一次；普通 Agent 启动不经过本模块。
//
// 顺序：
// 1. 取新版本号（update 的 latestVersion / 落盘 interface.json 的 version）；
// 2. 查专用记录文件 config/agent_native_compat.json：该版本在不在记录里？
//    在 ⇒ 直接返回（零子进程、零文件操作）；不在 ⇒ 进入 3；
// 3. 检测（全部可替换组件，非仅 drop_core）：
//    - agent/libs/*.so|*.pyd 全部原生扩展：用将启动 Agent 的同一 Python 解释器
//      各起一个隔离子进程探针；SIGILL/SIGSEGV/SIGABRT/NTSTATUS → 同目录改名
//      .unusable 隔离（保留取证本体），正常 → 不改；
//    - interface.json 当前宿主平台的 controller 截图/点击/输入方式：对照已知合法
//      方式校验，选择没问题就不改，未知/非法值移除该字段让 MaaFW 回退默认；
// 4. 按版本写入记录，本次版本后续不再重复检测。
//
// 组件清单由项目声明（agent/libs 目录 + interface.json 的 controller 定义），
// 宿主不硬编码任何项目名或组件名；最终该声明应迁到 MaaFW PI 规范。
// 超时 / 解释器起不来 / 无法解释的退出码 → 零处置、不写记录，下次启动重试。

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using MaaFramework.Binding;
using Newtonsoft.Json.Linq;

namespace MFAAvalonia.Extensions.MaaFW;

public static class AgentNativeGuard
{
    internal const string NativeFolder = "libs";
    internal const string QuarantineSuffix = ".unusable";
    internal const string RecordsFileName = "agent_native_compat.json";
    internal const int RecordsVersion = 1;
    internal const int ProbeTimeoutMs = 30_000;
    internal const int MaxStderrTailChars = 300;

    internal static readonly string[] NativePatterns = ["*.so", "*.pyd"];

    // 候选列表直接复用 MFA GUI 的单一事实源 ControllerMethodOptions（MaaFramework.Binding 真实枚举），
    // 不再手写猜测的值。当前选择合法 ⇒ 原样保留；不合法 ⇒ 按 GUI 自带的候选顺序取第一个合法项。
    // ADB 的 input/screencap 首项就是 None（GUI 的 AutoDetect / Default）：由 MaaFW 按设备能力位
    // （MaaToolkit.AdbDevice.Find() → AdbDeviceInfo.InputMethods / ScreencapMethods）智能选择
    // MaaTouch / MiniTouch / AdbInput 等，而不是回退到某个固定默认方式（避免默认自身失效的死循环）。
    internal static readonly Dictionary<string, string[]> MethodCandidates = new(StringComparer.OrdinalIgnoreCase)
    {
        ["win32.screencap"] = ControllerMethodOptions.Win32Screencap.Select(m => m.ToString()).ToArray(),
        ["win32.mouse"] = ControllerMethodOptions.Win32Input.Select(m => m.ToString()).ToArray(),
        ["win32.keyboard"] = ControllerMethodOptions.Win32Input.Select(m => m.ToString()).ToArray(),
        ["macos.screencap"] = ControllerMethodOptions.MacOSScreencap.Select(m => m.ToString()).ToArray(),
        ["macos.input"] = ControllerMethodOptions.MacOSInput.Select(m => m.ToString()).ToArray(),
        ["adb.screencap"] = ControllerMethodOptions.AdbScreencap.Select(m => m.ToString()).ToArray(),
        ["adb.input"] = ControllerMethodOptions.AdbInput.Select(m => m.ToString()).ToArray(),
    };
    // 旧版 long 形态（见 TaskQueueViewModel.ParseWin32*）也视为合法候选值
    private static readonly Dictionary<string, HashSet<string>> LegacyNumericValues = new(StringComparer.OrdinalIgnoreCase)
    {
        ["win32.mouse"] = ["1", "2", "4", "8", "16", "32", "64", "128", "256"],
        ["win32.keyboard"] = ["1", "2", "4", "8", "16", "32", "64", "128", "256"],
        ["win32.screencap"] = ["1", "2", "4", "8", "16", "32"],
    };

    private static readonly HashSet<int> FatalPosixSignals = [4, 6, 11];
    private static readonly HashSet<uint> FatalWindowsStatuses = [0xC000001D, 0xC0000005, 0xC0000096];

    public enum ProbeOutcome
    {
        Ok,
        Deadly,
        Catchable,
        Unknown,
    }

    internal static ProbeOutcome Classify(int exitCode, string stderrTail)
    {
        if (exitCode == 0)
            return ProbeOutcome.Ok;
        if (FatalWindowsStatuses.Contains(unchecked((uint)exitCode)))
            return ProbeOutcome.Deadly;
        if (exitCode < 0)
            return FatalPosixSignals.Contains(-exitCode) ? ProbeOutcome.Deadly : ProbeOutcome.Unknown;
        if (exitCode > 128 && FatalPosixSignals.Contains(exitCode - 128))
            return ProbeOutcome.Deadly;
        return stderrTail.Contains("Traceback (most recent call last)", StringComparison.Ordinal)
               || stderrTail.Contains("ModuleNotFoundError", StringComparison.Ordinal)
               || stderrTail.Contains("ImportError", StringComparison.Ordinal)
            ? ProbeOutcome.Catchable
            : ProbeOutcome.Unknown;
    }

    internal static List<string> DiscoverNativeFiles(string agentDirectory)
    {
        var libs = Path.Combine(agentDirectory, NativeFolder);
        if (!Directory.Exists(libs))
            return [];

        var files = new List<string>();
        foreach (var pattern in NativePatterns)
            files.AddRange(Directory.EnumerateFiles(libs, pattern, SearchOption.TopDirectoryOnly));
        files.Sort(StringComparer.Ordinal);
        return files;
    }

    internal static (int ExitCode, string StderrTail) Probe(string interpreter, string agentDirectory, string nativeFile)
    {
        var moduleName = Path.GetFileName(nativeFile).Split('.')[0];
        var statement =
            $"import sys, importlib; sys.path.insert(0, {JsonSerializer.Serialize(agentDirectory)}); "
            + $"importlib.import_module({JsonSerializer.Serialize(NativeFolder + "." + moduleName)})";

        var startInfo = new ProcessStartInfo
        {
            FileName = interpreter,
            UseShellExecute = false,
            RedirectStandardError = true,
            RedirectStandardOutput = true,
            StandardErrorEncoding = Encoding.UTF8,
            StandardOutputEncoding = Encoding.UTF8,
            CreateNoWindow = true,
        };
        startInfo.ArgumentList.Add("-c");
        startInfo.ArgumentList.Add(statement);

        using var process = Process.Start(startInfo)
            ?? throw new InvalidOperationException($"无法启动原生组件探针：{interpreter}");
        var stderr = process.StandardError.ReadToEnd();
        process.StandardOutput.ReadToEnd();
        if (!process.WaitForExit(ProbeTimeoutMs))
        {
            try { process.Kill(entireProcessTree: true); }
            catch (InvalidOperationException) { }
            process.WaitForExit();
            throw new TimeoutException($"组件 {moduleName} 探针超时（{ProbeTimeoutMs}ms）");
        }
        return (process.ExitCode, stderr.Length > MaxStderrTailChars
            ? stderr[^MaxStderrTailChars..]
            : stderr);
    }

    internal static bool Quarantine(string nativeFile)
    {
        try
        {
            File.Move(nativeFile, nativeFile + QuarantineSuffix, overwrite: true);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    public sealed class CompatRecords
    {
        public int Version { get; set; } = RecordsVersion;
        public Dictionary<string, Dictionary<string, string>> Checked { get; set; } = new(StringComparer.Ordinal);
    }

    internal static CompatRecords LoadRecords(string recordsPath)
    {
        try
        {
            if (!File.Exists(recordsPath))
                return new CompatRecords();
            var records = JsonSerializer.Deserialize<CompatRecords>(File.ReadAllText(recordsPath, Encoding.UTF8));
            if (records is null || records.Version != RecordsVersion || records.Checked is null)
                return new CompatRecords();
            return records;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return new CompatRecords();
        }
    }

    internal static void SaveRecords(string recordsPath, CompatRecords records)
    {
        try
        {
            var dir = Path.GetDirectoryName(recordsPath);
            if (!string.IsNullOrEmpty(dir))
                Directory.CreateDirectory(dir);
            var tmp = recordsPath + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(records, new JsonSerializerOptions { WriteIndented = true }), Encoding.UTF8);
            File.Move(tmp, recordsPath, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // 记不住只影响下次更新后是否重检；本次处置已生效
        }
    }

    internal static bool HasCheckedVersion(CompatRecords records, string? version) =>
        !string.IsNullOrWhiteSpace(version) && records.Checked.ContainsKey(version);

    /// <summary>
    /// interface.json 当前宿主平台 controller 的截图/点击/输入方式校验：
    /// 当前选择是 MFA 自带合法选项（或旧版 long 枚举）⇒ 原样保留、零改动；
    /// 不合法 ⇒ 按 <see cref="ControllerMethodOptions"/> 的候选顺序取第一个合法项替换（不删字段）。
    /// ADB 的首项是 None（AutoDetect / Default），把选择交回 MaaFW 按设备能力智能检测，
    /// 而不是回退到某个固定默认方式（避免默认自身失效时反复回退同一项的死循环）。
    /// 其它平台定义原样不改。返回被替换的字段路径清单（"路径:旧值→新值"）。
    /// </summary>
    internal static List<string> ValidateControllerMethods(JObject interfaceJson, string host)
    {
        var reverted = new List<string>();
        var controllers = interfaceJson["controller"] as JObject;
        if (controllers is null)
            return reverted;

        string[] platformControllers = host.ToLowerInvariant() switch
        {
            "windows" => ["Win32", "Gamepad"],
            "macos" => ["MacOS", "PlayCover"],
            "linux" => ["Linux", "WlRoots"],
            "android" => ["Adb"],
            _ => [],
        };
        foreach (var property in controllers.Properties())
        {
            var controllerName = property.Name;
            if (!platformControllers.Contains(controllerName, StringComparer.OrdinalIgnoreCase))
                continue;
            var prefix = controllerName + ".";
            var body = property.Value as JObject;
            if (body is null)
                continue;
            foreach (var field in new[] { "screencap", "mouse", "keyboard", "input" })
            {
                var key = prefix + field;
                if (!MethodCandidates.TryGetValue(key, out var candidates))
                    continue;
                var token = body[field];
                if (token is null || token.Type == JTokenType.Null)
                    continue;
                var current = token.ToString();
                var allowed = candidates.ToHashSet(StringComparer.OrdinalIgnoreCase);
                if (LegacyNumericValues.TryGetValue(key, out var legacy) && legacy.Contains(current))
                    continue; // MFA 旧版 long 枚举格式仍合法
                if (allowed.Contains(current))
                    continue; // 选择没问题就不改
                var fallback = candidates.FirstOrDefault();
                if (fallback is null)
                    continue; // 无可用候选：保持原值，交运行期降级链
                body[field] = fallback;
                reverted.Add($"{key}:{current}→{fallback}");
            }
        }
        return reverted;
    }

    /// <summary>
    /// 更新完成后一次性调用：版本命中记录 ⇒ 零探测直接返回；未命中 ⇒ 原生扩展探针 +
    /// interface 字段校验 + 写版本记录。返回是否做了任何处置（隔离或回退字段）。
    /// </summary>
    internal static bool RunAfterUpdate(
        string interpreter,
        string agentDirectory,
        string interfacePath,
        string recordsPath,
        string? newVersion,
        string host,
        Action<string> log,
        Func<string, string, (int ExitCode, string Stderr)>? probe = null)
    {
        if (string.IsNullOrWhiteSpace(newVersion))
            return false;

        var records = LoadRecords(recordsPath);
        if (HasCheckedVersion(records, newVersion))
            return false; // 版本有记录 ⇒ 本次更新不再检测

        var versionResults = new Dictionary<string, string>(StringComparer.Ordinal);
        var changed = false;
        var hasUnknown = false;

        // 1) 原生扩展：逐个隔离子进程探针
        foreach (var file in DiscoverNativeFiles(agentDirectory))
        {
            int exitCode;
            string stderr;
            try
            {
                (exitCode, stderr) = probe is not null
                    ? probe(file, newVersion)
                    : Probe(interpreter, agentDirectory, file);
            }
            catch (Exception ex) when (ex is TimeoutException or IOException or UnauthorizedAccessException or InvalidOperationException)
            {
                log($"原生组件探针失败（{Path.GetFileName(file)}）：{ex.Message}；跳过隔离，下次更新重探");
                hasUnknown = true;
                continue;
            }

            var outcome = Classify(exitCode, stderr);
            switch (outcome)
            {
                case ProbeOutcome.Deadly:
                    var ok = Quarantine(file);
                    changed |= ok;
                    versionResults[Path.GetFileName(file)] = "deadly";
                    log(ok
                        ? $"原生组件 {Path.GetFileName(file)} 在本机加载会崩掉进程（退出码 {exitCode}），已隔离为 {Path.GetFileName(file) + QuarantineSuffix}；相关功能走项目 fallback"
                        : $"原生组件 {Path.GetFileName(file)} 判定致命（退出码 {exitCode}），但隔离改名失败");
                    break;
                case ProbeOutcome.Ok:
                    versionResults[Path.GetFileName(file)] = "ok";
                    break;
                case ProbeOutcome.Catchable:
                    log($"原生组件 {Path.GetFileName(file)} 探针报告可捕获的导入错误（退出码 {exitCode}），交回项目 fallback");
                    break;
                default:
                    hasUnknown = true;
                    log($"原生组件 {Path.GetFileName(file)} 探针结果无法解释（退出码 {exitCode}），不做隔离");
                    break;
            }
        }

        // 2) interface.json 当前宿主 controller 的截图/点击/输入方式校验
        try
        {
            if (File.Exists(interfacePath))
            {
                var json = JObject.Parse(File.ReadAllText(interfacePath, Encoding.UTF8));
                var reverted = ValidateControllerMethods(json, host);
                if (reverted.Count > 0)
                {
                    File.WriteAllText(interfacePath, json.ToString(Newtonsoft.Json.Formatting.Indented), Encoding.UTF8);
                    changed = true;
                    log($"已按可用候选顺序调整 controller 方式：{string.Join("、", reverted)}");
                }
                versionResults["interface"] = reverted.Count == 0 ? "ok" : "reverted:" + string.Join(",", reverted);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            hasUnknown = true;
            log($"interface.json 方式校验失败：{ex.Message}");
        }

        if (!hasUnknown)
        {
            records.Checked[newVersion] = versionResults;
            SaveRecords(recordsPath, records);
        }
        return changed;
    }
}
