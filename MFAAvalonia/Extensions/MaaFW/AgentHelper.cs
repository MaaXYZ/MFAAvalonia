using MaaFramework.Binding;
using MFAAvalonia.Configuration;
using MFAAvalonia.Extensions.MaaFW.Sessions;
using MFAAvalonia.Extensions;
using MFAAvalonia.Helper;
using MFAAvalonia.ViewModels.Pages;
using MFAAvalonia.ViewModels.Windows;
using Microsoft.Win32.SafeHandles;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using MaaAgentClient = MaaFramework.Binding.MaaAgentClient;
using MaaTasker = MaaFramework.Binding.MaaTasker;

namespace MFAAvalonia.Extensions.MaaFW;

/// <summary>
/// 单个 Agent 的运行时上下文
/// </summary>
public class AgentContext
{
    public MaaAgentClient? Client { get; set; }
    // Only AgentContext owns the Process. The native client borrows it during startup.
    internal volatile Process? Process;
    internal volatile bool Stopping;
    internal bool PlatformStopFailed;
    public IPlatformAgentSession? PlatformSession { get; set; }
    public CancellationTokenSource? ReadCancellationTokenSource { get; set; }
    public readonly Lock ReadLock = new();
    public SafeJobHandle? JobHandle { get; set; }
    public readonly Lock JobLock = new();
    public MaaInterface.MaaInterfaceAgent? Config { get; set; }

    [SupportedOSPlatform("windows")]
    public sealed class SafeJobHandle : SafeHandleZeroOrMinusOneIsInvalid
    {
        public SafeJobHandle() : base(true) { }
        protected override bool ReleaseHandle() => AgentHelper.CloseHandle(handle);
    }
}

/// <summary>
/// Agent 启动/停止/管理的静态辅助类，支持多 Agent 同时运行
/// </summary>
public static class AgentHelper
{
    private const string PiInterfaceVersion = "v2.13.0";
    /// <summary>
    /// 静态锁，防止多实例同时调用 MaaAgentClient.Create 导致内部字典键冲突
    /// </summary>
    private static readonly Lock AgentCreateLock = new();
    private const int MaxAgentCreateAttempts = 2;
    private const string PiClientName = "MFAAvalonia";
    private static readonly JsonSerializerSettings CompactJsonSettings = new()
    {
        Formatting = Formatting.None,
        NullValueHandling = NullValueHandling.Ignore,
        DefaultValueHandling = DefaultValueHandling.Ignore
    };

    private static IDisposable PushAgentLogContext(MaaProcessor processor, string operation)
    {
        return LoggerHelper.PushContext(
            source: "Agent",
            operation: operation,
            instanceId: processor.InstanceId,
            instanceName: MaaProcessorManager.Instance.GetInstanceName(processor.InstanceId));
    }

    private static string ResolveIdentifier(string? configuredIdentifier, string instanceId)
    {
        if (string.IsNullOrWhiteSpace(configuredIdentifier))
        {
            const string chars = "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789";
            return string.Create(8, chars, (buffer, alphabet) =>
            {
                buffer[0] = alphabet[Random.Shared.Next(52)]; // Never generate a numeric port.
                for (int i = 1; i < buffer.Length; i++)
                    buffer[i] = alphabet[Random.Shared.Next(alphabet.Length)];
            });
        }

        // MaaAgent interprets ASCII digits as an explicit TCP port. Suffixing that value
        // turns it into an IPC name, which cannot be opened on Windows. Explicit ports
        // remain the resource author's responsibility when launching multiple instances.
        return configuredIdentifier.All(c => c is >= '0' and <= '9')
            ? configuredIdentifier
            : $"{configuredIdentifier}_{instanceId}";
    }

    private static MaaAgentClient CreateAgentClient(
        MaaTasker tasker,
        InstanceConfiguration instanceConfig,
        string identifier,
        bool retryOnFirstArgumentException,
        bool hasPreviousAgentClient = false,
        Action? onCreated = null)
    {
        for (var attempt = 1; attempt <= MaxAgentCreateAttempts; attempt++)
        {
            try
            {
                lock (AgentCreateLock)
                {
                    // Android hosts python-for-android in a separate application process.
                    // MaaAgent's IPC transport works on AOSP but can never finish its
                    // cross-process handshake on vendor emulators such as MuMu. TCP uses
                    // an automatically selected loopback port and is supported natively by
                    // MaaAgentServer, so make it the Android default without changing Desktop.
                    var useTcp = OperatingSystem.IsAndroid()
                                 || instanceConfig.GetValue(ConfigurationKeys.AgentTcpMode, false);
                    // Do not register Android's continuously active controller/tasker
                    // event sinks before the startup handshake. The virtual-display
                    // preview emits screencap events immediately; with TCP those events
                    // can overtake StartUpResponse and keep MaaAgentClientConnect stuck
                    // draining ControllerEventResponse messages forever. Resource is the
                    // only binding required by MaaAgentClient::connect(). The remaining
                    // sinks are attached after the handshake succeeds below.
                    var client = useTcp && OperatingSystem.IsAndroid()
                        ? MaaAgentClient.CreateTcp(tasker.Resource)
                        : useTcp
                            ? MaaAgentClient.CreateTcp(tasker)
                            : MaaAgentClient.Create(identifier, tasker);
                    onCreated?.Invoke();
                    return client;
                }
            }
            catch (ArgumentException) when (attempt < MaxAgentCreateAttempts
                                             && (retryOnFirstArgumentException || hasPreviousAgentClient))
            {
                LoggerHelper.Warning("AgentClient 创建失败，等待旧实例清理后重试一次...");
                GC.Collect();
                GC.WaitForPendingFinalizers();
                Thread.Sleep(1000);
            }
        }

        throw new InvalidOperationException("AgentClient 创建重试流程异常结束。");
    }

