using System.Globalization;

namespace Igloo.Core.Abstractions;

public sealed record WindowsCommandSpec(string Executable, IReadOnlyList<string> Arguments);

public static class BitLockerProtectionCommand
{
    public static WindowsCommandSpec? Create(string systemDrive, bool userConfirmed)
    {
        if (!userConfirmed) return null;
        if (string.IsNullOrWhiteSpace(systemDrive) || systemDrive.Any(char.IsControl) ||
            systemDrive.Contains(' ', StringComparison.Ordinal) ||
            systemDrive.Contains('/', StringComparison.Ordinal) ||
            systemDrive.Contains('\\', StringComparison.Ordinal))
            throw new ArgumentException("Invalid system drive.", nameof(systemDrive));
        return new WindowsCommandSpec("manage-bde.exe",
            ["-protectors", "-disable", systemDrive, "-RebootCount", "1"]);
    }
}

public static class WindowsPowerState
{
    public static (bool FastStartup, bool Hibernation) FromRegistryValues(
        object? fastStartupValue, object? hibernationValue) =>
        (IsEnabled(fastStartupValue), IsEnabled(hibernationValue));

    private static bool IsEnabled(object? value)
    {
        try
        {
            return value is not null && Convert.ToInt32(value, CultureInfo.InvariantCulture) == 1;
        }
        catch (Exception ex) when (ex is FormatException or InvalidCastException or OverflowException)
        {
            return false;
        }
    }
}

public static class WifiProfileExportPolicy
{
    public static bool ShouldExport(bool explicitUserConsent) => explicitUserConsent;
}
