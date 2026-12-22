using Xunit;

namespace Igloo.UsbWriter.Tests;

public class RawIsoBlocksTests
{
    [Theory]
    [InlineData(4194304)]
    [InlineData(4194305)]
    [InlineData(513)]
    public async Task Writes_original_bytes_and_pads_only_the_last_sector(int length)
    {
        var bytes = new byte[length];
#pragma warning disable CA5394 // Seeded test data is deterministic and is never used for security.
        new Random(42).NextBytes(bytes);
#pragma warning restore CA5394
        using var source = new MemoryStream(bytes);
        using var target = new MemoryStream();
        await RawIsoBlocks.WriteAsync(source, target, length, 512);
        var result = target.ToArray();
        Assert.Equal((length + 511) / 512 * 512, result.Length);
        Assert.Equal(bytes, result.AsSpan(0, length).ToArray());
        Assert.All(result.Skip(length), b => Assert.Equal(0, b));
    }

    [Fact]
    public async Task Cancellation_does_not_write()
    {
        using var source = new MemoryStream(new byte[1024]);
        using var target = new MemoryStream();
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => RawIsoBlocks.WriteAsync(source, target, 1024, 512, cancellationToken: cts.Token));
        Assert.Equal(0, target.Length);
    }

    [Fact]
    public async Task Truncated_source_fails()
    {
        using var source = new MemoryStream(new byte[1]);
        using var target = new MemoryStream();
        await Assert.ThrowsAsync<EndOfStreamException>(() => RawIsoBlocks.WriteAsync(source, target, 512, 512));
    }
}
