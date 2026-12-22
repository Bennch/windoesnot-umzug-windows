using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Management;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.Principal;
using System.Text;
using System.Text.RegularExpressions;
using Igloo.Core.Abstractions;
using Microsoft.Extensions.Logging;
using Microsoft.Win32.SafeHandles;

namespace Igloo.UsbWriter;

[SupportedOSPlatform("windows")]
public sealed partial class UsbWriterService : IUsbWriterService
{
    // 128 KB - a power-of-two multiple of the 512-byte sector size; good USB throughput.
    private const int BufferSize = 128 * 1024;

    private readonly ILogger<UsbWriterService> _logger;

    public UsbWriterService(ILogger<UsbWriterService> logger) => _logger = logger;

    //   Enumerate                               ─

    public Task<IReadOnlyList<UsbDriveInfo>> EnumerateDrivesAsync(
        CancellationToken ct = default)
    {
        // Only drives that pass every safety rule except the size check (the ISO size is known at write time) are
        // offered. Internal disks, the Windows disk, drives holding this app and anything unclear are never listed.
        var drives = new List<UsbDriveInfo>();
        foreach (var e in UsbInventory.Read(null, AppContext.BaseDirectory))
        {
            ct.ThrowIfCancellationRequested();
            var f = e.Facts;
            bool offer = f.InventoryComplete && f.IsUsb && f.IsRemovable && !f.HasProtectedVolume
                         && !f.ContainsSourceOrApp && f.Identity is not null && e.SizeBytes > 0 && e.SizeBytes <= UsbTargetPolicy.MaxBytes;
            if (!offer)
            {
                _logger.LogInformation("USB disk {Index} ({Model}) not offered: complete={C} removable={R} protected={P} app={A}",
                    e.Index, e.Model, f.InventoryComplete, f.IsRemovable, f.HasProtectedVolume, f.ContainsSourceOrApp);
                continue;
            }
            drives.Add(new UsbDriveInfo(e.Index, e.Model, e.SizeBytes, e.DeviceId, e.Identity,
                string.IsNullOrEmpty(e.Letters) ? e.MediaType : $"{e.Letters} ({e.MediaType})"));
        }
        return Task.FromResult<IReadOnlyList<UsbDriveInfo>>(drives);
    }

    //   Write (orchestration)                         ─

    private const uint GENERIC_READ = 0x80000000u, GENERIC_WRITE = 0x40000000u;
    private const uint FILE_SHARE_RW = 0x00000003u, OPEN_EXISTING = 3u, FILE_FLAG_WRITE_THROUGH = 0x80000000u;
    private const uint IOCTL_STORAGE_GET_DEVICE_NUMBER = 0x002D1080u;
    private const uint IOCTL_STORAGE_QUERY_PROPERTY = 0x002D1400u;
    private const uint IOCTL_DISK_GET_LENGTH_INFO = 0x0007405Cu;
    private const uint IOCTL_DISK_GET_DRIVE_GEOMETRY_EX = 0x000700A0u;
    private const uint IOCTL_DISK_DELETE_DRIVE_LAYOUT = 0x0007C100u;
    private const uint IOCTL_DISK_UPDATE_PROPERTIES = 0x00070140u;
    private const int BusTypeUsb = 7;
    private const int OneMiB = 1024 * 1024;

    public async Task WriteAsync(UsbDriveInfo drive, string isoPath, string expectedSha256,
        IProgress<UsbWriteProgress>? progress, CancellationToken ct = default)
    {
        if (!WinDoesNotFeatureGate.UsbWritingEnabled)
            throw new InvalidOperationException("WinDoesNot USB writing is disabled.");
        ArgumentNullException.ThrowIfNull(drive);
        ArgumentException.ThrowIfNullOrEmpty(isoPath);
        if (expectedSha256 is not { Length: 64 })
            throw new ArgumentException("A SHA-256 hex string is required.", nameof(expectedSha256));
        if (!IsCurrentProcessElevated())
            throw new UnauthorizedAccessException(
                "Writing to a physical drive requires administrator rights. Please restart the program as administrator.");

        // Everything below blocks (WMI, lock retries, raw I/O): keep it off the UI thread.
        await Task.Run(() => WriteCore(drive, isoPath, expectedSha256, progress, ct), ct).ConfigureAwait(false);
    }

