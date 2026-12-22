namespace Igloo.UsbWriter;

// All facts must come from a complete, fresh Windows device/volume inventory.
// Unknown or incomplete facts must never be represented as a safe inventory.
internal sealed record UsbTargetFacts(
    string? Identity, long SizeBytes, bool IsUsb, bool IsRemovable,
    bool InventoryComplete, bool HasProtectedVolume, bool ContainsSourceOrApp);

internal static class UsbTargetPolicy
{
    internal const long ReserveBytes = 256L * 1024 * 1024;
    internal const long MaxBytes = 512L * 1000 * 1000 * 1000;

    internal static bool IsEligible(UsbTargetFacts target, long isoBytes) =>
        target.InventoryComplete && target.IsUsb && target.IsRemovable &&
        !target.HasProtectedVolume && !target.ContainsSourceOrApp &&
        !string.IsNullOrWhiteSpace(target.Identity) && isoBytes > 0 &&
        isoBytes <= long.MaxValue - ReserveBytes &&
        target.SizeBytes >= isoBytes + ReserveBytes && target.SizeBytes <= MaxBytes;

    internal static bool SameDevice(UsbTargetFacts selected, UsbTargetFacts current) =>
        !string.IsNullOrWhiteSpace(selected.Identity) &&
        string.Equals(selected.Identity, current.Identity, StringComparison.OrdinalIgnoreCase) &&
        selected.SizeBytes == current.SizeBytes;
}
