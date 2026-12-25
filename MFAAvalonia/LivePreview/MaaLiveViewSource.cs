using MaaFramework.Binding;
using MFAAvalonia.Extensions.MaaFW;
using System;

namespace MFAAvalonia.LivePreview;

internal interface ILiveViewSource
{
    bool IsClosed { get; }
    MaaJobStatus? Poll(out bool ready, out bool inFlight);
    bool RecordStatus(MaaJobStatus status);
    bool IsControllerConnected();
    void ResetCapture();
    bool Submit(LiveFrameStream frames, int generation);
}

internal sealed class MaaLiveViewSource(MaaProcessor processor) : ILiveViewSource
{
    public bool IsClosed => processor.IsClosed;
    public MaaJobStatus? Poll(out bool ready, out bool inFlight) =>
        processor.PostScreencapPipelined(out ready, out inFlight);
    public bool RecordStatus(MaaJobStatus status) => processor.HandleScreencapStatus(status);
    public bool IsControllerConnected() => processor.IsMainControllerConnected();
    public void ResetCapture() => processor.ResetLiveViewTasker();

    public unsafe bool Submit(LiveFrameStream frames, int generation)
    {
        using var buffer = processor.GetLiveViewBuffer(false);
        if (buffer == null || !buffer.TryGetRawData(out var data, out var width, out var height, out _)
            || data == IntPtr.Zero || !LiveFrameStream.IsValidSize(width, height)) return false;

        var channels = buffer.Channels;
        if (channels is not (3 or 4) || !frames.HasConsumers || generation != frames.Generation) return false;
        var length = checked(width * height * channels);
        return frames.Submit(new ReadOnlySpan<byte>((void*)data, length), width, height, channels, generation);
    }
}
