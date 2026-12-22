namespace Igloo.Core.Abstractions;

/// <summary>Release gate for destructive installation and USB-writing actions.</summary>
public static class WinDoesNotFeatureGate
{
    // Raw ISO writing to a verified, confirmed USB stick (Igloo.UsbWriter; fail-closed device checks, read-back
    // verification). Switch to false to disable the whole stick path again.
    public static bool UsbWritingEnabled => true;

    // Direct installation next to Windows (shrinking the Windows partition from inside Windows) stays locked until the
    // Calamares/UEFI handover has been verified. The installer on the stick does the partitioning instead.
    public static bool InstallationEnabled => false;
}
