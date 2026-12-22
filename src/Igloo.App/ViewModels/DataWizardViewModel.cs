using System.IO;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using Microsoft.Win32;
using Igloo.Core.Abstractions;
using System.Security.Cryptography;
using CommunityToolkit.Mvvm.ComponentModel;
using Igloo.Migration.Chromium;
using Microsoft.Extensions.Logging.Abstractions;

namespace Igloo.App.ViewModels;

public sealed partial class DataWizardViewModel : ObservableObject
{
    public MigrationSetupViewModel Setup { get; }
    public PreflightViewModel Preflight { get; }
    private readonly FileStagingViewModel _staging;
    [ObservableProperty] private int _stage = 1;
    [ObservableProperty] private bool _includePasswords;
    [ObservableProperty] private bool _busy;
    [ObservableProperty] private string? _error;
    [ObservableProperty] private int _skipped;
    public ObservableCollection<DataCheck> Checks { get; } = [];
    public ObservableCollection<DataProfile> Profiles { get; } = [];
    [ObservableProperty] private bool _loadingChecks = true;
    [ObservableProperty] private bool _loadingSizes = true;
    public bool HasSkipped => Skipped > 0;
    public string TotalSize => LoadingSizes ? T("Data.Calculating") : ByteFormat.Format(Profiles.Sum(p => p.SelectedBytes));
    public int AccountCount => Profiles.Count(p => p.Selection.SelectedKinds().Count > 0);
    public int FolderCount => Profiles.Sum(p => p.Selection.SelectedKinds().Count);
    public string Summary => Fmt(T("Data.Summary"), AccountCount, FolderCount, TotalSize);
    // Formatting templates come from the localised resources; format with the user's culture.
#pragma warning disable CA1863 // the templates are few and used once per page
    private static string Fmt(string template, params object[] args) => string.Format(System.Globalization.CultureInfo.CurrentCulture, template, args);
#pragma warning restore CA1863
    private static int ToInt(object value) => Convert.ToInt32(value, System.Globalization.CultureInfo.InvariantCulture);
    private static string T(string key)
    {
        var app = Application.Current;
        if (app is null) return key;
        return app.Dispatcher.CheckAccess() ? app.TryFindResource(key) as string ?? key : app.Dispatcher.Invoke(() => app.TryFindResource(key) as string ?? key);
    }

    public async Task LoadDetailsAsync()
    {
        LoadingChecks = true;
        var checksTask = Task.Run(CollectChecks);
        if (Profiles.Count == 0)
        {
            foreach (var selection in Setup.HandoffProfiles)
            {
                var profile = new DataProfile(selection);
                profile.PropertyChanged += (_, _) => RefreshSummary();
                Profiles.Add(profile);
            }
            _ = LoadSizesAsync();
        }
        var checks = await checksTask;
        Checks.Clear();
        foreach (var check in checks) Checks.Add(check);
        LoadingChecks = false;
    }

