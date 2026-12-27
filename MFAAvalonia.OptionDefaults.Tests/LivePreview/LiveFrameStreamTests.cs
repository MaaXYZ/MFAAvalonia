using Avalonia;
using Avalonia.Headless;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using MFAAvalonia.LivePreview;
using MFAAvalonia.Views.UserControls;
using System;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using Xunit;

namespace MFAAvalonia.OptionDefaults.Tests;

public partial class OptionControlsTests
{
    [Fact]
    public Task PreviewDemandFollowsFirstAndLastSurfaceAcrossReattachment() => Run(() =>
    {
        using var context = new OptionControlsTestContext();
        using var stream = new LiveFrameStream();
        var transitions = new System.Collections.Generic.List<bool>();
        stream.ConsumersChanged += transitions.Add;
        var card = new LiveFrameSurface { Stream = stream, IsVisible = false };
        var fullScreen = new LiveFrameSurface { Stream = stream };
        context.Show(new Avalonia.Controls.Grid { Children = { card, fullScreen } });
        card.Stream = null;
        Assert.True(stream.HasConsumers);
        Assert.Equal(new[] { true }, transitions);
        fullScreen.Stream = null;
        Assert.False(stream.HasConsumers);
        Assert.Equal(new[] { true, false }, transitions);
        card.Stream = stream;
        Assert.Equal(new[] { true, false, true }, transitions);
        context.Window.Content = null;
        Assert.False(stream.HasConsumers);
        Assert.Equal(new[] { true, false, true, false }, transitions);
    });

    [Fact]
    public Task LiveFramesKeepNewestPixelsAndReuseSurfaceUntilResize() => Run(() =>
    {
        using var stream = new LiveFrameStream();
        var generation = stream.Generation;
        var notifications = 0;
        stream.FrameAvailable += () => notifications++;
        for (byte n = 0; n < 60; n++) stream.Submit([n, 12, 13], 1, 1, 3, generation);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(1, notifications);
        stream.Present();
        var first = Assert.IsType<WriteableBitmap>(stream.Bitmap);
        Assert.Equal(new byte[] { 59, 12, 13, 255 }, ReadPixel(first, 0, 0));
        stream.Submit([7, 6, 5, 255], 1, 1, 4, generation);
        stream.Present();
        Assert.Same(first, stream.Bitmap);
        Assert.Equal(new byte[] { 7, 6, 5, 255 }, ReadPixel(first, 0, 0));
        stream.Submit([1, 2, 3, 4, 5, 6], 2, 1, 3, generation);
        stream.Present();
        Assert.NotSame(first, stream.Bitmap);
        Assert.Equal(new PixelSize(2, 1), stream.Bitmap!.PixelSize);
        Assert.Equal(new byte[] { 4, 5, 6, 255 }, ReadPixel(stream.Bitmap, 1, 0));
    });

    [Fact]
    public Task ClearingPreviewRejectsLateFramesAndInvalidData() => Run(() =>
    {
        using var stream = new LiveFrameStream();
        var generation = stream.Generation;
        stream.Submit([1, 2, 3], 1, 1, 3, generation);
        stream.Clear();
        stream.Submit([4, 5, 6], 1, 1, 3, generation);
        stream.Submit([7, 8], 1, 1, 3, stream.Generation);
        stream.Present();
        Assert.Null(stream.Bitmap);
        Assert.False(stream.HasPending);
        stream.Submit([7, 8, 9], 1, 1, 3, stream.Generation);
        stream.Present();
        Assert.NotNull(stream.Bitmap);
        stream.Dispose();
        stream.Submit([1, 2, 3], 1, 1, 3, stream.Generation);
        Assert.False(stream.HasPending);
        Assert.Null(stream.Bitmap);
    });

