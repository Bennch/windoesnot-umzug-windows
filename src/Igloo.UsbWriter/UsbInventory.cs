using System.Globalization;
using System.Management;
using System.Runtime.Versioning;

namespace Igloo.UsbWriter;

/// <summary>
/// Reads a fresh Windows device/volume inventory for USB disks. Anything that cannot be determined makes the
/// inventory incomplete, and an incomplete inventory is never eligible (fail closed).
/// </summary>
[SupportedOSPlatform("windows")]
internal static class UsbInventory
{
    internal sealed record Entry(int Index, string Model, long SizeBytes, string DeviceId, string Identity, string Letters, string MediaType, UsbTargetFacts Facts);

    private const long MaxStickBytes = 256L * 1000 * 1000 * 1000;
    private const int BusTypeUsb = 7;
    private static readonly string[] ForeignLayoutGptTypes =
    [
        "{5808C8AA-7E8F-42E0-85D2-E1E90434CFB3}", // LDM metadata (dynamic disk)
        "{AF9B60A0-1431-4F62-BC68-3311714A69AD}", // LDM data
        "{E75CAF8F-F680-4CEE-AFA3-B001E56EFC2D}", // Storage Spaces
    ];

    private sealed record StorageDisk(bool IsBoot, bool IsSystem, int BusType, bool ForeignLayout);

    // Storage WMI: an independent second opinion. Missing or contradicting data makes the inventory incomplete.
    private static Dictionary<int, StorageDisk> ReadStorageDisks()
    {
        const string Ns = @"root\Microsoft\Windows\Storage";
        var foreign = new HashSet<int>();
        using (var parts = new ManagementObjectSearcher(Ns, "SELECT DiskNumber, GptType, MbrType FROM MSFT_Partition"))
        {
            foreach (ManagementObject p in parts.Get())
            {
                using (p)
                {
                    if (p["DiskNumber"] is null) continue;
                    var gpt = p["GptType"]?.ToString() ?? "";
                    int mbr = Convert.ToInt32(p["MbrType"] ?? 0, CultureInfo.InvariantCulture);
                    if (mbr == 0x42 || ForeignLayoutGptTypes.Contains(gpt, StringComparer.OrdinalIgnoreCase))
                        foreign.Add(Convert.ToInt32(p["DiskNumber"], CultureInfo.InvariantCulture));
                }
            }
        }
        var map = new Dictionary<int, StorageDisk>();
        using var disks = new ManagementObjectSearcher(Ns, "SELECT Number, BusType, IsBoot, IsSystem FROM MSFT_Disk");
        foreach (ManagementObject d in disks.Get())
        {
            using (d)
            {
                if (d["Number"] is null) continue;
                int number = Convert.ToInt32(d["Number"], CultureInfo.InvariantCulture);
                map[number] = new StorageDisk(d["IsBoot"] is true, d["IsSystem"] is true,
                    Convert.ToInt32(d["BusType"] ?? 0, CultureInfo.InvariantCulture), foreign.Contains(number));
            }
        }
        return map;
    }


    internal static IReadOnlyList<Entry> Read(string? isoPath, string? appDirectory)
    {
        var result = new List<Entry>();
        string systemRoot = Path.GetPathRoot(Environment.SystemDirectory) ?? "C:\\";
        string systemLetter = systemRoot.TrimEnd('\\');
        string? isoLetter = LetterOf(isoPath);
        string? appLetter = LetterOf(appDirectory);

        int? systemDisk = null;
        bool systemKnown = true;
        try { systemDisk = DiskIndexOfLetter(systemLetter); }
        catch (Exception ex) when (ex is ManagementException or InvalidOperationException) { systemKnown = false; }
        if (systemDisk is null) systemKnown = false;

        Dictionary<int, StorageDisk>? storage = null;
        try { storage = ReadStorageDisks(); }
        catch (Exception ex) when (ex is ManagementException or System.Runtime.InteropServices.COMException or UnauthorizedAccessException)
        { systemKnown = false; }

        using var searcher = new ManagementObjectSearcher(
            "SELECT DeviceID, Index, Model, Size, MediaType, PNPDeviceID, SerialNumber FROM Win32_DiskDrive WHERE InterfaceType='USB'");
        foreach (ManagementObject disk in searcher.Get())
        {
            using (disk)
            {
                var deviceId = disk["DeviceID"]?.ToString() ?? "";
                bool complete = systemKnown && deviceId.Length > 0 && disk["Index"] is not null;
                int index = complete ? Convert.ToInt32(disk["Index"], CultureInfo.InvariantCulture) : -1;
                long size = long.TryParse(disk["Size"]?.ToString(), NumberStyles.None, CultureInfo.InvariantCulture, out var sz) ? sz : 0;
                string media = disk["MediaType"]?.ToString() ?? "";
                string pnp = disk["PNPDeviceID"]?.ToString() ?? "";
                string serial = disk["SerialNumber"]?.ToString()?.Trim() ?? "";
                var letters = new List<string>();
                bool protectedVolume = index == systemDisk;
                if (storage is null || !storage.TryGetValue(index, out var st) || st.BusType != BusTypeUsb)
                    complete = false;
                else if (st.IsBoot || st.IsSystem || st.ForeignLayout)
                    protectedVolume = true;
                try
                {
                    foreach (var letter in LettersOfDisk(deviceId))
                    {
                        letters.Add(letter);
                        if (string.Equals(letter, systemLetter, StringComparison.OrdinalIgnoreCase)
                            || Directory.Exists(letter + "\\Windows\\System32"))
                            protectedVolume = true;
                    }
                }
                catch (Exception ex) when (ex is ManagementException or InvalidOperationException or IOException or UnauthorizedAccessException)
                {
                    complete = false;
                }
                bool source = (isoLetter is not null && letters.Contains(isoLetter, StringComparer.OrdinalIgnoreCase))
                              || (appLetter is not null && letters.Contains(appLetter, StringComparer.OrdinalIgnoreCase));
                // USB sticks usually report "Removable Media"; some report "External hard disk media". The latter only
                // counts as a stick up to a plausible stick size; big external disks stay out of the list.
                bool removable = media.Contains("Removable", StringComparison.OrdinalIgnoreCase)
                                 || (media.Contains("External", StringComparison.OrdinalIgnoreCase) && size > 0 && size <= MaxStickBytes);
                string identity = $"{pnp}|{serial}|{size.ToString(CultureInfo.InvariantCulture)}";
                var facts = new UsbTargetFacts(string.IsNullOrWhiteSpace(pnp) ? null : identity, size, IsUsb: true, removable, complete, protectedVolume, source);
                result.Add(new Entry(index, disk["Model"]?.ToString() ?? "USB", size, deviceId, identity, string.Join(", ", letters), media, facts));
            }
        }
        return result;
    }

