using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using MFAAvalonia.LivePreview;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using Xunit;

namespace MFAAvalonia.OptionDefaults.Tests;

public partial class OptionControlsTests
{
    [Fact]
    public Task CapturedFrameCanBeEncodedAfterLiveSurfaceChangesAndDisposes() => fixture.Session.Dispatch(async () =>
    {
        const int firstPixel = unchecked((int)0xff112233);
        Bitmap snapshot;
        using (var live = new WriteableBitmap(new PixelSize(1, 1), new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Premul))
        {
            using (var buffer = live.Lock()) Marshal.WriteInt32(buffer.Address, firstPixel);
            snapshot = LiveFrameStream.Snapshot(live);
            using (var buffer = live.Lock()) Marshal.WriteInt32(buffer.Address, unchecked((int)0xffaabbcc));
        }

        using (snapshot)
        using (var encoded = new MemoryStream())
        using (var decodedPixels = new WriteableBitmap(new PixelSize(1, 1), new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Premul))
        {
            await Task.Run(() => snapshot.Save(encoded, new PngBitmapEncoderOptions()));
            encoded.Position = 0;
            using var decoded = new Bitmap(encoded);
            using var buffer = decodedPixels.Lock();
            decoded.CopyPixels(buffer);
            Assert.Equal(firstPixel, Marshal.ReadInt32(buffer.Address));
        }
    }, TestContext.Current.CancellationToken);
}
