using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Igloo.Migration;

public interface IWlanProfileExporter
{
    Task ExportAsync(string destinationDirectory, CancellationToken cancellationToken);
}

public interface IWindowsCommandRunner
{
    Task<int> RunAsync(string executable, IReadOnlyList<string> arguments,
        CancellationToken cancellationToken);
}

public sealed class WindowsProcessCommandRunner : IWindowsCommandRunner
{
    public async Task<int> RunAsync(string executable, IReadOnlyList<string> arguments,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(arguments);
        using var process = new Process();
        process.StartInfo.FileName = executable;
        process.StartInfo.UseShellExecute = false;
        process.StartInfo.CreateNoWindow = true;
        process.StartInfo.RedirectStandardOutput = true;
        process.StartInfo.RedirectStandardError = true;
        foreach (var argument in arguments)
            process.StartInfo.ArgumentList.Add(argument);
        if (!process.Start())
            throw new IOException("Could not start the Windows command.");
        var output = process.StandardOutput.ReadToEndAsync(cancellationToken);
        var error = process.StandardError.ReadToEndAsync(cancellationToken);
        await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
        await Task.WhenAll(output, error).ConfigureAwait(false);
        return process.ExitCode;
    }
}

public sealed class NetshWlanProfileExporter(IWindowsCommandRunner? runner = null) : IWlanProfileExporter
{
    public async Task ExportAsync(string destinationDirectory, CancellationToken cancellationToken)
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("WLAN export requires Windows.");
        var sid = System.Security.Principal.WindowsIdentity.GetCurrent().User?.Value
            ?? throw new IOException("Current user SID unavailable.");
        var commandRunner = runner ?? new WindowsProcessCommandRunner();
        var aclExit = await commandRunner.RunAsync(Path.Join(Environment.SystemDirectory, "icacls.exe"),
            [destinationDirectory, "/inheritance:r", "/grant:r", $"*{sid}:(OI)(CI)F", "*S-1-5-32-544:(OI)(CI)F"], cancellationToken).ConfigureAwait(false);
        if (aclExit != 0) throw new IOException("Could not protect WLAN export directory.");
        var executable = Path.Join(Environment.SystemDirectory, "netsh.exe");
        var arguments = new[] { "wlan", "export", "profile", "key=clear", $"folder={destinationDirectory}" };
        var exitCode = await commandRunner.RunAsync(executable, arguments, cancellationToken).ConfigureAwait(false);
        if (exitCode != 0)
            throw new IOException($"netsh WLAN export failed with exit code {exitCode}.");
    }
}

public sealed record HandoffRequest(
    string Locale,
    string WindowsVersion,
    IReadOnlyDictionary<string, IReadOnlyList<string>> Profiles,
    bool IncludeWlan,
    IReadOnlyDictionary<string, byte[]>? CredentialEnvelopes = null);