    private async Task LoadSizesAsync()
    {
        LoadingSizes = true;
        foreach (var profile in Profiles)
            foreach (var folder in profile.Folders)
            {
                var size = await Task.Run(() => FolderSize(folder.Path));
                folder.SetSize(size);
                RefreshSummary();
            }
        LoadingSizes = false;
        RefreshSummary();
    }
    private void RefreshSummary()
    {
        OnPropertyChanged(nameof(TotalSize)); OnPropertyChanged(nameof(Summary));
        OnPropertyChanged(nameof(AccountCount)); OnPropertyChanged(nameof(FolderCount));
    }
    private static long? FolderSize(string path)
    {
        long total = 0; bool incomplete = false;
        if (!Directory.Exists(path)) return 0;
        var pending = new Stack<string>(); pending.Push(path);
        while (pending.Count > 0)
        {
            try
            {
                foreach (var entry in new DirectoryInfo(pending.Pop()).EnumerateFileSystemInfos())
                {
                    if ((entry.Attributes & FileAttributes.ReparsePoint) != 0) continue;
                    if (entry is DirectoryInfo dir) pending.Push(dir.FullName);
                    else if (entry is FileInfo file) total += file.Length;
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException) { incomplete = true; }
        }
        return incomplete ? null : total;
    }
    private List<DataCheck> CollectChecks()
    {
        var result = new List<DataCheck>();
        var report = Preflight.Report;
        var bit = report?.BitLocker;
        result.Add(new(T("Data.BitLocker"), report is null ? T("Data.Unavailable") : Application.Current.Dispatcher.Invoke(() => Preflight.BitLockerDisplay),
            bit is not null and not BitLockerState.NotEncrypted ? T("Data.BitHint") : "", bit != BitLockerState.NotEncrypted));
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Session Manager\Power");
            using var power = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Power");
            var fast = key?.GetValue("HiberbootEnabled"); var hibernate = power?.GetValue("HibernateEnabled");
            var active = ToInt(fast ?? 0) != 0 || ToInt(hibernate ?? 0) != 0;
            result.Add(new(T("Data.Power"), fast is null || hibernate is null ? T("Data.Unavailable") :
                Fmt(T("Data.PowerState"), T(ToInt(fast) != 0 ? "Data.On" : "Data.Off"), T(ToInt(hibernate) != 0 ? "Data.On" : "Data.Off")),
                active ? T("Data.PowerHint") : "", active || fast is null || hibernate is null));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException) { result.Add(new(T("Data.Power"), T("Data.Unavailable"), "", true)); }
        result.Add(new(T("Data.Firmware"), report is null ? T("Data.Unavailable") : report.IsUefi ? "UEFI" : "BIOS", "", report is null));
        try { var drive = new DriveInfo(Path.GetPathRoot(Environment.SystemDirectory)!); result.Add(new(T("Data.Space"), Fmt(T("Data.Free"), ByteFormat.Format(drive.AvailableFreeSpace)), "", false)); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { result.Add(new(T("Data.Space"), T("Data.Unavailable"), "", true)); }
        result.Add(new(T("Data.Windows"), Environment.OSVersion.Version.Build >= 22000 ? "Windows 11" : "Windows 10", "", false));
        if (GetSystemPowerStatus(out var status) && status.BatteryFlag != 128 && status.BatteryFlag != 255)
            result.Add(new(T("Data.Battery"), status.ACLineStatus == 1 ? T("Data.Plugged") : status.ACLineStatus == 0 ? T("Data.OnBattery") : T("Data.Unavailable"), status.ACLineStatus == 0 ? T("Data.BatteryHint") : "", status.ACLineStatus != 1));
        return result;
    }
    [StructLayout(LayoutKind.Sequential)] private struct PowerStatus { public byte ACLineStatus, BatteryFlag, BatteryLifePercent, SystemStatusFlag; public uint BatteryLifeTime, BatteryFullLifeTime; }
    [DllImport("kernel32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool GetSystemPowerStatus(out PowerStatus status);
    public void OpenHandoff() => Process.Start(new ProcessStartInfo(HandoffPath) { UseShellExecute = true });
    partial void OnSkippedChanged(int value) => OnPropertyChanged(nameof(HasSkipped));
    public string Password { get; private set; } = "";
    public string Confirmation { get; private set; } = "";
    public string HandoffPath { get; } = Path.Join(Path.GetPathRoot(Environment.SystemDirectory), "WinDoesNotHandoff");
    public bool CanAdvance => !Busy && (Stage != 2 || !IncludePasswords || (Password.Length >= 8 && Password == Confirmation));
    public DataWizardViewModel(MigrationSetupViewModel setup, PreflightViewModel preflight, FileStagingViewModel staging)
        => (Setup, Preflight, _staging) = (setup, preflight, staging);
    public void SetPasswords(string password, string confirmation)
    { Password = password; Confirmation = confirmation; OnPropertyChanged(nameof(CanAdvance)); }
    partial void OnIncludePasswordsChanged(bool value) => OnPropertyChanged(nameof(CanAdvance));
    partial void OnBusyChanged(bool value) => OnPropertyChanged(nameof(CanAdvance));
    partial void OnStageChanged(int value) => OnPropertyChanged(nameof(CanAdvance));
    public async Task ExportAsync()
    {
        Busy = true; Error = null; Skipped = 0;
        try
        {
            var envelopes = new Dictionary<string, byte[]>();
            if (IncludePasswords)
            {
                var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                foreach (var (name, path) in new[] { ("chrome", "Google/Chrome/User Data"), ("edge", "Microsoft/Edge/User Data"), ("brave", "BraveSoftware/Brave-Browser/User Data") })
                {
                    var root = Path.Join(local, path);
                    if (!Directory.Exists(root)) continue;
                    var result = await Task.Run(() => ChromiumCredentialExtractor.Extract(root, NullLogger.Instance));
                    Skipped += result.SkippedAppBoundEntries;
                    if (result.Logins.Count == 0) continue;
                    var payload = CredentialProtector.BuildPayload(name, result.Logins);
                    try { envelopes.Add($"chromium-{name}.igcred", CredentialProtector.Protect(payload, Password)); }
                    finally { CryptographicOperations.ZeroMemory(payload); }
                }
            }
            await _staging.WriteDataHandoffAsync(Setup, envelopes);
            Password = Confirmation = "";
            Stage = 3;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException or InvalidOperationException or ArgumentException or CryptographicException) { Error = ex.Message; }
        finally { Busy = false; }
    }
}

public sealed record DataCheck(string Title, string Value, string Hint, bool Warning)
{
    public string Glyph => Warning ? "\uE7BA" : "\uE73E";
}

public sealed partial class DataProfile : ObservableObject
{
    public HandoffProfileSelection Selection { get; }
    public string Name => Selection.Name;
    public bool IsCurrent => string.Equals(Name, Path.GetFileName(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)), StringComparison.OrdinalIgnoreCase);
    public ObservableCollection<DataFolder> Folders { get; } = [];
    public long SelectedBytes => Folders.Where(f => f.IsSelected).Sum(f => f.Bytes ?? 0);
    public DataProfile(HandoffProfileSelection selection)
    {
        Selection = selection;
        var root = Path.Join(Path.GetPathRoot(Environment.SystemDirectory), "Users", Name);
        foreach (var kind in new[] { "Documents", "Downloads", "Pictures", "Desktop", "Music", "Videos", "Firefox" })
        {
            var path = kind == "Firefox" ? Path.Join(root, "AppData", "Roaming", "Mozilla", "Firefox") : Path.Join(root, kind);
            var folder = new DataFolder(selection, kind, path);
            folder.PropertyChanged += (_, _) => OnPropertyChanged(nameof(SelectedBytes));
            Folders.Add(folder);
        }
    }
}
public sealed partial class DataFolder : ObservableObject
{
    private readonly HandoffProfileSelection _selection;
    public string Kind { get; }
    public string Path { get; }
    public string Label => Application.Current?.TryFindResource("Data.Folder." + Kind) as string ?? Kind;
    [ObservableProperty] private long? _bytes;
    [ObservableProperty] private bool _calculated;
    public string Size => !Calculated ? (Application.Current?.TryFindResource("Data.Calculating") as string ?? "…") : Bytes is long n ? ByteFormat.Format(n) : (Application.Current?.TryFindResource("Data.Incomplete") as string ?? "—");
    public bool IsSelected { get => (bool)(_selection.GetType().GetProperty("Include" + Kind)?.GetValue(_selection) ?? false); set { _selection.GetType().GetProperty("Include" + Kind)?.SetValue(_selection, value); OnPropertyChanged(); } }
    public DataFolder(HandoffProfileSelection selection, string kind, string path) => (_selection, Kind, Path) = (selection, kind, path);
    public void SetSize(long? size) { Bytes = size; Calculated = true; OnPropertyChanged(nameof(Size)); }
}