    /// <summary>
    /// 启动所有配置的 Agent
    /// </summary>
    internal static async Task StartAgentsAsync(
        MaaTasker tasker,
        List<MaaInterface.MaaInterfaceAgent> agentConfigs,
        InstanceConfiguration instanceConfig,
        MaaProcessor processor,
        AgentSession<AgentContext> session,
        CancellationToken token)
    {
        var validConfigs = agentConfigs.Where(a => a.ChildExec != null).ToList();
        if (validConfigs.Count == 0)
            return;

        processor.AddLogByKey(LangKeys.StartingAgent, (Avalonia.Media.IBrush?)null);

        foreach (var agentConfig in validConfigs)
        {
            token.ThrowIfCancellationRequested();
            var ctx = new AgentContext { Config = agentConfig };
            session.Register(ctx);

            try
            {
                await StartSingleAgentAsync(ctx, tasker, agentConfig, instanceConfig, processor, session, token);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                throw new InvalidOperationException(
                    $"Agent '{agentConfig.ChildExec}' failed to start: {ex.Message}", ex);
            }
        }
    }

    private static async Task StartSingleAgentAsync(
        AgentContext ctx,
        MaaTasker tasker,
        MaaInterface.MaaInterfaceAgent agentConfig,
        InstanceConfiguration instanceConfig,
        MaaProcessor processor,
        AgentSession<AgentContext> session,
        CancellationToken token)
    {
        var identifier = ResolveIdentifier(agentConfig.Identifier, processor.InstanceId);
        LoggerHelper.Info($"Agent 标识符：{identifier}");

        void ConfigureClient(bool recreating)
        {
            var client = CreateAgentClient(tasker, instanceConfig, identifier,
                retryOnFirstArgumentException: recreating,
                hasPreviousAgentClient: session.HasCreatedClient,
                onCreated: session.MarkClientCreated);
            ctx.Client = client;
            client.Releasing += (_, _) =>
            {
                if (ReferenceEquals(ctx.Client, client))
                    processor.OnAgentUnavailable(ctx);
            };
        }

        ConfigureClient(recreating: false);

        if (!Directory.Exists(AppPaths.DataRoot))
            Directory.CreateDirectory(AppPaths.DataRoot);

        var program = MaaInterface.ReplacePlaceholder(agentConfig.ChildExec, AppPaths.DataRoot, true);
        if (IsPathLike(program))
            program = Path.GetFullPath(program, AppPaths.DataRoot);

        var rawArgs = agentConfig.ChildArgs ?? [];
        var platformArgs = MaaInterface.ReplacePlaceholder(rawArgs, AppPaths.DataRoot, true)
            .Select(arg =>
            {
                if (IsPathLike(arg))
                {
                    try { return Path.GetFullPath(arg, AppPaths.DataRoot); }
                    catch (Exception) { return arg; }
                }
                return arg;
            })
            .ToList();

        var timeout = agentConfig.Timeout is > 0
            ? (long)TimeSpan.FromSeconds(agentConfig.Timeout.Value).TotalMilliseconds
            : -1L;
        if (PlatformAgentFactory.Start != null)
        {
            // Android observes platform startup events between connection attempts.
            if (timeout > 0 || OperatingSystem.IsAndroid())
                ctx.Client!.SetTimeout(timeout > 0 ? timeout : 1000);

            await StartPlatformAgentAsync(
                ctx,
                tasker,
                program,
                platformArgs,
                processor,
                token);
            return;
        }

        if (OperatingSystem.IsAndroid())
        {
            throw new PlatformNotSupportedException(
                "This Android APK does not contain a platform Agent runtime. "
                + "Build the resource APK with the python-for-android AAR enabled in workflows/install.yml.");
        }

        var replacedArgs = platformArgs.Select(ConvertPath).ToList();

        var executablePath = program;

        // Bare executable names (for example, "python") are resolved through PATH
        // by Process.Start. Validate only explicit filesystem paths here.
        if (string.IsNullOrWhiteSpace(executablePath)
            || (HasExplicitPath(executablePath) && !File.Exists(executablePath)))
        {
            var errorMsg = LangKeys.AgentExecutableNotFound.ToLocalizationFormatted(false, executablePath);
            throw new FileNotFoundException(errorMsg, executablePath);
        }

        var isPythonProcess = IsPythonProcess(program, executablePath, replacedArgs);
        var shouldAddUnbufferedFlag = isPythonProcess
            && replacedArgs.Any(arg => arg.EndsWith(".py", StringComparison.OrdinalIgnoreCase))
            && !replacedArgs.Any(arg => string.Equals(arg, "-u", StringComparison.OrdinalIgnoreCase));

        var childArguments = $"{(shouldAddUnbufferedFlag ? "-u " : "")}{string.Join(" ", replacedArgs)}";
        var startInfo = new ProcessStartInfo
        {
            FileName = executablePath,
            WorkingDirectory = AppPaths.DataRoot,
            UseShellExecute = false,
            RedirectStandardError = true,
            RedirectStandardOutput = true,
            StandardErrorEncoding = Encoding.UTF8,
            StandardOutputEncoding = Encoding.UTF8,
            WindowStyle = ProcessWindowStyle.Hidden,
            CreateNoWindow = true
        };

        startInfo.Environment["MFA_INSTANCE_ID"] = processor.InstanceId;
        startInfo.Environment["MFA_INSTANCE_NAME"] =
            MaaProcessorManager.Instance.GetInstanceName(processor.InstanceId) ?? string.Empty;
        ApplyChildProcessEncodingEnvironmentVariables(startInfo, isPythonProcess);
        ApplyPiEnvironmentVariables(startInfo, processor);

        const int maxRetries = 3;
        SEHException? lastException = null;
        for (var attempt = 1; attempt <= maxRetries; attempt++)
        {
            token.ThrowIfCancellationRequested();
            if (attempt > 1)
            {
                LoggerHelper.Info($"Agent LinkStart 重试：第 {attempt}/{maxRetries} 次。");
                processor.AddLog(LangKeys.AgentConnectionRetry.ToLocalizationFormatted(false, $"{attempt}/{maxRetries}"),
                    Avalonia.Media.Brushes.Orange, changeColor: false);
                await Task.Delay(1000 * (attempt - 1), token);

                var recreateClient = lastException != null;
                if (!KillSingleAgent(ctx, disposeClient: recreateClient))
                    throw new InvalidOperationException("旧 Agent 进程仍未退出，已中止 Agent 重试。");
                if (recreateClient)
                    ConfigureClient(recreating: true);
            }

            token.ThrowIfCancellationRequested();
            var client = ctx.Client!;
            // The binding's interrupted handshake can leave its timeout at zero.
            client.SetTimeout(timeout);
            var socketId = client.Id;
            startInfo.Arguments = $"{childArguments} {socketId}";
            LoggerHelper.Info($"Agent 启动命令：{program} {startInfo.Arguments} "
                + $"socket_id={socketId} instance_id={startInfo.Environment["MFA_INSTANCE_ID"]} instance_name={startInfo.Environment["MFA_INSTANCE_NAME"]}");

            var process = StartProcess(ctx, startInfo, processor);
            lastException = null;
            try
            {
                var connected = await client.LinkStartUnlessProcessExit(process, token);
                token.ThrowIfCancellationRequested();
                if (connected && !process.HasExited)
                    return;

                if (process.HasExited)
                    LoggerHelper.Warning($"Agent 进程退出码：{process.ExitCode}");
            }
            catch (SEHException ex)
            {
                lastException = ex;
                LoggerHelper.Warning($"Agent LinkStart 发生 SEHException（第 {attempt} 次）：{ex.Message}");
            }
        }

        token.ThrowIfCancellationRequested();
        throw new InvalidOperationException(lastException?.Message ?? "Failed to LinkStart agentClient!", lastException);
    }

