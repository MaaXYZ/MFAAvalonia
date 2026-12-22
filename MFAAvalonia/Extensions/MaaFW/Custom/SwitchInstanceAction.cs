using MaaFramework.Binding;
using MaaFramework.Binding.Custom;
using MFAAvalonia.Helper;
using MFAAvalonia.Helper.ValueType;
using MFAAvalonia.ViewModels.Other;
using System;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;

namespace MFAAvalonia.Extensions.MaaFW.Custom;

/// <summary>
/// 特殊任务「切换实例」：停止当前实例任务，切换到目标实例（可为自己），重新连接模拟器并启动目标队列。
/// 目标实例通过 custom_action_param 的 target_instance 指定（实例名或 ID）。
/// </summary>
public class SwitchInstanceAction : IMaaCustomAction
{
    /// <summary>全局单飞行标志：同一时刻只允许一次切换，避免多个实例同时触发接力。</summary>
    private static int _switching;

    /// <summary>当前 action 所属实例（运行本任务的那个实例）。</summary>
    private readonly MaaProcessor _owner;

    public string Name { get; set; } = nameof(SwitchInstanceAction);

    public SwitchInstanceAction(MaaProcessor owner) => _owner = owner;

    public bool Run<T>(T context, in RunArgs args, in RunResults results) where T : IMaaContext
    {
        var acquired = false;
        try
        {
            var json = ActionParamHelper.Parse(args.ActionParam);
            var target = (string?)json["target_instance"] ?? string.Empty;

            var targetId = MaaProcessorManager.Instance.ResolveInstanceId(target);
            if (targetId == null)
            {
                Fail($"目标实例不存在：{target}");
                return false;
            }

            // 单飞行：已在切换中则拒绝本次请求。
            if (Interlocked.CompareExchange(ref _switching, 1, 0) != 0)
            {
                Fail("已有切换实例正在进行，本次请求已忽略");
                return false;
            }
            acquired = true;

            LoggerHelper.Info($"[SwitchInstanceAction] 切换实例：{_owner.InstanceId} -> {targetId}");

            // 立即请求停止当前实例（异步排队），使“切换实例”之后的本实例任务尽快终止。
            _owner.Stop(MFATask.MFATaskStatus.STOPPED);

            // 切换、重连、启动等耗时操作放到后台，避免阻塞本任务的 native 回调。
            _ = Task.Run(() => SwitchAsync(_owner, targetId));
            return true;
        }
        catch (Exception e)
        {
            if (acquired)
                Interlocked.Exchange(ref _switching, 0);
            LoggerHelper.Error($"[SwitchInstanceAction] Error: {e.Message}");
            return false;
        }
    }

    private static async Task SwitchAsync(MaaProcessor from, string targetId)
    {
        try
        {
            // 等当前实例真正停稳，避免切换后其连接/截图回调仍指向旧实例。
            if (!await WaitIdleAsync(from, MaaProcessor.TaskRunStopTimeout))
            {
                const string timeout = "[切换实例] 等待当前实例停止超时，已取消接力";
                LoggerHelper.Warning(timeout);
                from.AddLog(timeout);
                return;
            }

            var self = string.Equals(targetId, from.InstanceId, StringComparison.OrdinalIgnoreCase);
            MaaProcessor target;
            if (self)
            {
                target = from;
            }
            else
            {
                // 目标实例可能尚未被懒加载，先确保其已加载。
                // 必须先确认目标可用再释放旧实例：否则目标加载失败时当前实例已断连，
                // 又不会重新 Start，界面会停在“当前实例但未连接”的状态。
                MaaProcessorManager.Instance.EnsureInstanceLoaded(targetId);
                if (!MaaProcessorManager.Instance.TryGetInstance(targetId, out var loaded))
                {
                    LoggerHelper.Warning($"[SwitchInstanceAction] 目标实例加载失败：{targetId}");
                    return;
                }
                target = loaded;

                // 确认目标可用后再释放旧实例的 MaaTasker / MaaResource / 截图 Tasker / Agent，
                // 避免多实例接力切换时原生线程和 DirectML/ONNX 内存持续堆积。
                from.SetTasker(requireAllStopped: true);

                MaaProcessorManager.Instance.SwitchCurrent(targetId);
                DispatcherHelper.PostOnMainThread(() =>
                {
                    if (Instances.TryGetResolved<InstanceTabBarViewModel>(out var tabBar) && tabBar != null)
                        tabBar.SwitchToInstanceById(targetId);
                });
            }

            // Reserve the target run before touching its connection.
            if (!target.TryStart(reconnect: true))
            {
                LoggerHelper.Info($"[SwitchInstanceAction] 目标实例 {targetId} 未接受启动请求");
                // 接力没有发生，必须让用户在界面上看得到，否则只会表现为“切过去什么都没跑”。
                const string skipped = "[切换实例] 目标实例未接受启动请求，已取消接力";
                from.AddLog(skipped);
                target.AddLog(skipped);
            }
        }
        catch (Exception ex)
        {
            LoggerHelper.Error($"[SwitchInstanceAction] 切换失败：{ex.Message}");
            from.AddLog($"[切换实例] 接力失败：{ex.Message}");
        }
        finally
        {
            Interlocked.Exchange(ref _switching, 0);
        }
    }

    private static async Task<bool> WaitIdleAsync(MaaProcessor processor, TimeSpan timeout)
    {
        var sw = Stopwatch.StartNew();
        while (sw.Elapsed < timeout)
        {
            if (!processor.IsTaskRunActive && processor.TaskQueue.Count == 0)
                return true;
            await Task.Delay(100);
        }
        return !processor.IsTaskRunActive && processor.TaskQueue.Count == 0;
    }

    private void Fail(string message)
    {
        LoggerHelper.Error($"[SwitchInstanceAction] {message}");
        _owner.AddLog($"[切换实例] {message}");
    }
}
