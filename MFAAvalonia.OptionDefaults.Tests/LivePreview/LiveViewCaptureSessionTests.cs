using MaaFramework.Binding;
using MFAAvalonia.LivePreview;
using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Xunit;

namespace MFAAvalonia.OptionDefaults.Tests;

public partial class OptionControlsTests
{
    private sealed class PreviewSource : ILiveViewSource
    {
        public bool IsClosed { get; set; }
        public bool Connected = true;
        public bool ValidPixels;
        public MaaJobStatus? Status = MaaJobStatus.Succeeded;
        public Action? DuringPoll;
        public int Polls, Resets, Submissions, Failures;

        public MaaJobStatus? Poll(out bool ready, out bool inFlight)
        {
            Polls++;
            DuringPoll?.Invoke();
            ready = Status == MaaJobStatus.Succeeded;
            inFlight = Status == null;
            return Status;
        }

        public bool RecordStatus(MaaJobStatus status)
        {
            Failures = status == MaaJobStatus.Succeeded ? 0 : Failures + 1;
            return Failures >= 2;
        }
        public bool IsControllerConnected() => Connected;
        public void ResetCapture() => Resets++;
        public bool Submit(LiveFrameStream frames, int generation)
        {
            Submissions++;
            return ValidPixels;
        }
    }

    [Fact]
    public Task CaptureSkipsUnobservedFramesAndRejectsStaleResults() => Run(() =>
    {
        using var frames = new LiveFrameStream();
        var source = new PreviewSource();
        var notices = new List<LiveViewNotice>();
        var session = new LiveViewCaptureSession(source, frames, () => true, notices.Add);
        Assert.Equal(LiveViewPoll.Idle, session.Poll());
        Assert.Equal(0, source.Polls);
        Assert.Empty(notices);
        frames.FrameAvailable += () => { };
        source.Status = null;
        Assert.Equal(LiveViewPoll.InFlight, session.Poll());
        source.DuringPoll = frames.Clear;
        source.Status = MaaJobStatus.Succeeded;
        Assert.Equal(LiveViewPoll.Idle, session.Poll());
        Assert.Equal(0, source.Submissions);
        source.Status = MaaJobStatus.Failed;
        session.Poll();
        Assert.Equal(0, source.Failures);
    });

    [Fact]
    public Task CaptureRecoversOnlyConsecutiveFailuresAndDistinguishesDisconnect() => Run(() =>
    {
        using var frames = new LiveFrameStream();
        frames.FrameAvailable += () => { };
        var source = new PreviewSource { Status = MaaJobStatus.Invalid, ValidPixels = true };
        var notices = new List<LiveViewNotice>();
        var session = new LiveViewCaptureSession(source, frames, () => true, notices.Add);
        session.Poll();
        source.Status = MaaJobStatus.Succeeded;
        session.Poll();
        source.Status = MaaJobStatus.Failed;
        session.Poll();
        Assert.Empty(notices);
        session.Poll();
        Assert.Equal(LiveViewNotice.ResetCapture, Assert.Single(notices));
        source.Connected = false;
        session.Poll();
        Assert.Equal(LiveViewNotice.LostConnection, notices[^1]);
        Assert.Equal(1, source.Resets);
    });

    [Fact]
    public Task EmptyFrameWarningResetsOnValidPixelsAndNewGeneration() => Run(() =>
    {
        using var frames = new LiveFrameStream();
        frames.FrameAvailable += () => { };
        var source = new PreviewSource();
        var notices = new List<LiveViewNotice>();
        var session = new LiveViewCaptureSession(source, frames, () => true, notices.Add);
        for (var i = 0; i < 4; i++) session.Poll();
        frames.Clear();
        for (var i = 0; i < 4; i++) session.Poll();
        Assert.Empty(notices);
        for (var i = 0; i < 10; i++) session.Poll();
        Assert.Equal(LiveViewNotice.EmptyFrames, Assert.Single(notices));
        source.ValidPixels = true;
        session.Poll();
        source.ValidPixels = false;
        for (var i = 0; i < 5; i++) session.Poll();
        Assert.Equal(new[] { LiveViewNotice.EmptyFrames, LiveViewNotice.EmptyFrames }, notices);
    });
}
