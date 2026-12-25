using MaaFramework.Binding;
using System;

namespace MFAAvalonia.LivePreview;

internal enum LiveViewNotice { LostConnection, ResetCapture, EmptyFrames }

/// <summary>One serialized capture pipeline per instance. Only the scheduler's worker mutates counters.</summary>
internal sealed class LiveViewCaptureSession(ILiveViewSource source, LiveFrameStream frames,
    Func<bool> canCapture, Action<LiveViewNotice> notify)
{
    private const int EmptyFrameLimit = 5;
    private int _generation = -1;
    private int _emptyFrames;

    internal LiveViewPoll Poll()
    {
        if (source.IsClosed) return LiveViewPoll.Idle;
        var generation = frames.Generation;
        if (_generation != generation)
        {
            _generation = generation;
            _emptyFrames = 0;
        }
        if (!canCapture() || !frames.HasConsumers)
        {
            _emptyFrames = 0;
            return LiveViewPoll.Idle;
        }

        var status = source.Poll(out var ready, out var inFlight);
        // A disconnect or configuration change may have invalidated this native call.
        if (!IsCurrent(generation)) return LiveViewPoll.Idle;
        if (status is MaaJobStatus.Failed or MaaJobStatus.Invalid)
        {
            if (source.RecordStatus(status.Value)) Recover(generation);
        }
        else if (ready && status == MaaJobStatus.Succeeded)
        {
            source.RecordStatus(status.Value);
            var submitted = source.Submit(frames, generation);
            if (!IsCurrent(generation)) return LiveViewPoll.Idle;
            if (submitted) _emptyFrames = 0;
            else if (_emptyFrames < EmptyFrameLimit && ++_emptyFrames == EmptyFrameLimit)
                notify(LiveViewNotice.EmptyFrames);
        }
        return inFlight ? LiveViewPoll.InFlight : LiveViewPoll.Normal;
    }

    private bool IsCurrent(int generation) => !source.IsClosed && canCapture()
        && frames.HasConsumers && frames.Generation == generation;

    private void Recover(int generation)
    {
        var connected = source.IsControllerConnected();
        if (!IsCurrent(generation)) return;
        if (!connected)
        {
            notify(LiveViewNotice.LostConnection);
            return;
        }
        notify(LiveViewNotice.ResetCapture);
        source.ResetCapture();
    }
}
