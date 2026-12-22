using Xunit;

namespace Igloo.UsbWriter.Tests;

public class RawIsoVerificationTests
{
    [Fact]
    public async Task Matching_bytes_pass_and_bytes_after_image_are_ignored()
    {
        using var source = new MemoryStream(new byte[] { 1, 2, 3 });
        using var destination = new MemoryStream(new byte[] { 1, 2, 3, 9 });
        await RawIsoVerification.VerifyAsync(source, destination, 3);
    }

    [Fact]
    public async Task Corrupted_byte_fails()
    {
        using var source = new MemoryStream(new byte[] { 1, 2, 3 });
        using var destination = new MemoryStream(new byte[] { 1, 3, 3 });
        await Assert.ThrowsAsync<IOException>(() => RawIsoVerification.VerifyAsync(source, destination, 3));
    }

    [Fact]
    public async Task Truncated_destination_fails()
    {
        using var source = new MemoryStream(new byte[] { 1, 2, 3 });
        using var destination = new MemoryStream(new byte[] { 1, 2 });
        await Assert.ThrowsAsync<EndOfStreamException>(() => RawIsoVerification.VerifyAsync(source, destination, 3));
    }
}
