using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;
using System;
using System.Buffers;
using System.Diagnostics;

namespace MFAAvalonia.LivePreview;

/// <summary>
/// One capture producer, one pending frame and a UI-owned presentation surface.
/// A slow renderer drops intermediate frames instead of accumulating latency.
/// </summary>
public sealed class LiveFrameStream : IDisposable
{
    private readonly object _gate = new();
    private byte[]? _pending;
    private PixelSize _pendingSize;
    private int _generation;
    private int _surfaceGeneration = -1;
    private bool _disposed;
    private long _fpsStart;
    private int _frames;

    internal event Action<bool>? ConsumersChanged;
    private volatile Action? _frameAvailable;

    // Subscriptions change on the UI thread. Count actual listeners, not visibility:
    // a surface waiting for its first frame is still hidden.
    internal event Action? FrameAvailable
    {
        add
        {
            Dispatcher.UIThread.VerifyAccess();
            var hadConsumers = HasConsumers;
            _frameAvailable += value;
            if (hadConsumers != HasConsumers) ConsumersChanged?.Invoke(HasConsumers);
        }
        remove
        {
            Dispatcher.UIThread.VerifyAccess();
            var hadConsumers = HasConsumers;
            _frameAvailable -= value;
            if (hadConsumers != HasConsumers) ConsumersChanged?.Invoke(HasConsumers);
        }
    }
    internal event Action? Presented;
    internal bool HasConsumers => _frameAvailable != null;
    internal bool HasPending { get { lock (_gate) return _pending != null; } }
    internal int Generation { get { lock (_gate) return _generation; } }
    internal WriteableBitmap? Bitmap { get; private set; }
    internal double Fps { get; private set; }

    // A clipboard owner may read pixels long after the next frame or disconnect.
    internal static Bitmap Snapshot(Bitmap source)
    {
        // The live surface is reused between frames. Copy its pixels on the UI thread
        // so encoding can run later without touching a changing or disposed bitmap.
        var snapshot = new WriteableBitmap(source.PixelSize, source.Dpi, PixelFormat.Bgra8888, AlphaFormat.Premul);
        try
        {
            using var buffer = snapshot.Lock();
            source.CopyPixels(buffer);
            return snapshot;
        }
        catch
        {
            snapshot.Dispose();
            throw;
        }
    }

    internal static bool IsValidSize(int width, int height) =>
        width > 0 && height > 0 && (long)width * height <= Array.MaxLength / 4;

    // Runs on the capture worker. No native pointer is retained past this call.
    internal bool Submit(ReadOnlySpan<byte> pixels, int width, int height, int channels, int generation)
    {
        if (!IsValidSize(width, height) || channels is not (3 or 4)) return false;
        var length = checked(width * height * 4);
        if (pixels.Length < length / 4 * channels) return false;
        var buffer = ArrayPool<byte>.Shared.Rent(length);
        if (channels == 4)
        {
            pixels[..length].CopyTo(buffer);
        }
        else
        {
            for (int src = 0, dst = 0; dst < length; src += 3, dst += 4)
            {
                buffer[dst] = pixels[src];
                buffer[dst + 1] = pixels[src + 1];
                buffer[dst + 2] = pixels[src + 2];
                buffer[dst + 3] = 255;
            }
        }

        byte[]? dropped;
        lock (_gate)
        {
            if (_disposed || generation != _generation)
            {
                ArrayPool<byte>.Shared.Return(buffer);
                return false;
            }
            dropped = _pending;
            _pending = buffer;
            _pendingSize = new PixelSize(width, height);
        }
        if (dropped != null) ArrayPool<byte>.Shared.Return(dropped);
        else Dispatcher.UIThread.Post(NotifyFrameAvailable, DispatcherPriority.Render);
        return true;
    }

    private void NotifyFrameAvailable()
    {
        if (HasPending) _frameAvailable?.Invoke();
    }

    // Called from the window frame clock. Multiple views can share the same stream.
    internal void Present()
    {
        Dispatcher.UIThread.VerifyAccess();
        byte[] pixels;
        PixelSize size;
        int generation;
        lock (_gate)
        {
            if (_pending == null) return;
            generation = _generation;
            pixels = _pending;
            size = _pendingSize;
            _pending = null;
        }
        try
        {
            var previous = Bitmap;
            var target = previous != null && previous.PixelSize == size ? previous :
                new WriteableBitmap(size, new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Premul);
            try
            {
                CopyToSurface(pixels, size, target);
            }
            catch
            {
                if (target != previous) target.Dispose();
                throw;
            }
            if (generation != Generation)
            {
                if (target != previous) target.Dispose();
                return;
            }
            _surfaceGeneration = generation;
            Bitmap = target;
            var now = Stopwatch.GetTimestamp();
            if (_fpsStart == 0) _fpsStart = now;
            _frames++;
            var elapsed = Stopwatch.GetElapsedTime(_fpsStart, now).TotalSeconds;
            if (elapsed >= 1)
            {
                Fps = _frames / elapsed;
                _frames = 0;
                _fpsStart = now;
            }
            try { Presented?.Invoke(); }
            finally { if (previous != target) previous?.Dispose(); }
        }
        finally { ArrayPool<byte>.Shared.Return(pixels); }
    }

    private static unsafe void CopyToSurface(byte[] pixels, PixelSize size, WriteableBitmap target)
    {
        using var framebuffer = target.Lock();
        var rowBytes = size.Width * 4;
        var stride = framebuffer.RowBytes;
        if (stride < rowBytes) throw new InvalidOperationException("Invalid live frame stride.");
        var destination = new Span<byte>((void*)framebuffer.Address, checked(stride * size.Height));
        if (stride == rowBytes)
            pixels.AsSpan(0, destination.Length).CopyTo(destination);
        else
            for (var y = 0; y < size.Height; y++)
                pixels.AsSpan(y * rowBytes, rowBytes).CopyTo(destination.Slice(y * stride, rowBytes));
    }

    internal void Clear() => Reset(false);
    public void Dispose() => Reset(true);

    private void Reset(bool disposing)
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = disposing;
            _generation++;
            if (_pending != null) ArrayPool<byte>.Shared.Return(_pending);
            _pending = null;
        }
        if (Dispatcher.UIThread.CheckAccess()) ClearSurface();
        else Dispatcher.UIThread.Post(ClearSurface);
    }

    private void ClearSurface()
    {
        // A queued reset must not erase a newer session's first frame.
        if (_surfaceGeneration == Generation) return;
        var previous = Bitmap;
        Bitmap = null;
        _frames = 0;
        _fpsStart = 0;
        Fps = 0;
        try { Presented?.Invoke(); }
        finally { previous?.Dispose(); }
    }
}
