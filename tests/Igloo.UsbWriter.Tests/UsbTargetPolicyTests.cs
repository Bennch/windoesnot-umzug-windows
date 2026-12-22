using Xunit;

namespace Igloo.UsbWriter.Tests;

public class UsbTargetPolicyTests
{
    private const long Iso = 5L * 1024 * 1024 * 1024;
    private static UsbTargetFacts Safe() => new("USB-serial", 16L * 1024 * 1024 * 1024, true, true, true, false, false);

    [Fact] public void Removable_usb_is_accepted() => Assert.True(UsbTargetPolicy.IsEligible(Safe(), Iso));
    [Fact] public void System_usb_is_rejected() => Assert.False(UsbTargetPolicy.IsEligible(Safe() with { HasProtectedVolume = true }, Iso));
    [Fact] public void Fixed_usb_is_rejected() => Assert.False(UsbTargetPolicy.IsEligible(Safe() with { IsRemovable = false }, Iso));
    [Fact] public void Internal_disk_is_rejected() => Assert.False(UsbTargetPolicy.IsEligible(Safe() with { IsUsb = false }, Iso));
    [Fact] public void Small_disk_is_rejected() => Assert.False(UsbTargetPolicy.IsEligible(Safe() with { SizeBytes = Iso }, Iso));
    [Fact] public void Large_disk_is_rejected() => Assert.False(UsbTargetPolicy.IsEligible(Safe() with { SizeBytes = UsbTargetPolicy.MaxBytes + 1 }, Iso));
    [Fact] public void Unknown_inventory_is_rejected() => Assert.False(UsbTargetPolicy.IsEligible(Safe() with { InventoryComplete = false }, Iso));
    [Fact] public void Identity_change_is_rejected() => Assert.False(UsbTargetPolicy.SameDevice(Safe(), Safe() with { Identity = "other" }));
}
