using System.Security.Cryptography;

namespace Igloo.UsbWriter;

// Stream-based building block only. It does not authorize or open physical disks.
internal static class RawIsoVerification
{
    internal static async Task VerifyAsync(Stream source, Stream written, long length,
        CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(length);
        using var sourceHash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        using var writtenHash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = new byte[4 * 1024 * 1024];
        foreach (var (stream, hash) in new[] { (source, sourceHash), (written, writtenHash) })
        {
            long remaining = length;
            while (remaining > 0)
            {
                int read = await stream.ReadAsync(buffer.AsMemory(0, (int)Math.Min(buffer.Length, remaining)), cancellationToken).ConfigureAwait(false);
                if (read == 0) throw new EndOfStreamException("ISO or destination ended before the expected length.");
                hash.AppendData(buffer, 0, read);
                remaining -= read;
            }
        }
        if (!CryptographicOperations.FixedTimeEquals(sourceHash.GetHashAndReset(), writtenHash.GetHashAndReset()))
            throw new IOException("The written image failed SHA-256 verification.");
    }
}