    /// <summary>Plain-text diagnosis of the inventory sources (used by the test harness and logs).</summary>
#pragma warning disable CA1031, CA1305
    internal static string Diagnose()
    {
        var sb = new System.Text.StringBuilder();
        string systemLetter = (Path.GetPathRoot(Environment.SystemDirectory) ?? "C:\\").TrimEnd('\\');
        try { sb.AppendLine($"systemLetter={systemLetter} systemDisk={DiskIndexOfLetter(systemLetter)?.ToString(CultureInfo.InvariantCulture) ?? "null"}"); }
        catch (Exception ex) { sb.AppendLine("systemDisk EXCEPTION " + ex.GetType().Name + ": " + ex.Message); }
        try
        {
            foreach (var kv in ReadStorageDisks())
                sb.AppendLine($"storage disk={kv.Key} bus={kv.Value.BusType} boot={kv.Value.IsBoot} system={kv.Value.IsSystem} foreign={kv.Value.ForeignLayout}");
        }
        catch (Exception ex) { sb.AppendLine("storage EXCEPTION " + ex.GetType().Name + ": " + ex.Message); }
        try
        {
            using var q = new ManagementObjectSearcher("SELECT DeviceID, Index FROM Win32_DiskDrive WHERE InterfaceType='USB'");
            foreach (ManagementObject disk in q.Get())
            {
                string id = disk["DeviceID"]?.ToString() ?? "";
                sb.AppendLine("usbdisk id=" + id + " index=" + (disk["Index"]?.ToString() ?? "null"));
                try { sb.AppendLine("  letters=" + string.Join(",", LettersOfDisk(id))); }
                catch (Exception ex) { sb.AppendLine("  letters EXCEPTION " + ex.GetType().Name + ": " + ex.Message); }
            }
        }
        catch (Exception ex) { sb.AppendLine("usb query EXCEPTION " + ex.GetType().Name + ": " + ex.Message); }
        return sb.ToString();
    }
#pragma warning restore CA1031, CA1305

    internal static string? LetterOf(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;
        var root = Path.GetPathRoot(Path.GetFullPath(path));
        return string.IsNullOrEmpty(root) || root.StartsWith(@"\\", StringComparison.Ordinal) ? null : root.TrimEnd('\\');
    }

    private static IEnumerable<string> LettersOfDisk(string diskDeviceId)
    {
        string esc = diskDeviceId.Replace(@"\", @"\\", StringComparison.Ordinal);
        foreach (var part in Associators($"Win32_DiskDrive.DeviceID='{esc}'", "Win32_DiskDriveToDiskPartition", "Win32_DiskPartition"))
        {
            using (part)
            {
                foreach (var logical in Associators($"Win32_DiskPartition.DeviceID='{part["DeviceID"]}'", "Win32_LogicalDiskToPartition", "Win32_LogicalDisk"))
                {
                    using (logical) { if (logical["DeviceID"]?.ToString() is { Length: > 0 } id) yield return id; }
                }
            }
        }
    }

    private static int? DiskIndexOfLetter(string letter)
    {
        foreach (var part in Associators($"Win32_LogicalDisk.DeviceID='{letter}'", "Win32_LogicalDiskToPartition", "Win32_DiskPartition"))
        {
            using (part)
            {
                foreach (var disk in Associators($"Win32_DiskPartition.DeviceID='{part["DeviceID"]}'", "Win32_DiskDriveToDiskPartition", "Win32_DiskDrive"))
                {
                    using (disk) { if (disk["Index"] is not null) return Convert.ToInt32(disk["Index"], CultureInfo.InvariantCulture); }
                }
            }
        }
        return null;
    }

    private static List<ManagementObject> Associators(string source, string assocClass, string resultClass)
    {
        // A disk without partitions (a fresh stick) makes ASSOCIATORS fail with "Not found": that means "no results".
        var result = new List<ManagementObject>();
        try
        {
            using var s = new ManagementObjectSearcher($"ASSOCIATORS OF {{{source}}} WHERE AssocClass={assocClass} ResultClass={resultClass}");
            foreach (ManagementObject o in s.Get()) result.Add(o);
        }
        catch (ManagementException ex) when (ex.ErrorCode == ManagementStatus.NotFound)
        {
            result.Clear();
        }
        return result;
    }
}
