using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using Igloo.Migration;

namespace Igloo.App;

internal static partial class HeadlessExport
{
    private static readonly string[] Kinds = ["Documents", "Pictures", "Music", "Videos", "Downloads", "Desktop", "Firefox"];
    private static readonly string[] Excluded = ["Default", "Public", "All Users", "Default User", "systemprofile", "LocalService", "NetworkService"];

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool AttachConsole(int processId);

    internal static Task<int> RunAsync(string[] args)
        => RunCoreAsync(args, null, new NetshWlanProfileExporter(), true);

    internal static async Task<int> RunCoreAsync(string[] args, string? systemRoot, IWlanProfileExporter exporter, bool attachConsole = false)
    {
        if (attachConsole && OperatingSystem.IsWindows()) AttachConsole(-1);
        string? profile = null, folders = null, output = null, log = null;
        bool unattended = false, wlan = false;
        try
        {
            for (var i = 0; i < args.Length; i++)
            {
                var arg = args[i].ToUpperInvariant();
                if (arg == "--EXPORT-ONLY") continue;
                if (arg == "--UNATTENDED") { unattended = true; continue; }
                if (arg == "--INCLUDE-WLAN") { wlan = true; continue; }
                if (arg is not ("--PROFILE" or "--FOLDERS" or "--OUTPUT" or "--LOG") || ++i >= args.Length)
                    throw new ArgumentException("Invalid or incomplete argument.");
                switch (arg)
                {
                    case "--PROFILE": profile = args[i]; break;
                    case "--FOLDERS": folders = args[i]; break;
                    case "--OUTPUT": output = args[i]; break;
                    case "--LOG": log = args[i]; break;
                }
            }
            if (!unattended || string.IsNullOrWhiteSpace(profile)) throw new ArgumentException("--unattended and --profile are required.");
            var wanted = (folders ?? string.Join(',', Kinds.Take(6))).Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
            if (wanted.Length == 0 || wanted.Any(x => !Kinds.Contains(x, StringComparer.Ordinal)) || wanted.Distinct(StringComparer.Ordinal).Count() != wanted.Length)
                throw new ArgumentException("Invalid folder selection; use canonical English names.");
            var root = systemRoot ?? Path.GetPathRoot(Environment.SystemDirectory) ?? throw new IOException("System drive unavailable.");
            var users = Path.Join(root, "Users");
            var selected = new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal);
            foreach (var dir in new DirectoryInfo(users).EnumerateDirectories())
            {
                if (Excluded.Contains(dir.Name, StringComparer.OrdinalIgnoreCase) || (dir.Attributes & FileAttributes.ReparsePoint) != 0 ||
                    !(profile.Equals("all", StringComparison.OrdinalIgnoreCase) || profile.Equals(dir.Name, StringComparison.OrdinalIgnoreCase))) continue;
                var found = wanted.Where(kind => Exists(dir.FullName, kind)).ToArray();
                if (found.Length != 0) selected.Add(dir.Name, found);
            }
            if (selected.Count == 0) throw new ArgumentException("Nothing selected or no matching profile.");
            var culture = CultureInfo.CurrentCulture.Name.Replace('-', '_');
            if (!System.Text.RegularExpressions.Regex.IsMatch(culture, @"\A[A-Za-z]{2,3}(?:_[A-Za-z]{2})?\z")) culture = "en_US";
            await new HandoffWriter(exporter, root, output).WriteAsync(
                new HandoffRequest(culture, Environment.OSVersion.Version.ToString(), selected, wlan));
            Write("Export complete.", log);
            return 0;
        }
        catch (ArgumentException ex) { Write(ex.Message, log); return 2; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException or InvalidOperationException)
        { Write("Export failed (check destination permissions): " + ex.Message, log); return 3; }
    }

    private static bool Exists(string profile, string kind)
    {
        var components = kind == "Firefox" ? new[] { "AppData", "Roaming", "Mozilla", "Firefox" } : [kind];
        var path = profile;
        foreach (var component in components)
        {
            path = Path.Join(path, component);
            if (!Directory.Exists(path) || (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0) return false;
        }
        return kind != "Firefox" || File.Exists(Path.Join(path, "profiles.ini"));
    }

    private static void Write(string message, string? log)
    {
        try { Console.Error.WriteLine(message); } catch (IOException) { }
        if (log is null) return;
        try { File.AppendAllText(log, message + Environment.NewLine); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }
}
