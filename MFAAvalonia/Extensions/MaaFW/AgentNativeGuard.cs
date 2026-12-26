// 更新完成后的一次性原生组件与 controller 配置兼容性校验。
//
// 触发时机（用户 2026-12-26 定）：**只在 M9A 版本更新完成后**，由 VersionChecker
// 在 updateTransaction.Commit() 之后调用一次；普通 Agent 启动不经过本模块。
//
// 顺序：
// 1. 取新版本号（update 的 latestVersion / 落盘 interface.json 的 version）；
// 2. 查专用记录文件 config/agent_native_compat.json：该项目+版本在不在「完整记录」里？
//    在 ⇒ 直接返回（零子进程、零文件操作）；不在 ⇒ 进入 3；
// 3. 检测（全部可替换组件，非仅 drop_core）：
//    - agent/libs/*.so|*.pyd 全部原生扩展：用将启动 Agent 的同一 Python 解释器
//      各起一个隔离子进程探针；SIGILL/SIGSEGV/SIGABRT/NTSTATUS → 同目录改名
//      .unusable 隔离（保留取证本体），正常 → 不改；
//    - interface.json 按 PI V2 的 controller object[] 逐条目（以 type 识别、按宿主平台过滤）
//      校验截图/输入方式：合法就不改；非法值按 GUI 候选顺序回退（ADB 除外，见下）；
// 4. 只有本轮「所有必需检测全部完成」才按项目+版本写完整记录，同版本后续不再检测；
//    任何一项失败/超时/结构异常 → 本轮不写记录，下次更新重检。
//
// 组件清单由项目声明（agent/libs 目录 + interface.json 的 controller 定义），
// 宿主不硬编码任何项目名或组件名；最终该声明应迁到 MaaFW PI 规范。
// 超时 / 解释器起不来 / 无法解释的退出码 → 零处置、不写记录，下次更新重探。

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
    // v2：记录键从「版本」改为「项目 id + 版本」，版本值语义改为完整标记。v1 记录不再匹配，
    // 等同全新检测（安全：只会重检，不会误信旧结论）。
    internal const int RecordsVersion = 2;
    internal const int ProbeTimeoutMs = 30_000;
    internal const int MaxStderrTailChars = 300;

    internal static readonly string[] NativePatterns = ["*.so", "*.pyd"];

    // ================= controller 方式合法性（PI V2 + 控制方式说明 双来源） =================
    //
    // 合法值集合 = MaaFramework.Binding 真实枚举成员（与 GUI 单一事实源 ControllerMethodOptions
    // 同源；反射枚举而非手抄，杜绝漂移）∪ 控制方式说明（2.4 文档）登记的字符串名。
    // Binding 5.10.0 枚举落后于 PI v2.13：缺 Win32 Interception/AnchoredTouch、macOS Gesture、
    // Win32 screencap 复合值 Background/Foreground —— 这些是 MaaFramework 已支持的配置，
    // 不得因为 GUI 没列就判非法（用户 2026-12-26 要求）。
    // 「枚举/规范合法」≠「运行时一定可用」：Gesture/Interception 依赖的绑定/驱动可能比声明版本旧
    // （见 MaaInterface.Controllers.SupportsHost 的 TODO），故它们只作为「合法保留值」，
    // 永不作为回退候选。回退候选 = GUI 选项顺序本身（ControllerMethodOptions），保持
    // GUI 与兼容性校验的一致顺序。
    // ADB 单独处理：PI V2 明确 Adb 的 input/screencap 由 MaaFramework 自动检测、无需手动配置，
    // 且 MFA 的 MaaResourceControllerAdb.Input/ScreenCap 是 long?（写入字符串会让整个
    // interface.json 反序列化失败），Client 也不再自建设备能力检测 —— 因此 ADB 条目整体不改写。

    internal static readonly HashSet<string> Win32InputNames =
        BindValues<Win32InputMethod>()
            .Union(["Interception", "AnchoredTouch"]) // 控制方式说明 #win32-input（binding 缺，仅保留不回填）
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

    internal static readonly HashSet<string> Win32ScreencapNames =
        BindValues<Win32ScreencapMethods>()
            .Union(["Background", "Foreground"]) // 控制方式说明 #win32-screencap 复合值
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

    internal static readonly HashSet<string> MacOSScreencapNames = BindValues<MacOSScreencapMethod>();

    // 控制方式说明 #macos-input：Gesture（值 4，实验性，binding 未收录；SupportsHost 当前也拒绝）
    internal static readonly HashSet<string> MacOSInputNames =
        BindValues<MacOSInputMethod>().Union(["Gesture"]).ToHashSet(StringComparer.OrdinalIgnoreCase);

    // 旧版 long / 数字字符串形态（TaskQueueViewModel.ParseWin32* 同时支持两种）：
    // 数字与 binding 枚举值一致才视为合法（保留，不改写）。
    private static readonly HashSet<long> Win32InputNumbers =
        BindNumbers<Win32InputMethod>(); // None..PostMessageWithWindowPos（与旧版 ParseWin32InputMethod 的 long 形态一致）
    private static readonly HashSet<long> Win32ScreencapNumbers =
        BindNumbers<Win32ScreencapMethods>().Concat([18L, 40L]).ToHashSet(); // + Background / Foreground 复合值
    private static readonly HashSet<long> MacOSScreencapNumbers = BindNumbers<MacOSScreencapMethod>();
    private static readonly HashSet<long> MacOSInputNumbers =
        BindNumbers<MacOSInputMethod>().Concat([4L]).ToHashSet(); // + Gesture（控制方式说明值 4）

    private static HashSet<string> BindValues<TEnum>() where TEnum : struct, Enum =>
        Enum.GetValues<TEnum>().Select(v => v.ToString()).ToHashSet(StringComparer.OrdinalIgnoreCase);

    private static HashSet<long> BindNumbers<TEnum>() where TEnum : struct, Enum =>
        // flags 枚举含 ulong 大值（All/Default）：只收 long 范围内的成员值，其余不参与旧版数值判定
        Enum.GetValues<TEnum>().Select(v => Convert.ToUInt64(v))
            .Where(u => u <= long.MaxValue).Select(u => (long)u).ToHashSet();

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
        try
        {
            foreach (var pattern in NativePatterns)
                files.AddRange(Directory.EnumerateFiles(libs, pattern, SearchOption.TopDirectoryOnly));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // 枚举失败（权限/瞬态）：视为本轮未完成，由调用方记 probe-error 前置条件或直接失败返回
            throw new IOException($"无法枚举原生扩展目录 {libs}：{ex.Message}", ex);
        }
        files.Sort(StringComparer.Ordinal);
        return files;
    }

    // ================= 探针：进程生命周期 =================
    //
    // 并发排空 stdout/stderr（防管道缓冲死锁）→ 有界等待退出 → 超时杀进程树 → 有界收尾。
    // 全局硬上限硬保证（超时 + 排空宽限 + 杀后等待 + 二次排空宽限），任何一步卡死都不会无限阻塞更新流程。

    /// <summary>探针结局：ExitCode 为 null 表示超时被终止、进程未能启动、或退出码不可读取——绝不伪装成崩溃码。</summary>
    internal readonly record struct ProbeResult(int? ExitCode, string StdoutTail, string StderrTail)
    {
        internal bool TimedOut { get; init; }
    }

    private const int DrainGraceMs = 2_000;        // 进程已退出后等待读线程收尾
    private const int KillWaitMs = 5_000;          // Kill 后等待进程真正退出
    private const int StdoutKeepChars = 512;       // stdout 只留尾部诊断
    private const int StdoutCapChars = 64 * 1024;  // 超出即丢弃（仅计数保留尾部）

    internal static ProbeResult Probe(string interpreter, string agentDirectory, string nativeFile)
        => Probe(interpreter, agentDirectory, nativeFile, ProbeTimeoutMs);

    // timeoutMs 可注入：真实挂起子进程测试用短超时，避免整轮测试等 30s（生产默认仍是 ProbeTimeoutMs）。
    internal static ProbeResult Probe(string interpreter, string agentDirectory, string nativeFile, int timeoutMs)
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

        var stdout = new TailWriter(StdoutCapChars, StdoutKeepChars);
        var stderr = new TailWriter(4 * StdoutCapChars, MaxStderrTailChars);

        Process process;
        try
        {
            process = Process.Start(startInfo)
                ?? throw new InvalidOperationException($"无法启动原生组件探针：{interpreter}");
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or System.ComponentModel.Win32Exception)
        {
            // 进程未能启动：不是组件问题，调用方按「未完成、零处置」处理，不得写记录。
            throw new ProbeLaunchException($"探针进程无法启动（{interpreter}）：{ex.Message}", ex);
        }

        using (process)
        {
            // 并发排空两条管道，避免缓冲区填满把子进程阻塞在 Write 上（ReadToEnd 顺序读做不到这点）。
            var stdoutThread = DrainAsync(process.StandardOutput, stdout);
            var stderrThread = DrainAsync(process.StandardError, stderr);

            bool exited;
            bool timedOut = false;
            try
            {
                exited = process.WaitForExit(timeoutMs);
            }
            catch (Exception ex) when (ex is InvalidOperationException or IOException)
            {
                exited = false; // 句柄异常：按未完成处理，绝不猜退出码
            }

            if (!exited)
            {
                timedOut = true; // 超时是事实，Kill 成功与否都不改变——退出码是 Kill 的产物，绝不可用
                // 超时：先终止整个子进程树，再等待其真正退出；两步都有硬上限。
                TryKillTree(process);
                try { exited = process.WaitForExit(KillWaitMs); }
                catch (Exception ex) when (ex is InvalidOperationException or IOException) { exited = false; }
            }

            // 进程结束/被杀后管道关闭，读线程应很快到 EOF；仍给硬上限，超时不阻塞更新流程。
            stdoutThread.Join(DrainGraceMs);
            stderrThread.Join(DrainGraceMs);

            int? exitCode = null;
            if (exited && !timedOut)
            {
                try { exitCode = process.HasExited ? process.ExitCode : null; }
                catch (InvalidOperationException) { exitCode = null; }
                catch (NotSupportedException) { exitCode = null; }
            }

            return new ProbeResult(exitCode, stdout.Tail(), stderr.Tail())
            {
                TimedOut = timedOut,
            };
        }
    }

    /// <summary>探针进程无法启动（与超时、组件本身无关）：调用方必须按「未完成、零处置」处理，不得写记录。</summary>
    internal sealed class ProbeLaunchException : InvalidOperationException
    {
        public ProbeLaunchException(string message, Exception inner) : base(message, inner) { }
    }

    // Kill(entireProcessTree) 在部分环境不可用（旧内核/权限受限的 POSIX）；失败退回单进程 Kill，
    // 两者都失败也不抛出——探针是单 python 子进程、无孙进程树，单杀足够；杀不掉则按超时保守处理。
    private static void TryKillTree(Process process)
    {
        try { process.Kill(entireProcessTree: true); return; }
        catch (Exception) { /* fall through */ }
        try { process.Kill(); }
        catch (Exception) { /* 已退出或杀不掉：走超时保守路径 */ }
    }

    private static System.Threading.Thread DrainAsync(StreamReader reader, TailWriter sink)
    {
        var thread = new System.Threading.Thread(() =>
        {
            try
            {
                var buffer = new char[4096];
                int n;
                while ((n = reader.Read(buffer, 0, buffer.Length)) > 0)
                    sink.Append(buffer, n);
            }
            catch (Exception)
            {
                // 读取失败（管道被杀进程切断等）：保留已读到的尾部即可，不伪装成崩溃码。
            }
        })
        {
            IsBackground = true,
        };
        thread.Start();
        return thread;
    }

    /// <summary>只保留尾部若干字符的定长写入器（stdout 不需要无限缓存）。</summary>
    internal sealed class TailWriter(int softCapChars, int keepChars)
    {
        private readonly object _gate = new();
        private readonly StringBuilder _sb = new();

        public void Append(char[] chunk, int count)
        {
            lock (_gate)
            {
                _sb.Append(chunk, 0, count);
                if (_sb.Length > softCapChars)
                    _sb.Remove(0, _sb.Length - keepChars);
            }
        }

        public string Tail()
        {
            lock (_gate)
            {
                return _sb.Length > keepChars ? _sb.ToString(_sb.Length - keepChars, keepChars) : _sb.ToString();
            }
        }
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

    // ================= 检测记录（v2） =================
    //
    // v2 记录键 = 项目 id + 版本，值带「完整标记」与「Agent 签名」：
    // - 项目 id（PI 顶层 name → github → mirrorchyan_rid，皆无则 "(unnamed)"）：防止跨项目串用记录；
    // - Agent 签名（interface.json 内全部 child_exec 的有序连接）：Agent 解释器/数量变化时旧记录
    //   自动失效。注意这是字符串身份而非解释器内容哈希——同路径换 ABI 二进制仍会命中旧记录（已知限制）。
    // - Complete=false（超时/探测异常/隔离失败/结构异常/interface 缺失或写盘失败）：
    //   不短路后续检测，下次更新整轮重检；完整记录命中 ⇒ 零子进程、零原生探测、零文件操作。
    // 限制：本模块把 agent/libs 的原生扩展视为「项目级、由将启动 Agent 的解释器承载」的整体集合，
    // 不支持把某个扩展归属到 interface.json 中具体某一个 Agent（PI V2 协议未声明这种归属）。
    // 多 Agent 场景（PI 明确允许 object[]）下检测范围是全项目原生扩展并集、解释器取首个 ChildExec，
    // 结论对其它 Agent 是保守超集（多探不误判），调用方在日志中注明该假设。

    public sealed class VersionRecord
    {
        public bool Complete { get; set; }
        public string AgentSignature { get; set; } = string.Empty;
        public Dictionary<string, string> Results { get; set; } = new(StringComparer.Ordinal);
    }

    public sealed class CompatRecords
    {
        public int Version { get; set; } = RecordsVersion;
        public Dictionary<string, VersionRecord> Checked { get; set; } = new(StringComparer.Ordinal);
    }

    internal static string MakeRecordKey(string projectId, string version) => projectId + "\u0000" + version;

    internal static string ResolveProjectId(JObject interfaceJson)
    {
        var name = interfaceJson["name"]?.ToString();
        if (!string.IsNullOrWhiteSpace(name))
            return name;
        var github = interfaceJson["github"]?.ToString();
        if (!string.IsNullOrWhiteSpace(github))
            return github;
        var rid = interfaceJson["mirrorchyan_rid"]?.ToString();
        if (!string.IsNullOrWhiteSpace(rid))
            return rid;
        return "(unnamed)";
    }

    internal static bool HasCompleteRecord(CompatRecords records, string recordKey) =>
        records.Checked.TryGetValue(recordKey, out var record) && record.Complete;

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
            // 损坏/不可读 ⇒ 视为无记录（整轮重检），不中断更新
            return new CompatRecords();
        }
    }

    /// <summary>原子写（tmp → replace）。返回是否确实持久化——false 时调用方不得声称记录已保存。</summary>
    internal static bool SaveRecords(string recordsPath, CompatRecords records)
    {
        var tmp = recordsPath + ".tmp";
        try
        {
            var dir = Path.GetDirectoryName(recordsPath);
            if (!string.IsNullOrEmpty(dir))
                Directory.CreateDirectory(dir);
            File.WriteAllText(tmp, JsonSerializer.Serialize(records, new JsonSerializerOptions { WriteIndented = true }), Encoding.UTF8);
            if (OperatingSystem.IsWindows() && File.Exists(recordsPath))
                File.Replace(tmp, recordsPath, null); // Windows 走真替换
            else
                File.Move(tmp, recordsPath, overwrite: true); // POSIX rename 即原子
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or PlatformNotSupportedException)
        {
            try { if (File.Exists(tmp)) File.Delete(tmp); }
            catch (Exception) { /* 残留 tmp 无害，下次覆盖 */ }
            _ = ex;
            return false;
        }
    }

    // ================= interface.json controller 校验（PI V2 真实结构） =================

    internal static string AgentSignatureOf(JObject interfaceJson)
    {
        var agent = interfaceJson["agent"];
        var execs = agent switch
        {
            JArray arr => arr.OfType<JObject>().Select(o => o["child_exec"]?.ToString() ?? string.Empty).ToList(),
            JObject obj => new List<string> { obj["child_exec"]?.ToString() ?? string.Empty },
            _ => new List<string>(),
        };
        return string.Join("|", execs);
    }

    /// <summary>
    /// 按 PI V2 真实结构（controller 为 object[]，以 type 字段识别控制器类型、小写配置对象承载方式字段）
    /// 校验当前宿主平台适用条目的截图/输入方式：
    /// - 合法值（binding 枚举 ∪ 控制方式说明；含旧版数值形态与 JSON 数字）原样保留、零改动；
    /// - 非法值按 MFA GUI 候选顺序（ControllerMethodOptions）取首个候选替换，绝不删字段；
    /// - ADB 不改写（PI V2 规定 Adb 方式由 MaaFramework 自动检测；MFA 的 Adb 模型为 long?，
    ///   写入字符串会破坏整个 interface.json 反序列化）；
    /// - Custom / 未知 type / 无平台方式字段的类型（PlayCover/HarmonyOS/Browser/IOS/Win32ChildSession/WlRoots）原样保留；
    /// - 非本宿主平台条目原样保留；无关字段、数组顺序全部保留。
    /// 返回被替换的字段路径清单（"条目name.field:旧值→新值"）。JSON 结构不符合 PI V2 声明时抛
    /// InvalidDataException，由调用方按「本轮未完成」处理，不得静默当成校验通过。
    /// </summary>
    internal static List<string> ValidateControllerMethods(JObject interfaceJson, string host)
    {
        var reverted = new List<string>();
        var controllerToken = interfaceJson["controller"];
        if (controllerToken is null)
            return reverted; // 无 controller 声明 = 无需校验（PI 允许省略）

        if (controllerToken.Type != JTokenType.Array)
            throw new InvalidDataException("interface.json 的 controller 不是 PI V2 声明的对象数组，无法校验");

        foreach (var entry in (JArray)controllerToken)
        {
            if (entry is not JObject item)
                throw new InvalidDataException("interface.json controller[] 存在非对象条目，无法校验");

            var type = item["type"]?.ToString();
            if (string.IsNullOrWhiteSpace(type))
                throw new InvalidDataException("interface.json controller[] 条目缺少 type 字段，无法校验");

            // 仅 Win32/Gamepad/MacOS/Linux 的 screencap/mouse/keyboard/input 有可校验字段；
            // Adb（PI V2 自动检测、MFA 模型为 long?）与其余类型（无平台字段或无方式字段）不动。
            var shape = ControllerShapeFor(type);
            if (shape is null)
                continue;
            if (!shape.Hosts.Contains(host, StringComparer.OrdinalIgnoreCase))
                continue;

            var config = item[shape.ConfigKey] as JObject;
            if (config is null)
                continue; // 缺失可选配置对象：无方式字段可校验，保持原样

            var entryName = item["name"]?.ToString() ?? type;
            foreach (var (field, allowed, numbers, fallbacks) in shape.Fields)
            {
                var token = config[field];
                if (token is null || token.Type == JTokenType.Null)
                    continue; // 字段缺失 = 交 MaaFW 默认，无需处理

                var current = token.ToString();
                if (IsMethodAllowed(token, current, allowed, numbers))
                    continue; // 选择没问题就不改

                if (fallbacks.Count == 0)
                    continue; // 无可回退候选：保持原值交运行期既有降级链

                config[field] = fallbacks[0];
                reverted.Add($"{entryName}.{field}:{current}→{fallbacks[0]}");
            }
        }
        return reverted;
    }

    private static bool IsMethodAllowed(JToken token, string current, HashSet<string> allowed, HashSet<long> numbers)
    {
        if (token.Type == JTokenType.Integer && numbers.Contains(token.Value<long>()))
            return true; // JSON 数字（旧版 long 形态）
        if (token.Type == JTokenType.String)
        {
            if (allowed.Contains(current))
                return true;
            // 字符串数字形态（如 "16"）：按规范枚举值判定，合法即保留
            if (long.TryParse(current, out var num) && numbers.Contains(num))
                return true;
        }
        return false;
    }

    private sealed record ControllerFieldSpec(
        string Field,
        HashSet<string> Allowed,
        HashSet<long> Numbers,
        List<string> Fallbacks);

    private sealed record ControllerShape(
        string ConfigKey,
        List<string> Hosts,
        List<ControllerFieldSpec> Fields);

    // Linux 没有 binding 枚举/ GUI 选项；合法性与控制方式说明一致，回退值取 MFA 自身
    // 对「未配置」的处理（MaaResourceControllerLinux.CreateConfig: null 或 "Wlr" => 1）。
    private static readonly HashSet<string> LinuxScreencapNames = ["Wlr", "ExtImage", "PipeWire", "Weston"];
    private static readonly HashSet<long> LinuxScreencapNumbers = [1, 2, 4, 8];
    private static readonly HashSet<string> LinuxInputNames = ["Wlr", "UInput", "Libei"];
    private static readonly HashSet<long> LinuxInputNumbers = [1, 2, 4];

    private static readonly ControllerShape[] ControllerShapes =
    [
        new("win32", ["windows"], [
            new("screencap", Win32ScreencapNames, Win32ScreencapNumbers,
                ControllerMethodOptions.Win32Screencap.Select(m => m.ToString()).ToList()),
            new("mouse", Win32InputNames, Win32InputNumbers,
                ControllerMethodOptions.Win32Input.Select(m => m.ToString()).ToList()),
            new("keyboard", Win32InputNames, Win32InputNumbers,
                ControllerMethodOptions.Win32Input.Select(m => m.ToString()).ToList()),
            new("input", Win32InputNames, Win32InputNumbers,
                ControllerMethodOptions.Win32Input.Select(m => m.ToString()).ToList()),
        ]),
        new("gamepad", ["windows"], [
            new("screencap", Win32ScreencapNames, Win32ScreencapNumbers,
                ControllerMethodOptions.Win32Screencap.Select(m => m.ToString()).ToList()),
        ]),
        new("macos", ["macos"], [
            new("screencap", MacOSScreencapNames, MacOSScreencapNumbers,
                ControllerMethodOptions.MacOSScreencap.Select(m => m.ToString()).ToList()),
            new("input", MacOSInputNames, MacOSInputNumbers,
                ControllerMethodOptions.MacOSInput.Select(m => m.ToString()).ToList()),
        ]),
        new("linux", ["linux"], [
            new("screencap", LinuxScreencapNames, LinuxScreencapNumbers, ["Wlr"]),
            new("input", LinuxInputNames, LinuxInputNumbers, ["Wlr"]),
        ]),
    ];

    private static readonly Dictionary<string, ControllerShape> ControllerShapeByType =
        ControllerShapes.ToDictionary(s => s.ConfigKey, StringComparer.OrdinalIgnoreCase);

    /// <summary>按 PI type 取校验形状（Adb/PlayCover/Browser/IOS/Custom/HarmonyOS/Win32ChildSession/WlRoots 返回 null）。</summary>
    private static ControllerShape? ControllerShapeFor(string type) =>
        ControllerShapeByType.TryGetValue(type, out var shape) ? shape : null;

    /// <summary>
    /// 更新完成后一次性调用：项目+版本命中「完整」记录 ⇒ 零探测直接返回；未命中 ⇒ 原生扩展探针 +
    /// interface controller[] 方式校验 + 写版本记录。返回是否做了任何处置（隔离或回退字段）。
    /// 本轮任何一步失败 ⇒ 不写完整记录（宁可下次重检，不带着错误结论短路）。
    /// </summary>
    internal static bool RunAfterUpdate(
        string interpreter,
        string agentDirectory,
        string interfacePath,
        string recordsPath,
        string? newVersion,
        string host,
        Action<string> log,
        Func<string, ProbeResult>? probe = null)
    {
        if (string.IsNullOrWhiteSpace(newVersion))
            return false;

        var records = LoadRecords(recordsPath);
        var projectId = "(unnamed)";
        JObject? interfaceJson = null;
        bool interfaceParseFailed = false;

        try
        {
            if (File.Exists(interfacePath))
            {
                interfaceJson = JObject.Parse(File.ReadAllText(interfacePath, Encoding.UTF8));
                projectId = ResolveProjectId(interfaceJson);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException
            or JsonException or Newtonsoft.Json.JsonException)
        {
            interfaceParseFailed = true;
            log($"interface.json 读取/解析失败（不影响更新结果）：{ex.Message}");
        }

        var recordKey = MakeRecordKey(projectId, newVersion);
        if (HasCompleteRecord(records, recordKey))
            return false; // 该项目+版本已有完整记录 ⇒ 零探测、零文件操作

        var results = new Dictionary<string, string>(StringComparer.Ordinal);
        var agentSignature = interfaceJson is not null ? AgentSignatureOf(interfaceJson) : string.Empty;
        var changed = false;
        var complete = true;

        // 1) 原生扩展：逐个隔离子进程探针
        List<string> nativeFiles;
        try
        {
            nativeFiles = DiscoverNativeFiles(agentDirectory);
        }
        catch (IOException ex)
        {
            log($"原生扩展目录枚举失败：{ex.Message}；本轮记录不完整，下次更新重检");
            results["libs"] = "discover-error";
            nativeFiles = [];
            complete = false;
        }
        foreach (var file in nativeFiles)
        {
            var fileName = Path.GetFileName(file);
            ProbeResult result;
            try
            {
                result = probe is not null ? probe(file) : Probe(interpreter, agentDirectory, file);
            }
            catch (Exception ex) when (ex is ProbeLaunchException or TimeoutException or IOException
                or UnauthorizedAccessException or InvalidOperationException)
            {
                log($"原生组件探针失败（{fileName}）：{ex.Message}；不隔离，本轮记录不完整，下次更新重探");
                results[fileName] = "probe-error";
                complete = false;
                continue;
            }

            if (result.TimedOut || result.ExitCode is null)
            {
                // 超时/退出码不可读取：绝不定性成崩溃，更不隔离；标记本轮未完成。
                log($"原生组件探针超时或退出码不可读取（{fileName}），不隔离，下次更新重探");
                results[fileName] = result.TimedOut ? "probe-timeout" : "probe-no-exit-code";
                complete = false;
                continue;
            }

            var exitCode = result.ExitCode.Value;
            var outcome = Classify(exitCode, result.StderrTail);
            switch (outcome)
            {
                case ProbeOutcome.Deadly:
                    if (Quarantine(file))
                    {
                        changed = true;
                        results[fileName] = "deadly-quarantined";
                        log($"原生组件 {fileName} 在本机加载会崩掉进程（退出码 {exitCode}），已隔离为 {fileName + QuarantineSuffix}；相关功能走项目 fallback");
                    }
                    else
                    {
                        // 隔离失败 = 处置未生效：不得记为已完成处置，不得写完整记录（下次整轮重检）。
                        results[fileName] = "deadly-quarantine-failed";
                        complete = false;
                        log($"原生组件 {fileName} 判定致命（退出码 {exitCode}），但隔离改名失败；本轮记录不完整，下次更新重试");
                    }
                    break;
                case ProbeOutcome.Ok:
                    results[fileName] = "ok";
                    break;
                case ProbeOutcome.Catchable:
                    results[fileName] = "catchable";
                    log($"原生组件 {fileName} 探针报告可捕获的导入错误（退出码 {exitCode}），交回项目 fallback");
                    break;
                default:
                    results[fileName] = "unknown";
                    complete = false;
                    log($"原生组件 {fileName} 探针结果无法解释（退出码 {exitCode}），不做隔离，下次更新重探");
                    break;
            }
        }

        // 2) interface.json controller[] 方式校验（PI V2 结构）
        try
        {
            if (interfaceJson is not null)
            {
                var reverted = ValidateControllerMethods(interfaceJson, host);
                if (reverted.Count > 0)
                {
                    File.WriteAllText(interfacePath, interfaceJson.ToString(Newtonsoft.Json.Formatting.Indented), Encoding.UTF8);
                    changed = true;
                    log($"已按可用候选顺序调整 controller 方式：{string.Join("、", reverted)}");
                }
                results["interface"] = reverted.Count == 0 ? "ok" : "reverted:" + string.Join(",", reverted);
            }
            else if (!File.Exists(interfacePath) && !interfaceParseFailed)
            {
                // 文件不存在（如包内无 interface.json、或仅有 interface.jsonc）：没有校验对象，
                // 本轮不算完成，也不写完整记录——避免声称校验过实际未校验的内容。
                results["interface"] = "absent";
                complete = false;
            }
            else
            {
                results["interface"] = "parse-error";
                complete = false;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException
            or InvalidDataException or NotSupportedException or JsonException or Newtonsoft.Json.JsonException)
        {
            complete = false;
            results["interface"] = "validate-error";
            log($"interface.json controller 校验未完成（不影响更新结果）：{ex.Message}");
        }

        // 只有本轮所有必需检测全部完成，才写完整记录；写记录失败如实报告（不声称已保存）。
        if (complete)
        {
            records.Checked[recordKey] = new VersionRecord
            {
                Complete = true,
                AgentSignature = agentSignature,
                Results = results,
            };
            var saved = SaveRecords(recordsPath, records);
            log(saved
                ? $"组件兼容性检测记录已写入：项目={projectId} 版本={newVersion}"
                : "组件兼容性检测记录写入失败（处置已生效，下次更新将重检）");
        }

        return changed;
    }
}