    private static Process StartProcess(AgentContext ctx, ProcessStartInfo startInfo, MaaProcessor processor)
    {
        Process process;
        try
        {
            process = Process.Start(startInfo) ?? throw new InvalidOperationException("Agent 启动失败。");
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode is 2 or 3)
        {
            var errorMsg = LangKeys.AgentExecutableNotFound.ToLocalizationFormatted(false, startInfo.FileName);
            throw new FileNotFoundException(errorMsg, startInfo.FileName, ex);
        }

        ctx.Process = process;
        ctx.Stopping = false;
        BindProcessLifetime(ctx);

        var stdout = process.StandardOutput.BaseStream;
        var stderr = process.StandardError.BaseStream;
        var readToken = ResetReadCancellation(ctx).Token;
        _ = TaskManager.RunTaskAsync(() => ReadProcessStreamAsync(stdout,
            line => HandleOutputLine(line, processor, "Stdout"), readToken), token: readToken, noMessage: true);
        _ = TaskManager.RunTaskAsync(() => ReadProcessStreamAsync(stderr,
            line => HandleOutputLine(line, processor, "StdErr"), readToken), token: readToken, noMessage: true);

        process.Exited += (_, _) =>
        {
            if (ctx.Stopping || !ReferenceEquals(ctx.Process, process))
                return;

            LoggerHelper.Info("Agent 进程已退出。");
            processor.OnAgentUnavailable(ctx, process);
        };
        process.EnableRaisingEvents = true;
        return process;
    }

