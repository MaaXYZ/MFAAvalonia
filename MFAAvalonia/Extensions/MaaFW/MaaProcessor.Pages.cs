using System;
using System.Diagnostics;
using System.Text.Json;
using System.Threading.Tasks;
using MaaFramework.Binding;
using MaaFramework.Binding.Buffers;
using MFAAvalonia.Extensions.MfaUI;

namespace MFAAvalonia.Extensions.MaaFW;

public partial class MaaProcessor
{
    private long _pageRun;
    private Sessions.MainTaskerSession<MaaTasker>? _pageSession;
    private Task<bool>? _pageStop;

    internal object? PageTaskerSnapshot()
    {
        var tasker = MaaTasker;
        if (tasker == null) return null;
        using var lease = _screenshots.Acquire(tasker);
        if (lease == null || tasker != MaaTasker) return null;
        return new { id = PageTasks.Id(tasker), instanceId = InstanceId, initialized = tasker.IsInitialized,
            running = tasker.IsRunning, stopping = tasker.IsStopping, connected = IsMainControllerConnected() };
    }

    // The same gate as native queue runs, and a reader lease so disconnect cannot dispose a running job.
    internal Task<object> RunPageNode(MaaTasker expected, string name, bool recognition)
    {
        lock (_commandThreadLock)
        {
            var session = _mainSession;
            if (session?.Tasker != expected || _isClosed || IsConnecting || !TryBeginTaskRun(out var runId))
                throw new PageError("busy");
            _pageRun = runId;
            _pageSession = session;
            return Task.Run<object>(async () =>
            {
                var watch = Stopwatch.StartNew();
                var status = "failed";
                try
                {
                    using var lease = _screenshots.Acquire(expected);
                    if (lease == null || MaaTasker != expected || !IsMainControllerConnected()) throw new PageError("disconnected");
                    if (!expected.Resource.GetNodeData(name, out var json)) throw new PageError("unknown_node");
                    using var image = recognition ? GetImage(expected.Controller) : null;
                    MaaTaskJob job;
                    // A concurrent disconnect can already hold this lock while draining our reader.
                    if (!_mainTaskerInitLock.TryEnter()) throw new PageError("busy");
                    try
                    {
                        if (MaaTasker != expected || _pageStop != null || _isClosed) return false;
                        if (recognition)
                        {
                            if (image == null) throw new PageError("capture_failed");
                            using var node = JsonDocument.Parse(json);
                            var reco = node.RootElement.GetProperty("recognition");
                            job = expected.AppendRecognition(reco.GetProperty("type").GetString()!, reco.GetProperty("param").GetRawText(), image);
                        }
                        else job = expected.AppendTask(name, "{}");
                    }
                    finally { _mainTaskerInitLock.Exit(); }
                    var result = job.Wait();
                    if (!recognition)
                    {
                        if (result == MaaJobStatus.Succeeded) status = "succeeded";
                        return result == MaaJobStatus.Succeeded;
                    }
                    using var box = new MaaRectBuffer();
                    using var raw = new MaaImageBuffer();
                    using var draws = new MaaImageListBuffer();
                    if (!expected.GetTaskDetail(job.Id, out _, out var ids, out _) || ids.Length != 1 ||
                        !expected.GetNodeDetail(ids[0], out _, out var recoId, out _, out _) ||
                        !expected.GetRecognitionDetail(recoId, out _, out var algorithm, out var hit, box, out var detail, raw, draws))
                        throw new PageError("recognition_failed");
                    return new { name, algorithm, hit, box = new[] { box.X, box.Y, box.Width, box.Height },
                        detail = detail?.Length <= 65536 ? detail : null };
                }
                finally
                {
                    Task<bool>? stop;
                    lock (_commandThreadLock)
                    {
                        stop = _pageStop;
                        _pageSession = null;
                    }
                    try
                    {
                        if (stop != null)
                        {
                            status = "stopped";
                            await stop.ConfigureAwait(false);
                        }
                        if (!recognition) PageHistory.Record(InstanceId, name, "pipeline", status, watch.Elapsed);
                    }
                    finally
                    {
                        lock (_commandThreadLock)
                        {
                            _pageRun = 0;
                            _pageStop = null;
                        }
                        EndTaskRun(runId);
                    }
                }
            });
        }
    }
}
