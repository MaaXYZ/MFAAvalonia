using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;

namespace MFAAvalonia.Helper;

public static partial class FileLogExporter
{
    private const long MaxArchivePayloadBytes = 23_750_000;
    private const int LocalHeaderBytes = 30;
    private const int CentralDirectoryEntryBytes = 46;
    private const int EndOfCentralDirectoryBytes = 22;
    private const CompressionLevel LogCompression = CompressionLevel.Fastest;

    // 定义需要处理的图片文件扩展名
    private static readonly string[] ImageExtensions =
    {
        ".jpg",
        ".jpeg",
        ".png",
        ".bmp",
        ".gif",
        ".webp"
    };

    private static bool IsImageFile(string file)
    {
        return ImageExtensions.Contains(Path.GetExtension(file).ToLowerInvariant());
    }

    internal static List<string> CreateArchiveVolumes(string sourceDirectory, bool allowSplitArchives)
    {
        var files = Directory.GetFiles(sourceDirectory, "*", SearchOption.AllDirectories)
            .OrderBy(file => Path.GetRelativePath(sourceDirectory, file), StringComparer.Ordinal)
            .ToArray();
        var archiveDirectory = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString());
        Directory.CreateDirectory(archiveDirectory);

        try
        {
            var volumes = new List<string>();
            var index = 0;
            while (index < files.Length)
            {
                var path = Path.Combine(archiveDirectory, $"archive-{volumes.Count + 1}.zip");
                using var stream = File.Create(path);
                using var archive = new ZipArchive(stream, ZipArchiveMode.Create);
                var firstIndex = index;
                long directoryBytes = EndOfCentralDirectoryBytes;

                for (; index < files.Length; index++)
                {
                    var file = files[index];
                    var name = Path.GetRelativePath(sourceDirectory, file).Replace('\\', '/');
                    var nameBytes = Encoding.UTF8.GetByteCount(name);
                    var level = IsImageFile(file) ? CompressionLevel.NoCompression : LogCompression;

                    // Position already includes the compressed entries. ZIP writes the
                    // central directory on close, with another copy of each entry name.
                    var remaining = MaxArchivePayloadBytes - stream.Position - directoryBytes
                        - LocalHeaderBytes - CentralDirectoryEntryBytes - 2L * nameBytes;
                    if (allowSplitArchives && index > firstIndex && !FitsInVolume(file, level, remaining))
                        break;

                    archive.CreateEntryFromFile(file, name, level);
                    directoryBytes += CentralDirectoryEntryBytes + nameBytes;
                }

                volumes.Add(path);
            }

            return volumes;
        }
        catch
        {
            try { Directory.Delete(archiveDirectory, true); }
            catch { /* ignore cleanup errors */ }
            throw;
        }
    }

    private static bool FitsInVolume(string file, CompressionLevel level, long remaining)
    {
        if (remaining < 0)
            return false;

        var length = new FileInfo(file).Length;
        if (level == CompressionLevel.NoCompression)
            return length <= remaining;

        // Allow for Deflate expansion. Only trial-compress logs near the boundary.
        if (length + length / 100 + 64 <= remaining)
            return true;

        using var source = File.OpenRead(file);
        using var target = new CountingWriteStream();
        using (var compressor = new DeflateStream(target, level, leaveOpen: true))
            source.CopyTo(compressor);

        return target.BytesWritten <= remaining;
    }

    private sealed class CountingWriteStream : Stream
    {
        public long BytesWritten { get; private set; }
        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => BytesWritten;
        public override long Position
        {
            get => BytesWritten;
            set => throw new NotSupportedException();
        }

        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => BytesWritten += count;
        public override void Write(ReadOnlySpan<byte> buffer) => BytesWritten += buffer.Length;
    }
}