    [Fact]
    public Task LiveSurfacePresentsOnWindowClockAndRepaintsWithoutSourceReplacement() => Run(() =>
    {
        using var context = new OptionControlsTestContext();
        using var stream = new LiveFrameStream();
        var surface = new LiveFrameSurface { Stream = stream, IsVisible = false };
        stream.Presented += () => surface.IsVisible = stream.Bitmap != null;
        context.Show(surface);
        Assert.True(stream.HasConsumers);
        byte[] Render(byte color)
        {
            stream.Submit([color, color, color], 1, 1, 3, stream.Generation);
            Dispatcher.UIThread.RunJobs();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick(3);
            Dispatcher.UIThread.RunJobs();
            using var result = context.Window.CaptureRenderedFrame();
            Assert.NotNull(result);
            Assert.True(surface.IsVisible);
            return ReadPixel(result, result.PixelSize.Width / 2, result.PixelSize.Height / 2);
        }
        Assert.Equal(new byte[] { 24, 24, 24, 255 }, Render(24));
        var original = stream.Bitmap;
        Assert.Equal(new byte[] { 194, 194, 194, 255 }, Render(194));
        Assert.Same(original, stream.Bitmap);
        context.Window.Content = null;
        context.Window.UpdateLayout();
        Assert.False(stream.HasConsumers);
    });

    [Fact]
    public Task RotationKeepsLastGoodFrameAndClearsOldMargins() => Run(() =>
    {
        using var context = new OptionControlsTestContext();
        using var stream = new LiveFrameStream();
        var surface = new LiveFrameSurface { Stream = stream, Width = 160, Height = 160, CornerRadius = new CornerRadius(12) };
        context.Show(new Avalonia.Controls.Border { Background = Avalonia.Media.Brushes.Black, Child = surface });
        foreach (var landscape in new[] { true, false, true, false, true })
        {
            var (w, h) = landscape ? (16, 9) : (9, 16);
            var data = new byte[w * h * 3];
            for (int y = 0; y < h; y++)
                Array.Fill(data, (byte)(y < h / 2 ? 100 : 200), y * w * 3, w * 3);
            Assert.True(stream.Submit(data, w, h, 3, stream.Generation));
            Assert.False(stream.Submit([], int.MaxValue, h, 3, stream.Generation));
            Dispatcher.UIThread.RunJobs();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick(3);
            Dispatcher.UIThread.RunJobs();
            using var result = context.Window.CaptureRenderedFrame();
            Assert.NotNull(result);
            Assert.Equal(new PixelSize(w, h), stream.Bitmap!.PixelSize);
            var x = result.PixelSize.Width / 2;
            var yMid = result.PixelSize.Height / 2;
            Assert.Equal(100, ReadPixel(result, x, yMid - 24)[0]);
            Assert.Equal(200, ReadPixel(result, x, yMid + 24)[0]);
            Assert.Equal(landscape ? 0 : 100, ReadPixel(result, x, yMid - 64)[0]);
            Assert.Equal(landscape ? 200 : 0, ReadPixel(result, x - 64, yMid + 16)[0]);
            // The clip follows the fitted image when letterboxing changes axis.
            var left = x - (landscape ? 80 : 45);
            var top = yMid - (landscape ? 45 : 80);
            Assert.Equal(0, ReadPixel(result, left + 1, top + 1)[0]);
            Assert.Equal(100, ReadPixel(result, left + 12, top + 2)[0]);
            var good = stream.Bitmap;
            Assert.False(stream.Submit(data.AsSpan(1), h, w, 3, stream.Generation));
            stream.Present();
            Assert.Same(good, stream.Bitmap);
        }
    });

    [Fact]
    public Task DelayedClearCannotEraseNewPortraitFrame() => Run(() =>
    {
        using var stream = new LiveFrameStream();
        stream.Submit(new byte[6], 2, 1, 3, stream.Generation);
        stream.Present();
        Task.Run(stream.Clear).GetAwaiter().GetResult();
        stream.Submit(new byte[6], 1, 2, 3, stream.Generation);
        stream.Present();
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(new PixelSize(1, 2), stream.Bitmap!.PixelSize);
    });

    private static byte[] ReadPixel(WriteableBitmap bitmap, int x, int y)
    {
        using var framebuffer = bitmap.Lock();
        var result = new byte[4];
        Marshal.Copy(IntPtr.Add(framebuffer.Address, y * framebuffer.RowBytes + x * 4), result, 0, result.Length);
        return result;
    }
}