public sealed class HandoffWriter(IWlanProfileExporter wlanExporter, string? systemDriveRoot = null, string? outputPath = null)
{
    private static readonly HashSet<string> FolderKinds =
        ["Documents", "Pictures", "Music", "Videos", "Downloads", "Desktop", "Firefox"];
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        DefaultIgnoreCondition = JsonIgnoreCondition.Never,
    };

    // The application uses the OS system directory, never a user-entered path.
    private readonly string _root = Path.GetFullPath(systemDriveRoot
        ?? Path.GetPathRoot(Environment.SystemDirectory)
        ?? throw new InvalidOperationException("Windows system drive is unavailable."));

    public async Task WriteAsync(HandoffRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        Validate(request);
        var target = Path.GetFullPath(outputPath ?? Path.Join(_root, "WinDoesNotHandoff"));
        var parent = Path.GetDirectoryName(target) ?? throw new IOException("Invalid output path.");
        var pending = Path.Join(parent, ".WinDoesNotHandoff-" + Guid.NewGuid().ToString("N"));
        var backup = Path.Join(parent, ".WinDoesNotHandoff-old-" + Guid.NewGuid().ToString("N"));
        var previousMoved = false;
        var installed = false;
        try
        {
            Directory.CreateDirectory(pending);
            if (request.IncludeWlan)
            {
                var wlan = Path.Join(pending, "wlan");
                Directory.CreateDirectory(wlan);
                await wlanExporter.ExportAsync(wlan, cancellationToken).ConfigureAwait(false);
                SanitizeExports(wlan);
            }

            if (request.CredentialEnvelopes is not null)
                foreach (var (name, envelope) in request.CredentialEnvelopes)
                {
                    if (name is not ("chromium-chrome.igcred" or "chromium-edge.igcred" or "chromium-brave.igcred"))
                        throw new ArgumentException("Invalid credential envelope name.");
                    await File.WriteAllBytesAsync(Path.Join(pending, name), envelope, cancellationToken).ConfigureAwait(false);
                }

            // The manifest is the final file inside the complete pending tree.
            var manifest = new
            {
                schema = 1,
                locale = request.Locale,
                windows_version = request.WindowsVersion,
                profiles = request.Profiles,
                wlan = request.IncludeWlan,
            };
            var json = JsonSerializer.SerializeToUtf8Bytes(manifest, JsonOptions);
            if (json.Length > 64 * 1024)
                throw new InvalidDataException("Handoff manifest exceeds 64 KiB.");
            await File.WriteAllBytesAsync(Path.Join(pending, "manifest.json"), json, cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();

            if (Directory.Exists(target))
            {
                if ((File.GetAttributes(target) & FileAttributes.ReparsePoint) != 0)
                    throw new IOException("Existing handoff is a reparse point.");
                foreach (var entry in Directory.EnumerateFileSystemEntries(target))
                {
                    var attr = File.GetAttributes(entry);
                    if ((attr & FileAttributes.ReparsePoint) != 0)
                        throw new IOException("Existing handoff contains a link.");
                    if (Path.GetFileName(entry) is "chromium-chrome.igcred" or "chromium-edge.igcred" or "chromium-brave.igcred")
                    {
                        if ((attr & FileAttributes.Directory) != 0) throw new IOException("Invalid credential envelope.");
                        continue;
                    }
                    if (Path.GetFileName(entry) == "manifest.json" && (attr & FileAttributes.Directory) == 0)
                        continue;
                    if (Path.GetFileName(entry) != "wlan" || (attr & FileAttributes.Directory) == 0 ||
                        Directory.EnumerateFileSystemEntries(entry).Any(file =>
                            (File.GetAttributes(file) & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0 ||
                            !Path.GetFileName(file).StartsWith("WLAN-", StringComparison.Ordinal) ||
                            !Path.GetFileName(file).EndsWith(".xml", StringComparison.Ordinal)))
                        throw new IOException("Existing handoff contains unrelated files.");
                }
                Directory.Move(target, backup);
                previousMoved = true;
            }
            try
            {
                Directory.Move(pending, target);
                installed = true;
            }
            catch
            {
                if (previousMoved)
                {
                    Directory.Move(backup, target);
                    previousMoved = false;
                }
                throw;
            }
        }
        finally
        {
            if (Directory.Exists(pending)) Directory.Delete(pending, recursive: true);
            if (installed && previousMoved && Directory.Exists(backup))
                Directory.Delete(backup, recursive: true);
        }
    }

    private void Validate(HandoffRequest request)
    {
        if (request.Profiles is null)
            throw new ArgumentException("Handoff profiles are required.", nameof(request));
        if (string.IsNullOrWhiteSpace(request.Locale) ||
            !System.Text.RegularExpressions.Regex.IsMatch(request.Locale,
                @"\A[A-Za-z]{2,3}(?:_[A-Za-z]{2})?(?:\.UTF-8)?\z"))
            throw new ArgumentException("Invalid handoff locale.", nameof(request));
        if (!System.Text.RegularExpressions.Regex.IsMatch(request.WindowsVersion,
                @"\A\d{1,3}(?:\.\d{1,5}){1,3}\z"))
            throw new ArgumentException("Invalid Windows version.", nameof(request));
        var users = Path.Join(_root, "Users");
        if (Directory.Exists(users) && (File.GetAttributes(users) & FileAttributes.ReparsePoint) != 0)
            throw new ArgumentException("Users directory is a reparse point.", nameof(request));
        var exactUserNames = Directory.Exists(users)
            ? Directory.EnumerateDirectories(users).Select(Path.GetFileName)
                .OfType<string>().ToHashSet(StringComparer.Ordinal)
            : new HashSet<string>(StringComparer.Ordinal);
        foreach (var (name, folders) in request.Profiles)
        {
            if (string.IsNullOrWhiteSpace(name) || name is "." or ".." ||
                name.IndexOfAny(['/', '\\', ':']) >= 0 || name.Any(char.IsControl) ||
                !exactUserNames.Contains(name) ||
                (File.GetAttributes(Path.Join(users, name)) & FileAttributes.ReparsePoint) != 0 ||
                folders is null || folders.Any(folder => !FolderKinds.Contains(folder)) ||
                folders.Distinct(StringComparer.Ordinal).Count() != folders.Count)
                throw new ArgumentException("Invalid handoff profile selection.", nameof(request));
        }
    }

    private static void SanitizeExports(string wlan)
    {
        var files = Directory.EnumerateFileSystemEntries(wlan)
            .OrderBy(Path.GetFileName, StringComparer.OrdinalIgnoreCase)
            .ThenBy(Path.GetFileName, StringComparer.Ordinal)
            .ToArray();
        foreach (var file in files)
        {
            var attributes = File.GetAttributes(file);
            if ((attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0 ||
                !Path.GetExtension(file).Equals(".xml", StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Unexpected WLAN export entry.");
        }
        var targets = new List<(string Temporary, string Destination)>();
        var usedNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (file, index) in files.Select((file, index) => (file, index)))
        {
            // Names are derived from netsh output, and constrained to one filename.
            var name = Path.GetFileNameWithoutExtension(file);
            if (name.StartsWith("WLAN-", StringComparison.OrdinalIgnoreCase))
                name = name[5..];
            var safe = new string(name.Where(c => char.IsLetterOrDigit(c) || c is '-' or '_').Take(64).ToArray());
            if (safe.Length == 0) safe = "profile";
            var filename = $"WLAN-{safe}.xml";
            var suffix = 1;
            while (!usedNames.Add(filename))
                filename = $"WLAN-{safe}-{suffix++}.xml";
            var temporary = Path.Join(wlan, $".export-{index}.tmp");
            File.Move(file, temporary);
            targets.Add((temporary, Path.Join(wlan, filename)));
        }
        foreach (var (temporary, destination) in targets)
            File.Move(temporary, destination);
    }
}
