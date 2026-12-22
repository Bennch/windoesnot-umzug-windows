namespace Igloo.UsbWriter;

// Stream-level block preparation. This does not authorize or open a disk.
internal static class RawIsoBlocks
{
    internal const int BlockSize = 4 * 1024 * 1024;

    internal static async Task WriteAsync(Stream source, Stream destination, long length,
        int sectorSize, IProgress<long>? progress = null, CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(length);
        if (sectorSize <= 0 || BlockSize % sectorSize != 0)
            throw new ArgumentOutOfRangeException(nameof(sectorSize));
        var buffer = new byte[BlockSize];
        long written = 0;
        while (written < length)
        {
            cancellationToken.ThrowIfCancellationRequested();
            int count = (int)Math.Min(BlockSize, length - written);
            int filled = 0;
            while (filled < count)
            {
                int read = await source.ReadAsync(buffer.AsMemory(filled, count - filled), cancellationToken).ConfigureAwait(false);
                if (read == 0) throw new EndOfStreamException("ISO ended before the expected length.");
                filled += read;
            }
            int padded = ((count + sectorSize - 1) / sectorSize) * sectorSize;
            Array.Clear(buffer, count, padded - count);
            await destination.WriteAsync(buffer.AsMemory(0, padded), cancellationToken).ConfigureAwait(false);
            written += count;
            progress?.Report(written);
        }
    }
}