    private static async Task StartPlatformAgentAsync(
        AgentContext ctx,
        MaaTasker tasker,
        string program,
        IReadOnlyList<string> arguments,
        MaaProcessor processor,
        CancellationToken token)
    {
        var client = ctx.Client
            ?? throw new InvalidOperationException("Agent client was not created before platform startup.");
        var launcher = PlatformAgentFactory.Start
            ?? throw new PlatformNotSupportedException("The platform Agent launcher is unavailable.");

        var request = new PlatformAgentStartRequest(
            client.Id,
            program,
            arguments,
            AppPaths.DataRoot,
            processor.InstanceId,
            MaaProcessorManager.Instance.GetInstanceName(processor.InstanceId) ?? string.Empty,
            line => HandleOutputLine(line, processor, "Stdout"));

        ctx.PlatformSession = launcher(request)
            ?? throw new InvalidOperationException("The platform Agent launcher did not create a session.");

        LoggerHelper.Info(
            $"Platform Agent started: program={program}, socket_id={client.Id}, instance_id={processor.InstanceId}");

        // A python-for-android service first unpacks its private Python bundle in another
        // Android process. Keep attempting the native Agent connection while that happens.
        const int maxAttempts = 30;
        Exception? lastException = null;
        for (var attempt = 1; attempt <= maxAttempts; attempt++)
        {
            token.ThrowIfCancellationRequested();
            ThrowIfPlatformAgentStartupFailed(ctx.PlatformSession);
            try
            {
                var connected = PlatformAgentFactory.LinkStart?.Invoke(client)
                                ?? client.LinkStart();
                token.ThrowIfCancellationRequested();
                if (connected)
                {
                    if (ctx.PlatformSession is IPlatformAgentStartupStatus startupStatus)
                        startupStatus.CompleteStartup();
                    // Complete the bindings only after StartUpResponse has been
                    // consumed. This preserves normal Agent event forwarding while
                    // preventing Android preview events from racing the handshake.
                    // On Android the Agent client is created from Resource and its
                    // custom action/recognition callbacks already receive the native
                    // MaaContext for reverse calls. Registering Tasker additionally
                    // installs synchronous Tasker/Context event sinks. Those sinks
                    // can block MaaFramework inside Node.Action.Starting and prevent
                    // the controller action from ever running. Desktop keeps its
                    // established event-forwarding behavior.
                    if (!OperatingSystem.IsAndroid())
                        client.Tasker = tasker;
                    // Android's virtual-display preview continuously captures frames.
                    // Registering the controller sink forwards two Agent messages for
                    // every preview frame and can starve the request/response channel.
                    // Tasker reverse requests can still expose the bound controller, so
                    // the Android Agent keeps full context/controller functionality
                    // without forwarding this high-frequency event stream.
                    if (!OperatingSystem.IsAndroid())
                        client.Controller = tasker.Controller;
                    processor.AddLog(
                        "python-for-android Agent 已连接",
                        (Avalonia.Media.IBrush?)null);
                    LoggerHelper.Info("python-for-android Agent connected successfully.");
                    return;
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                ThrowIfPlatformAgentStartupFailed(ctx.PlatformSession);
                lastException = ex;
                LoggerHelper.Warning(
                    $"Platform Agent connection attempt {attempt}/{maxAttempts} failed: {ex.Message}");
            }

            if (attempt < maxAttempts)
                await Task.Delay(TimeSpan.FromSeconds(1), token);
        }

        throw new InvalidOperationException(
            lastException?.Message ?? "The platform Agent did not connect within 30 seconds.",
            lastException);
    }

    private static void ThrowIfPlatformAgentStartupFailed(IPlatformAgentSession? session)
    {
        if (session is IPlatformAgentStartupStatus { StartupFailure: { } failure })
            throw new InvalidOperationException($"Android Python Agent startup failed: {failure}");
    }

    internal static void ApplyPiEnvironmentVariables(ProcessStartInfo startInfo, MaaProcessor processor)
    {
        SetEnvironmentVariable(startInfo, "PI_INTERFACE_VERSION", PiInterfaceVersion);
        SetEnvironmentVariable(startInfo, "PI_USER_DATA_DIR", Path.GetFullPath(AppPaths.DataRoot));
        SetEnvironmentVariable(startInfo, "PI_CLIENT_NAME", PiClientName);
        SetEnvironmentVariable(startInfo, "PI_CLIENT_VERSION", RootViewModel.Version);
        SetEnvironmentVariable(startInfo, "PI_CLIENT_LANGUAGE", NormalizePiLanguageCode(LanguageHelper.CurrentLanguage));
        SetEnvironmentVariable(startInfo, "PI_CLIENT_MAAFW_VERSION", GetPiClientMaaFwVersion());
        SetEnvironmentVariable(startInfo, "PI_VERSION", MaaProcessor.Interface?.Version);

        var viewModel = processor.ViewModel;
        SetEnvironmentVariable(startInfo, "PI_CONTROLLER", BuildControllerSnapshotJson(viewModel));
        SetEnvironmentVariable(startInfo, "PI_RESOURCE", BuildResourceSnapshotJson(viewModel));
    }

    private static void SetEnvironmentVariable(ProcessStartInfo startInfo, string key, string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return;

        startInfo.Environment[key] = value;
    }

    private static void ApplyChildProcessEncodingEnvironmentVariables(ProcessStartInfo startInfo, bool isPythonProcess)
    {
        if (!OperatingSystem.IsWindows())
        {
            SetEnvironmentVariable(startInfo, "LANG", "C.UTF-8");
            SetEnvironmentVariable(startInfo, "LC_ALL", "C.UTF-8");
        }

        if (!isPythonProcess)
            return;

        // Force Python and pip to emit UTF-8 regardless of the host system locale.
        SetEnvironmentVariable(startInfo, "PYTHONIOENCODING", "utf-8");
        SetEnvironmentVariable(startInfo, "PYTHONUTF8", "1");
    }

    private static bool IsPythonProcess(string? program, string executablePath, IReadOnlyCollection<string> args)
    {
        if (!string.IsNullOrWhiteSpace(program)
            && program.Contains("python", StringComparison.OrdinalIgnoreCase))
            return true;

        if (!string.IsNullOrWhiteSpace(executablePath)
            && Path.GetFileName(executablePath).Contains("python", StringComparison.OrdinalIgnoreCase))
            return true;

        return args.Any(arg => arg.EndsWith(".py", StringComparison.OrdinalIgnoreCase));
    }

    private static string NormalizePiLanguageCode(string? language)
    {
        if (string.IsNullOrWhiteSpace(language))
            return string.Empty;

        return language.Replace('-', '_').ToLowerInvariant();
    }

    private static string GetPiClientMaaFwVersion()
    {
        try
        {
            return NativeBindingContext.LibraryVersion ?? string.Empty;
        }
        catch (Exception ex)
        {
            LoggerHelper.Warning($"读取 MaaFramework 版本失败：{ex.Message}");
            return string.Empty;
        }
    }

    private static string? BuildControllerSnapshotJson(TaskQueueViewModel? viewModel)
    {
        var controller = viewModel?.SelectedController;
        if (controller == null)
            return null;

        var snapshot = JObject.FromObject(controller, JsonSerializer.CreateDefault(CompactJsonSettings));
        ApplyLocalizedUiFields(snapshot, controller.Label, controller.Name, controller.Description);
        return snapshot.ToString(Formatting.None);
    }

    private static string? BuildResourceSnapshotJson(TaskQueueViewModel? viewModel)
    {
        var resource = viewModel?.CurrentResources.FirstOrDefault(r =>
            string.Equals(r.Name, viewModel.CurrentResource, StringComparison.Ordinal));
        if (resource == null)
            return null;

        var snapshot = JObject.FromObject(resource, JsonSerializer.CreateDefault(CompactJsonSettings));
        ApplyLocalizedUiFields(snapshot, resource.Label, resource.Name, resource.Description);
        return snapshot.ToString(Formatting.None);
    }

    private static void ApplyLocalizedUiFields(JObject snapshot, string? label, string? fallbackName, string? description)
    {
        var finalLabel = LanguageHelper.GetLocalizedDisplayName(label, fallbackName ?? string.Empty);
        if (!string.IsNullOrWhiteSpace(finalLabel))
            snapshot["label"] = finalLabel;

        var finalDescription = ResolveLocalizedDescription(description);
        if (!string.IsNullOrWhiteSpace(finalDescription))
            snapshot["description"] = finalDescription;
        else
            snapshot.Remove("description");
    }

    private static string ResolveLocalizedDescription(string? description)
    {
        if (string.IsNullOrWhiteSpace(description))
            return string.Empty;

        try
        {
            return LanguageHelper.GetLocalizedString(description.ResolveContentAsync().GetAwaiter().GetResult());
        }
        catch (Exception ex)
        {
            LoggerHelper.Warning($"解析 Agent 环境变量描述文本失败：{ex.Message}");
            return string.Empty;
        }
    }

    public static bool KillAllAgents(List<AgentContext> contexts)
    {
        lock (contexts)
        {
            contexts.RemoveAll(StopAgent);
            return contexts.Count == 0;
        }
    }

    internal static bool StopAgent(AgentContext context) => KillSingleAgent(context, disposeClient: true);

    private static bool KillSingleAgent(AgentContext ctx, bool disposeClient)
    {
        ctx.Stopping = true;
        var client = ctx.Client;
        var clientStopped = true;
        if (client != null)
        {
            try
            {
                if (!client.IsStateless && !client.IsInvalid)
                {
                    clientStopped = PlatformAgentFactory.LinkStop?.Invoke(client) ?? client.LinkStop();
                    if (!clientStopped)
                        LoggerHelper.Warning("AgentClient LinkStop 未成功。");
                }
            }
            catch (Exception ex)
            {
                clientStopped = false;
                LoggerHelper.Warning($"断开 AgentClient 连接失败：{ex.Message}");
            }
        }

        var stoppedProcess = StopProcess(ctx);
        if (ctx.PlatformSession is { } session)
        {
            ctx.PlatformSession = null;
            try
            {
                session.Dispose();
                LoggerHelper.Info("Platform Agent service stopped.");
            }
            catch (Exception ex)
            {
                LoggerHelper.Warning($"Failed to stop the platform Agent service: {ex.Message}");
                // The handle has already been consumed. A later process retry cannot
                // confirm this platform service stopped, nor may we dispose it twice.
                ctx.PlatformStopFailed = true;
            }
        }

        if ((disposeClient || ctx.PlatformStopFailed) && clientStopped)
        {
            ctx.Client = null;
            TryDispose(client, "AgentClient");
        }
        return stoppedProcess && clientStopped && !ctx.PlatformStopFailed;
    }

    private static bool StopProcess(AgentContext ctx)
    {
        try { StopReadStreams(ctx); }
        catch (Exception ex) { LoggerHelper.Warning($"停止读取 Agent 输出失败：{ex.Message}"); }

        var process = ctx.Process;
        var exited = process == null;
        if (process != null)
        {
            try
            {
                if (!process.HasExited)
                    process.Kill(entireProcessTree: true);
                exited = process.WaitForExit(5000);
            }
            catch (Exception ex)
            {
                LoggerHelper.Warning($"终止 Agent 进程失败：{ex.Message}");
            }
        }

        try { DisposeJob(ctx); }
        catch (Exception ex) { LoggerHelper.Warning($"关闭 Agent Job Object 失败：{ex.Message}"); }

        if (process == null)
            return true;

        if (!exited)
        {
            try
            {
                // Closing the Windows Job Object can terminate the process tree.
                exited = process.WaitForExit(OperatingSystem.IsWindows() ? 1000 : 0);
            }
            catch (Exception ex)
            {
                LoggerHelper.Warning($"再次确认 Agent 进程退出状态失败：{ex.Message}");
            }
        }

        if (!exited)
        {
            LoggerHelper.Warning("未能确认 Agent 进程退出，将保留进程以便再次清理。");
            return false;
        }

        ctx.Process = null;
        TryDispose(process, "Agent 进程对象");
        return true;
    }

    /// <summary>
    /// 停止所有 Agent 的输出流读取
    /// </summary>
    public static void StopAllReadStreams(List<AgentContext> contexts)
    {
        foreach (var ctx in contexts)
            StopReadStreams(ctx);
    }

    /// <summary>
    /// 检查是否有任何 Agent 配置需要启动
    /// </summary>
    public static bool HasAgentConfigs(List<MaaInterface.MaaInterfaceAgent>? agents)
    {
        return agents is { Count: > 0 } && agents.Any(a => a.ChildExec != null);
    }

    #region 内部辅助方法

    private static CancellationTokenSource ResetReadCancellation(AgentContext ctx)
    {
        lock (ctx.ReadLock)
        {
            ctx.ReadCancellationTokenSource?.Cancel();
            ctx.ReadCancellationTokenSource?.Dispose();
            ctx.ReadCancellationTokenSource = new CancellationTokenSource();
            return ctx.ReadCancellationTokenSource;
        }
    }

    private static void StopReadStreams(AgentContext ctx)
    {
        lock (ctx.ReadLock)
        {
            if (ctx.ReadCancellationTokenSource == null) return;
            ctx.ReadCancellationTokenSource.Cancel();
            ctx.ReadCancellationTokenSource.Dispose();
            ctx.ReadCancellationTokenSource = null;
        }
    }

    private static void HandleOutputLine(string? line, MaaProcessor processor, string streamKind)
    {
        if (string.IsNullOrEmpty(line)) return;

        var outData = line;
        try { outData = Regex.Replace(outData, @"\x1B\[[0-9;]*[a-zA-Z]", ""); }
        catch (Exception) { }
        outData = DecodeUnicodeEscapes(outData);

        // Some Agent implementations prefix MFA's severity protocol with '*'
        // (for example "*info: message"). Accept that established form while
        // preserving the existing desktop-compatible "info: message" syntax.
        if (outData.StartsWith('*')
            && outData.Length > 1
            && MaaProcessor.CheckShouldLog(outData[1..]))
        {
            outData = outData[1..];
        }

        DispatcherHelper.PostOnMainThread(() =>
        {
            if (MaaProcessor.CheckShouldLog(outData))
                processor.AddLog(outData, (Avalonia.Media.IBrush?)null, useMarkdown: true);
            else
            {
                using var _ = PushAgentLogContext(processor, streamKind);
                LoggerHelper.Info(outData);
            }
        });
    }

    private static string ConvertPath(string path)
    {
        if (Path.Exists(path) && !path.Contains("\""))
            return $"\"{path}\"";
        return path;
    }

    private static bool IsPathLike(string? input)
    {
        if (string.IsNullOrEmpty(input)) return false;
        bool hasPathSeparator = input.Contains(Path.DirectorySeparatorChar) || input.Contains(Path.AltDirectorySeparatorChar);
        bool isAbsolutePath = Path.IsPathRooted(input);
        bool isRelativePath = input.StartsWith("./") || input.StartsWith("../") || (hasPathSeparator && !input.StartsWith("-"));
        bool hasFileExtension = Path.HasExtension(input) && !input.StartsWith("-");
        return hasPathSeparator || isAbsolutePath || isRelativePath || hasFileExtension;
    }

    private static bool HasExplicitPath(string? input)
    {
        if (string.IsNullOrWhiteSpace(input))
            return false;

        return Path.IsPathRooted(input)
               || input.Contains(Path.DirectorySeparatorChar)
               || input.Contains(Path.AltDirectorySeparatorChar)
               || input.StartsWith("./", StringComparison.Ordinal)
               || input.StartsWith("../", StringComparison.Ordinal);
    }

    internal static void DisposeStoppedTasker(MaaTasker maaTasker)
    {
        if (ReferenceEquals(maaTasker, MaaTasker.Null))
            return;

        var disposeOptions = maaTasker.DisposeOptions;
        MaaController? controller = null;
        MaaResource? resource = null;
        try { controller = maaTasker.Controller; }
        catch (Exception ex) { LoggerHelper.Warning($"读取 MaaTasker Controller 失败：{ex.Message}"); }
        try { resource = maaTasker.Resource; }
        catch (Exception ex) { LoggerHelper.Warning($"读取 MaaTasker Resource 失败：{ex.Message}"); }

        try
        {
            // Release owned handles independently of the tasker's Releasing callbacks.
            maaTasker.DisposeOptions = DisposeOptions.None;
            TryDispose(maaTasker, "MaaTasker");
        }
        finally
        {
            if (disposeOptions.HasFlag(DisposeOptions.Controller) && !ReferenceEquals(controller, MaaController.Null))
                TryDispose(controller, "MaaController");
            if (disposeOptions.HasFlag(DisposeOptions.Resource) && !ReferenceEquals(resource, MaaResource.Null))
                TryDispose(resource, "MaaResource");
        }
    }

    internal static void TryDispose(IDisposable? disposable, string name)
    {
        try { disposable?.Dispose(); }
        catch (Exception ex) { LoggerHelper.Warning($"释放 {name} 失败：{ex.Message}"); }
    }

    #endregion

    #region 进程生命周期绑定 (Windows)

    private static void BindProcessLifetime(AgentContext ctx)
    {
        if (!OperatingSystem.IsWindows()) return;
        TryBindProcessToJob(ctx);
    }

    private static void DisposeJob(AgentContext ctx)
    {
        if (!OperatingSystem.IsWindows()) return;
        lock (ctx.JobLock)
        {
            if (ctx.JobHandle == null) return;
            ctx.JobHandle.Dispose();
            ctx.JobHandle = null;
        }
    }

    [SupportedOSPlatform("windows")]
    private static void TryBindProcessToJob(AgentContext ctx)
    {
        if (ctx.Process == null) return;

        lock (ctx.JobLock)
        {
            if (ctx.JobHandle == null || ctx.JobHandle.IsInvalid)
            {
                ctx.JobHandle = CreateJobObject(IntPtr.Zero, null);
                if (ctx.JobHandle == null || ctx.JobHandle.IsInvalid)
                {
                    LoggerHelper.Warning($"CreateJobObject 失败：{Marshal.GetLastWin32Error()}");
                    ctx.JobHandle = null;
                    return;
                }

                var info = new JOBOBJECT_EXTENDED_LIMIT_INFORMATION
                {
                    BasicLimitInformation = new JOBOBJECT_BASIC_LIMIT_INFORMATION
                    {
                        LimitFlags = JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE
                    }
                };

                if (!SetInformationJobObject(ctx.JobHandle, JOBOBJECTINFOCLASS.JobObjectExtendedLimitInformation,
                        ref info, (uint)Marshal.SizeOf<JOBOBJECT_EXTENDED_LIMIT_INFORMATION>()))
                {
                    LoggerHelper.Warning($"SetInformationJobObject 失败：{Marshal.GetLastWin32Error()}");
                    ctx.JobHandle.Dispose();
                    ctx.JobHandle = null;
                    return;
                }
            }

            if (!AssignProcessToJobObject(ctx.JobHandle, ctx.Process.Handle))
                LoggerHelper.Warning($"AssignProcessToJobObject 失败：{Marshal.GetLastWin32Error()}");
        }
    }

    #endregion

    #region 流读取

    private static readonly Encoding Utf8Strict = new UTF8Encoding(false, true);
    private static readonly Regex UnicodeSurrogatePairRegex = new(
        @"\\u([dD][89abAB][0-9a-fA-F]{2})\\u([dD][cdefCDEF][0-9a-fA-F]{2})",
        RegexOptions.Compiled);
    private static readonly Regex UnicodeEscapeRegex = new(
        @"\\u([0-9a-fA-F]{4})",
        RegexOptions.Compiled);
    private static readonly Lazy<Encoding> GbkEncoding = new(() =>
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        return Encoding.GetEncoding(936);
    });
    private static readonly Lazy<Encoding> Gb18030Encoding = new(() =>
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        return Encoding.GetEncoding(54936);
    });
    private static readonly Lazy<Encoding> Big5Encoding = new(() =>
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        return Encoding.GetEncoding(950);
    });

    private static string DecodeProcessLine(byte[] buffer)
    {
        try { return Utf8Strict.GetString(buffer); }
        catch (DecoderFallbackException) { }
        try { return Gb18030Encoding.Value.GetString(buffer); }
        catch (DecoderFallbackException) { }
        try { return GbkEncoding.Value.GetString(buffer); }
        catch (DecoderFallbackException) { }
        return Big5Encoding.Value.GetString(buffer);
    }

    private static string DecodeUnicodeEscapes(string text)
    {
        if (string.IsNullOrEmpty(text) || text.IndexOf(@"\u", StringComparison.OrdinalIgnoreCase) < 0)
            return text;

        try
        {
            var decoded = UnicodeSurrogatePairRegex.Replace(text, match =>
            {
                var high = Convert.ToInt32(match.Groups[1].Value, 16);
                var low = Convert.ToInt32(match.Groups[2].Value, 16);
                return char.ConvertFromUtf32(char.ConvertToUtf32((char)high, (char)low));
            });

            return UnicodeEscapeRegex.Replace(decoded, match =>
            {
                var codePoint = Convert.ToInt32(match.Groups[1].Value, 16);
                return ((char)codePoint).ToString();
            });
        }
        catch (Exception ex)
        {
            LoggerHelper.Warning($"解码 Agent Unicode 转义失败：{ex.Message}");
            return text;
        }
    }

    internal static async Task ReadProcessStreamAsync(Stream stream, Action<string> onLine, CancellationToken token)
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        var readBuffer = new byte[4096];
        var lineBuffer = new List<byte>();

        while (!token.IsCancellationRequested)
        {
            int bytesRead;
            try { bytesRead = await stream.ReadAsync(readBuffer.AsMemory(0, readBuffer.Length), token); }
            catch (OperationCanceledException) { break; }
            if (bytesRead <= 0) break;

            for (int i = 0; i < bytesRead; i++)
            {
                var value = readBuffer[i];
                if (value == (byte)'\n')
                {
                    if (lineBuffer.Count > 0 && lineBuffer[^1] == (byte)'\r')
                        lineBuffer.RemoveAt(lineBuffer.Count - 1);
                    onLine(lineBuffer.Count > 0 ? DecodeProcessLine(lineBuffer.ToArray()) : string.Empty);
                    lineBuffer.Clear();
                }
                else
                {
                    lineBuffer.Add(value);
                }
            }
        }

        if (lineBuffer.Count > 0)
            onLine(DecodeProcessLine(lineBuffer.ToArray()));
    }

    #endregion

    #region Windows P/Invoke

    [SupportedOSPlatform("windows")]
    private enum JOBOBJECTINFOCLASS
    {
        JobObjectExtendedLimitInformation = 9
    }

    [SupportedOSPlatform("windows")]
    [StructLayout(LayoutKind.Sequential)]
    private struct IO_COUNTERS
    {
        public ulong ReadOperationCount, WriteOperationCount, OtherOperationCount;
        public ulong ReadTransferCount, WriteTransferCount, OtherTransferCount;
    }

    [SupportedOSPlatform("windows")]
    [StructLayout(LayoutKind.Sequential)]
    private struct JOBOBJECT_BASIC_LIMIT_INFORMATION
    {
        public long PerProcessUserTimeLimit, PerJobUserTimeLimit;
        public uint LimitFlags;
        public UIntPtr MinimumWorkingSetSize, MaximumWorkingSetSize;
        public uint ActiveProcessLimit;
        public UIntPtr Affinity;
        public uint PriorityClass, SchedulingClass;
    }

    [SupportedOSPlatform("windows")]
    [StructLayout(LayoutKind.Sequential)]
    private struct JOBOBJECT_EXTENDED_LIMIT_INFORMATION
    {
        public JOBOBJECT_BASIC_LIMIT_INFORMATION BasicLimitInformation;
        public IO_COUNTERS IoInfo;
        public UIntPtr ProcessMemoryLimit, JobMemoryLimit, PeakProcessMemoryUsed, PeakJobMemoryUsed;
    }

    [SupportedOSPlatform("windows")] private const uint JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE = 0x2000;

    [SupportedOSPlatform("windows")]
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern AgentContext.SafeJobHandle CreateJobObject(IntPtr lpJobAttributes, string? lpName);

    [SupportedOSPlatform("windows")]
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetInformationJobObject(AgentContext.SafeJobHandle hJob,
        JOBOBJECTINFOCLASS infoClass,
        ref JOBOBJECT_EXTENDED_LIMIT_INFORMATION info,
        uint cbJobObjectInfoLength);

    [SupportedOSPlatform("windows")]
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool AssignProcessToJobObject(AgentContext.SafeJobHandle hJob, IntPtr hProcess);

    [SupportedOSPlatform("windows")]
    [DllImport("kernel32.dll", SetLastError = true)]
    internal static extern bool CloseHandle(IntPtr hObject);

    #endregion
}