    private void WriteCore(UsbDriveInfo drive, string isoPath, string expectedSha256,
        IProgress<UsbWriteProgress>? progress, CancellationToken ct)
    {
        // 1. Hold the image open: FileShare.Read forbids writers, delete and rename until we are done.
        using var src = new FileStream(isoPath, FileMode.Open, FileAccess.Read, FileShare.Read, 1, FileOptions.SequentialScan);
        long isoSize = src.Length;

        // 2. Open the target FIRST. The handle stays bound to this device object; if the stick is pulled,
        //    I/O on it fails instead of reaching whichever disk inherits the number.
        using var disk = NativeMethods.CreateFileW(drive.DeviceId, GENERIC_READ | GENERIC_WRITE, FILE_SHARE_RW,
            nint.Zero, OPEN_EXISTING, FILE_FLAG_WRITE_THROUGH, nint.Zero);
        if (disk.IsInvalid)
            throw new Win32Exception(Marshal.GetLastWin32Error(), $"Cannot open {drive.DeviceId}. Nothing was written.");

        // 3. Identify the handle, then re-inventory, then identify the handle again.
        if (QueryDeviceNumber(disk) != drive.DriveIndex || QueryBusType(disk) != BusTypeUsb)
            throw new InvalidOperationException("The opened device is not the selected USB drive. Nothing was written.");
        var current = UsbInventory.Read(isoPath, AppContext.BaseDirectory).SingleOrDefault(e => e.Index == drive.DriveIndex)
            ?? throw new InvalidOperationException("The selected USB drive is no longer present. Nothing was written.");
        var selectedFacts = new UsbTargetFacts(drive.Identity, drive.SizeBytes, true, true, true, false, false);
        if (!UsbTargetPolicy.SameDevice(selectedFacts, current.Facts)
            || !string.Equals(current.DeviceId, drive.DeviceId, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("The USB drive changed since it was selected. Nothing was written.");
        if (!UsbTargetPolicy.IsEligible(current.Facts, isoSize))
            throw new InvalidOperationException("This drive is not allowed as a target. Nothing was written.");
        // The image carries a 512-byte-sector partition table: on a 4Kn (4096-byte sector) stick the firmware reads it
        // wrongly and the stick would not boot. Refuse before anything is written.
        int sectorSize = QueryBytesPerSector(disk);
        if (sectorSize != 512)
            throw new NotSupportedException($"This USB device uses {sectorSize}-byte sectors; the installer image only boots from 512-byte-sector sticks. Please use another stick. Nothing was written.");
        long diskLength = QueryLength(disk);
        if (QueryDeviceNumber(disk) != drive.DriveIndex || diskLength < isoSize + UsbTargetPolicy.ReserveBytes)
            throw new InvalidOperationException("The USB drive changed or is too small. Nothing was written.");

        // 4. The image must not live on the target, including folder mount points.
        if (IsPathOnDisk(isoPath, drive.DriveIndex))
            throw new InvalidOperationException("The installer image is stored on the selected USB drive. Nothing was written.");

        // 4b. Check the image against the expected hash BEFORE anything on the stick is touched.
        progress?.Report(new UsbWriteProgress(UsbWritePhase.Verifying, 0, isoSize, "Checking the installer image…"));
        using (var pre = System.Security.Cryptography.IncrementalHash.CreateHash(System.Security.Cryptography.HashAlgorithmName.SHA256))
        {
            var chunk = new byte[4 * OneMiB];
            for (long pos = 0; pos < isoSize;)
            {
                ct.ThrowIfCancellationRequested();
                int n = src.Read(chunk, 0, (int)Math.Min(chunk.Length, isoSize - pos));
                if (n <= 0) throw new EndOfStreamException("The installer image ended early. Nothing was written.");
                pre.AppendData(chunk, 0, n);
                pos += n;
            }
            if (!string.Equals(Convert.ToHexString(pre.GetHashAndReset()), expectedSha256, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("The installer image does not match its expected checksum. Nothing was written.");
            src.Position = 0;
        }

        // 5. Lock + dismount every volume of the target; any failure aborts before the first byte.
        using var held = LockAndDismountVolumesOnDisk(drive.DriveIndex, ct);

        using var dev = new FileStream(disk, FileAccess.ReadWrite, bufferSize: 1, isAsync: false);
        bool touched = false, done = false;
        try
        {
            // 6. Drop the old layout and wipe the stale tail (old backup GPT).
            if (!NativeMethods.DeviceIoControl(disk, IOCTL_DISK_DELETE_DRIVE_LAYOUT, nint.Zero, 0, nint.Zero, 0, out _, nint.Zero))
                _logger.LogWarning("IOCTL_DISK_DELETE_DRIVE_LAYOUT failed (Win32 {Err})", Marshal.GetLastWin32Error());
            touched = true;
            long tail = (diskLength - OneMiB) & ~4095L;
            WriteZeros(dev, tail, diskLength - tail);

            // 7. Write full blocks only and hash what is read from the image.
            progress?.Report(new UsbWriteProgress(UsbWritePhase.WritingIso, 0, isoSize, "Writing installer image…"));
            var buffer = new byte[4 * OneMiB];
            dev.Position = 0;
            for (long pos = 0; pos < isoSize;)
            {
                ct.ThrowIfCancellationRequested();
                int want = (int)Math.Min(buffer.Length, isoSize - pos);
                src.ReadExactly(buffer, 0, want);
                int toWrite = RoundUpToSector(want);
                if (toWrite != want)
                    Array.Clear(buffer, want, toWrite - want);
                dev.Write(buffer, 0, toWrite);
                pos += want;
                progress?.Report(new UsbWriteProgress(UsbWritePhase.WritingIso, pos, isoSize,
                    $"Writing… {pos / OneMiB:N0} MB / {isoSize / OneMiB:N0} MB"));
            }
            dev.Flush(flushToDisk: true);

            // 8. Read back through the SAME handle and compare byte by byte.
            progress?.Report(new UsbWriteProgress(UsbWritePhase.Verifying, 0, isoSize, "Verifying the stick…"));
            var back = new byte[buffer.Length];
            src.Position = 0;
            dev.Position = 0;
            for (long pos = 0; pos < isoSize;)
            {
                ct.ThrowIfCancellationRequested();
                int want = (int)Math.Min(buffer.Length, isoSize - pos);
                src.ReadExactly(buffer, 0, want);
                dev.ReadExactly(back, 0, RoundUpToSector(want));
                if (!buffer.AsSpan(0, want).SequenceEqual(back.AsSpan(0, want)))
                    throw new IOException($"Verification failed at offset {pos:N0}. The stick was cleared; try another stick.");
                pos += want;
                progress?.Report(new UsbWriteProgress(UsbWritePhase.Verifying, pos, isoSize,
                    $"Verifying… {pos / OneMiB:N0} MB / {isoSize / OneMiB:N0} MB"));
            }

            if (!NativeMethods.DeviceIoControl(disk, IOCTL_DISK_UPDATE_PROPERTIES, nint.Zero, 0, nint.Zero, 0, out _, nint.Zero))
                _logger.LogWarning("IOCTL_DISK_UPDATE_PROPERTIES failed (Win32 {Err})", Marshal.GetLastWin32Error());
            done = true;
        }
        finally
        {
            // A partially written stick must not look bootable or "repairable".
            if (touched && !done)
                TryWipeHead(dev);
        }
        progress?.Report(new UsbWriteProgress(UsbWritePhase.Complete, isoSize, isoSize, "USB drive is ready."));
        _logger.LogInformation("USB write verified - drive {Index} is ready", drive.DriveIndex);
    }

    private static void WriteZeros(FileStream dev, long offset, long count)
    {
        var zeros = new byte[OneMiB];
        dev.Position = offset;
        while (count > 0)
        {
            int n = (int)Math.Min(zeros.Length, count);
            dev.Write(zeros, 0, n);
            count -= n;
        }
    }

    private void TryWipeHead(FileStream dev)
    {
        try { WriteZeros(dev, 0, OneMiB); dev.Flush(flushToDisk: true); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            _logger.LogWarning(ex, "Could not clear the partially written stick");
        }
    }

    private static int QueryDeviceNumber(SafeFileHandle h)
    {
        var o = new byte[12];
        if (!NativeMethods.DeviceIoControlBuf(h, IOCTL_STORAGE_GET_DEVICE_NUMBER, null, 0, o, o.Length, out int n, nint.Zero) || n < 8)
            throw new Win32Exception(Marshal.GetLastWin32Error(), "IOCTL_STORAGE_GET_DEVICE_NUMBER failed. Nothing was written.");
        return BitConverter.ToInt32(o, 4);
    }

    private static int QueryBusType(SafeFileHandle h)
    {
        var query = new byte[12];
        var o = new byte[1024];
        if (!NativeMethods.DeviceIoControlBuf(h, IOCTL_STORAGE_QUERY_PROPERTY, query, query.Length, o, o.Length, out int n, nint.Zero) || n < 32)
            throw new Win32Exception(Marshal.GetLastWin32Error(), "IOCTL_STORAGE_QUERY_PROPERTY failed. Nothing was written.");
        return BitConverter.ToInt32(o, 28);
    }

    private static int QueryBytesPerSector(SafeFileHandle h)
    {
        var o = new byte[256]; // DISK_GEOMETRY_EX: Cylinders(8) MediaType(4) Tracks(4) Sectors(4) BytesPerSector(4) ...
        if (!NativeMethods.DeviceIoControlBuf(h, IOCTL_DISK_GET_DRIVE_GEOMETRY_EX, null, 0, o, o.Length, out int n, nint.Zero) || n < 24)
            throw new Win32Exception(Marshal.GetLastWin32Error(), "IOCTL_DISK_GET_DRIVE_GEOMETRY_EX failed. Nothing was written.");
        return BitConverter.ToInt32(o, 20);
    }

    private static long QueryLength(SafeFileHandle h)
    {
        var o = new byte[8];
        if (!NativeMethods.DeviceIoControlBuf(h, IOCTL_DISK_GET_LENGTH_INFO, null, 0, o, o.Length, out int n, nint.Zero) || n < 8)
            throw new Win32Exception(Marshal.GetLastWin32Error(), "IOCTL_DISK_GET_LENGTH_INFO failed. Nothing was written.");
        return BitConverter.ToInt64(o, 0);
    }

    // Resolves the volume that really holds the file (also folder mount points) and checks its extents.
    private static bool IsPathOnDisk(string path, int diskIndex)
    {
        var full = Path.GetFullPath(path);
        if (full.StartsWith(@"\\", StringComparison.Ordinal) && !full.StartsWith(@"\\?\", StringComparison.Ordinal))
            return false; // network share
        var mount = new System.Text.StringBuilder(1024);
        var volume = new System.Text.StringBuilder(64);
        if (!NativeMethods.GetVolumePathNameW(full, mount, (uint)mount.Capacity)
            || !NativeMethods.GetVolumeNameForVolumeMountPointW(mount.ToString(), volume, (uint)volume.Capacity))
            return true; // cannot tell -> fail closed
        var name = volume.ToString().TrimEnd('\\');
        using var h = NativeMethods.CreateFileW(name, 0u, FILE_SHARE_RW, nint.Zero, OPEN_EXISTING, 0u, nint.Zero);
        return h.IsInvalid || GetVolumeLocation(h, diskIndex) != VolumeLocation.NotOnDisk;
    }

    //   Pre-flight validation                         ─

    internal static void ValidateFit(UsbDriveInfo drive, long isoSize, int partSizeMb)
    {
        if (drive.SizeBytes <= 0)
            return; // WMI returned unknown size - skip check, let the write attempt proceed.

        var requiredBytes = isoSize + (long)partSizeMb * 1024 * 1024;
        if (drive.SizeBytes >= requiredBytes)
            return;

        throw new InvalidOperationException(
            $"The selected USB drive ({drive.SizeBytes / (1024.0 * 1024 * 1024):F1} GB) is too small. " +
            $"It needs at least {requiredBytes / (1024.0 * 1024 * 1024):F1} GB: " +
            $"{isoSize / (1024.0 * 1024 * 1024):F1} GB for the installer image " +
            $"and {partSizeMb} MB for the OEMDRV migration partition. " +
            "Use a larger drive (8 GB or more is recommended).");
    }

    private void ValidateOemDrvMounted(char driveLetter)
    {
        var root = $"{driveLetter}:\\";
        if (Directory.Exists(root))
        {
            _logger.LogInformation("OEMDRV partition confirmed at {Root}", root);
            return;
        }

        throw new InvalidOperationException(
            $"diskpart reported success but the OEMDRV partition did not mount at {driveLetter}:\\. " +
            "The partition table may be in an inconsistent state. " +
            "To recover: open diskpart manually, run 'select disk N' then 'clean', " +
            "and re-run the writer from the beginning.");
    }

    //   Phase 1 implementation                         

    private async Task WriteIsoRawAsync(
        string deviceId,
        string isoPath,
        long isoSize,
        IProgress<UsbWriteProgress>? progress,
        CancellationToken ct)
    {
        const uint GENERIC_WRITE = 0x40000000u;
        const uint FILE_SHARE_READ = 0x00000001u;
        const uint FILE_SHARE_WRITE = 0x00000002u;
        const uint OPEN_EXISTING = 3u;
        const uint FILE_FLAG_OVERLAPPED = 0x40000000u; // required for FileStream isAsync: true
        const uint FILE_FLAG_WRITE_THROUGH = 0x80000000u;

        // FILE_FLAG_OVERLAPPED is in dwFlagsAndAttributes (not dwDesiredAccess), so the
        // 0x40000000 value does not conflict with GENERIC_WRITE which is in a different param.
        // The handle is scoped with 'using': FileStream adopts and closes it, and this
        // outer using is an idempotent second close that also covers a FileStream ctor throw.
        using var handle = NativeMethods.CreateFileW(
            deviceId,
            GENERIC_WRITE,
            FILE_SHARE_READ | FILE_SHARE_WRITE,
            nint.Zero,
            OPEN_EXISTING,
            FILE_FLAG_OVERLAPPED | FILE_FLAG_WRITE_THROUGH,
            nint.Zero);

        if (handle.IsInvalid)
        {
            var err = Marshal.GetLastWin32Error();
            throw new Win32Exception(err, err == 5 /* ERROR_ACCESS_DENIED */
                ? $"Access denied opening {deviceId}. " +
                  "Ensure iGloo is running as Administrator and close any " +
                  "File Explorer windows showing the USB drive."
                : $"Failed to open physical drive '{deviceId}' (Win32 error {err}).");
        }

        using var dest = new FileStream(handle, FileAccess.Write, bufferSize: BufferSize, isAsync: true);
        using var src = new FileStream(isoPath, FileMode.Open, FileAccess.Read,
                                         FileShare.Read, bufferSize: BufferSize, useAsync: true);

        var buffer = new byte[BufferSize];
        var written = 0L;
        int bytesRead;

        while ((bytesRead = await src.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
        {
            // Physical-drive writes must be sector-aligned (512 bytes); pad last chunk.
            var toWrite = RoundUpToSector(bytesRead);
            if (toWrite != bytesRead)
                Array.Clear(buffer, bytesRead, toWrite - bytesRead);

            await dest.WriteAsync(buffer.AsMemory(0, toWrite), ct).ConfigureAwait(false);
            written += bytesRead;

            progress?.Report(new UsbWriteProgress(
                UsbWritePhase.WritingIso, written, isoSize,
                $"Writing… {written / (1024 * 1024):N0} MB / {isoSize / (1024 * 1024):N0} MB"));
        }

        await dest.FlushAsync(ct).ConfigureAwait(false);
        _logger.LogInformation("ISO write complete: {Written:N0} bytes written to {Device}", written, deviceId);
    }

    internal static int RoundUpToSector(int bytes, int sectorSize = 4096) =>
        ((bytes + sectorSize - 1) / sectorSize) * sectorSize;

    // GetRelativePath returns its input unchanged across volumes, so a rooted or
    // traversing segment must be rejected before the copy targets a user's device.
    internal static string ResolveDestinationPath(string destRoot, string relative)
    {
        if (Path.IsPathRooted(relative))
            throw new InvalidOperationException(
                $"Refusing to write outside {destRoot}: '{relative}' is an absolute path.");

        var full = Path.GetFullPath(Path.Join(destRoot, relative));
        var boundary = destRoot.EndsWith(Path.DirectorySeparatorChar)
            ? destRoot
            : destRoot + Path.DirectorySeparatorChar;
        if (!full.StartsWith(boundary, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException(
                $"Refusing to write outside {destRoot}: '{relative}' resolved to '{full}'.");

        return full;
    }

    //   Phase 2 implementation                         

    private async Task RunDiskpartAsync(
        int diskIndex,
        int partSizeMb,
        char driveLetter,
        CancellationToken ct)
    {
        //   TODO v1.1                              
        // Consider replacing this diskpart shell-out with the Windows Storage
        // Management API.  Two concrete options:
        //
        //   a) VDS via COM (IVdsDisk / IVdsAdvancedDisk) - binary interface,
        //      proper HRESULTs, no locale dependency.
        //
        //   b) Storage WMI provider (MSFT_Disk.CreatePartition + MSFT_Partition.
        //      Format + MSFT_Volume.Mount) - same WMI stack we already use for
        //      drive enumeration, stable across Windows locales.
        //
        // Why it matters today:
        //   • diskpart returns exit code 0 even when individual commands fail;
        //     the "success" check below only guards against diskpart crashing, not
        //     against a silently skipped 'create partition' or 'format' step.
        //     We mitigate this by calling ValidateOemDrvMounted afterwards, but a
        //     binary API would surface the error directly.
        //   • stdout is locale-dependent; we do NOT parse it (no English string
        //     matching), but any future diagnostic improvement would be blocked on it.
        //                                    

        var script = $"""
            select disk {diskIndex}
            create partition primary size={partSizeMb}
            format fs=fat32 label=OEMDRV quick
            assign letter={driveLetter}
            """;

        var scriptPath = Path.Join(
            Path.GetTempPath(), $"igloo-diskpart-{Guid.NewGuid():N}.txt");

        _logger.LogDebug("diskpart script ({Path}):\n{Script}", scriptPath, script);

        try
        {
            await File.WriteAllTextAsync(scriptPath, script, ct).ConfigureAwait(false);

            var psi = new ProcessStartInfo("diskpart.exe", $"/s \"{scriptPath}\"")
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            };

            using var proc = Process.Start(psi)
                ?? throw new InvalidOperationException("Failed to start diskpart.exe.");

            // Read stdout/stderr concurrently to avoid blocking on large output.
            var stdoutTask = proc.StandardOutput.ReadToEndAsync(ct);
            var stderrTask = proc.StandardError.ReadToEndAsync(ct);
            await proc.WaitForExitAsync(ct).ConfigureAwait(false);

            var stdout = await stdoutTask.ConfigureAwait(false);
            var stderr = await stderrTask.ConfigureAwait(false);

            _logger.LogDebug("diskpart stdout: {Out}", stdout);
            if (!string.IsNullOrWhiteSpace(stderr))
                _logger.LogWarning("diskpart stderr: {Err}", stderr);

            // Note: exit code 0 means diskpart ran, NOT that all commands succeeded.
            // ValidateOemDrvMounted() in the caller provides the real success check.
            if (proc.ExitCode != 0)
                throw new InvalidOperationException(
                    $"diskpart exited with code {proc.ExitCode}. Output: {stdout}");
        }
        finally
        {
            TryDeleteFile(scriptPath);
        }
    }

    
    private static bool TryDeleteFile(string path)
    {
        try
        {
            File.Delete(path);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    //   Phase 3 implementation

    private async Task CopyStagingFilesAsync(
        char driveLetter,
        string stagingDirectory,
        long totalBytes,
        IProgress<UsbWriteProgress>? progress,
        CancellationToken ct)
    {
        var destRoot = $"{driveLetter}:\\";
        var written = 0L;

        foreach (var srcPath in
            Directory.EnumerateFiles(stagingDirectory, "*", SearchOption.AllDirectories))
        {
            ct.ThrowIfCancellationRequested();

            var fileSize = new FileInfo(srcPath).Length;
            var relative = Path.GetRelativePath(stagingDirectory, srcPath);
            var destPath = ResolveDestinationPath(destRoot, relative);

            Directory.CreateDirectory(Path.GetDirectoryName(destPath)!);

            using var srcStream = new FileStream(
                srcPath, FileMode.Open, FileAccess.Read, FileShare.Read,
                bufferSize: BufferSize, useAsync: true);
            using var destStream = new FileStream(
                destPath, FileMode.Create, FileAccess.Write, FileShare.None,
                bufferSize: BufferSize, useAsync: true);

            await srcStream.CopyToAsync(destStream, ct).ConfigureAwait(false);
            await destStream.FlushAsync(ct).ConfigureAwait(false);

            written += fileSize;
            progress?.Report(new UsbWriteProgress(
                UsbWritePhase.CopyingFiles, written, totalBytes,
                Path.GetFileName(srcPath)));
        }

        _logger.LogInformation("Staging copy complete: {Written:N0} bytes copied to {Root}", written, destRoot);
    }

    //   Helpers                                ─

    private static bool IsCurrentProcessElevated()
    {
        using var identity = WindowsIdentity.GetCurrent();
        // The SYSTEM account (used by the VM test harness) is not reported as Administrator role but may write disks.
        return identity.IsSystem || new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
    }

    private static char FindFreeDriveLetter()
    {
        var used = DriveInfo.GetDrives()
            .Select(d => char.ToUpperInvariant(d.Name[0]))
            .ToHashSet();

        var free = "FGHIJKLMNOPQRSTUVWXYZ"
            .Where(letter => !used.Contains(letter))
            .Select(letter => (char?)letter)
            .FirstOrDefault();
        if (free is not null)
            return free.Value;

        throw new InvalidOperationException(
            "No free drive letter is available to assign to the OEMDRV partition.");
    }

    private static long GetDirectorySize(string path) =>
        Directory.EnumerateFiles(path, "*", SearchOption.AllDirectories)
            .Sum(f => new FileInfo(f).Length);

}
