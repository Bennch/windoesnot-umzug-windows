using System.Globalization;
using System.IO;
using System.Net.Http;
using System.Runtime.Versioning;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;
using Igloo.App.ViewModels;
using Igloo.Core.Abstractions;
using Igloo.Core.Plugins;
using Igloo.Core.Services;
using Igloo.Iso;
using Igloo.Migration;
using Igloo.Preflight;
using Igloo.UsbWriter;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Serilog;

namespace Igloo.App;

public partial class IglooApp : Application
{
    private IHost? _host;
    internal static bool IsLightTheme { get; private set; }

    protected override async void OnStartup(StartupEventArgs e)
    {
        Program.RecordStage("OnStartup entered");
        base.OnStartup(e);

        ApplyWindowsTheme();
        ApplyWindowsLanguage();
        _host = BuildHost();
        Program.RecordStage("host built");

        // Log unhandled exceptions so any crash leaves a diagnosable record  but
        // do NOT swallow them, and do NOT force software rendering. An earlier
        // attempt to "survive" WPF render faults that way masked nothing and made
        // the whole UI run on the CPU (slideshow-slow on real GPUs). Reverted:
        // fail loudly, keep hardware acceleration, fix the actual root cause.
        DispatcherUnhandledException += (_, args) =>
            Log.Fatal(args.Exception, "Unhandled dispatcher exception");

        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
        {
            Log.Fatal(args.ExceptionObject as Exception,
                "Unhandled AppDomain exception (terminating: {IsTerminating})", args.IsTerminating);
            Log.CloseAndFlush();
        };

        TaskScheduler.UnobservedTaskException += (_, args) =>
        {
            Log.Error(args.Exception, "Unobserved task exception");
            args.SetObserved();
        };

        await _host.StartAsync();
        Program.RecordStage("host started");
        Log.Information("Igloo starting up");

        var distrosDir = FindDistrosDirectory();

        // Load distro catalog (JSON manifests → DistroLoader.LoadedDistros).
        var loader = _host.Services.GetRequiredService<DistroLoader>();
        loader.Load(distrosDir);

        var language = UiLanguage();
        var releaseCache = Path.Join(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "WinDoesNot", "releases.json");
        var releaseClient = _host.Services.GetRequiredService<IHttpClientFactory>().CreateClient("releases");
        Program.RecordStage("release request begin");
        var releaseIso = await WinDoesNotReleaseFeed.LoadAsync(releaseClient, language, releaseCache);
        Program.RecordStage("release request complete");
        if (releaseIso is not null)
            loader.ApplyWinDoesNotIso(releaseIso);
        else
            Log.Warning("No validated WinDoesNot release metadata is available");

        // Load distro plugin DLLs (IDistroPlugin implementations → DistroRegistry).
        Program.RecordStage("plugin loading begin");
        await _host.Services.GetRequiredService<DistroRegistry>().LoadAsync(distrosDir);
        Program.RecordStage("window resolution begin");

        _host.Services.GetRequiredService<MainWindow>().Show();
        Program.RecordStage("window shown");
    }

    private static void ApplyWindowsTheme()
    {
        // WinDoesNot Setup is dark-only (like the WinDoesNot Store). Swapping dictionaries
        // after load mixed StaticResource (dark) and DynamicResource (light) brushes.
        IsLightTheme = false;
    }

    // The window language follows Windows; WINDOESNOT_SETUP_LANG=de|en overrides it for screenshots and tests.
    private static string UiLanguage()
    {
        var forced = Environment.GetEnvironmentVariable("WINDOESNOT_SETUP_LANG");
        if (forced is "de" or "en") return forced;
        return CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "de" ? "de" : "en";
    }

    private void ApplyWindowsLanguage()
    {
        if (UiLanguage() != "de") return;
        var dictionaries = Resources.MergedDictionaries;
        var english = dictionaries.FirstOrDefault(dictionary =>
            dictionary.Source?.OriginalString.EndsWith("Localization/Strings.en.xaml", StringComparison.OrdinalIgnoreCase) == true);
        if (english is null)
            throw new InvalidOperationException("English localization resources not found.");
        dictionaries[dictionaries.IndexOf(english)] = new ResourceDictionary
        {
            Source = new Uri("Localization/Strings.de.xaml", UriKind.Relative),
        };
    }

    protected override async void OnExit(ExitEventArgs e)
    {
        if (_host is not null)
        {
            await _host.StopAsync();
            _host.Dispose();
        }
        Log.CloseAndFlush();
        base.OnExit(e);
    }

    private static IHost BuildHost() =>
        Host.CreateDefaultBuilder()
            .UseSerilog((_, cfg) => cfg
                .MinimumLevel.Debug()
                .WriteTo.File(
                    path: Path.Join(
                        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                        "WinDoesNotSetup", "logs", "windoesnot-setup-.log"),
                    rollingInterval: RollingInterval.Day,
                    retainedFileCountLimit: 14,
                    formatProvider: CultureInfo.InvariantCulture,
                    outputTemplate: "{Timestamp:yyyy-MM-dd HH:mm:ss.fff zzz} [{Level:u3}] {SourceContext}: {Message:lj}{NewLine}{Exception}"))
            .ConfigureServices(RegisterServices)
            .Build();

    [SupportedOSPlatform("windows")]
    private static void RegisterServices(IServiceCollection services)
    {
        // HTTP client used for ISO downloads (large files - no timeout).
        services.AddHttpClient("iso", client =>
        {
            client.DefaultRequestHeaders.UserAgent.ParseAdd("iGloo/0.0.1-alpha");
            client.Timeout = Timeout.InfiniteTimeSpan;
        });
        services.AddHttpClient("releases", client =>
        {
            client.DefaultRequestHeaders.UserAgent.ParseAdd("WinDoesNot-Setup/0.1");
            client.Timeout = TimeSpan.FromSeconds(10);
        });

        // Core services
        services.AddSingleton<IPreflightChecker, WindowsPreflightChecker>();
        services.AddSingleton<ILinuxRemovalService, LinuxRemovalService>();
        services.AddSingleton<IPartitionResizeService, PartitionResizeService>();
        services.AddSingleton<IDirectInstallService, DirectInstallService>();
        services.AddSingleton<IIsoAcquisitionService, IsoAcquisitionService>();
        services.AddSingleton<IFileStagingService, FileStagingService>();
        services.AddSingleton<IUsbWriterService, UsbWriterService>();
        services.AddSingleton<DistroLoader>();
        services.AddSingleton<DistroRegistry>();

        // ViewModels - singletons so wizard state is preserved when navigating back
        services.AddSingleton<WelcomeViewModel>();
        services.AddSingleton<PreflightViewModel>();
        services.AddSingleton<DistroSelectionViewModel>();
        services.AddSingleton<IsoAcquisitionViewModel>();
        services.AddSingleton<MigrationSetupViewModel>();
        services.AddSingleton<DiskSelectionViewModel>();
        services.AddSingleton<DirectInstallViewModel>();
        services.AddSingleton<FileStagingViewModel>();
        services.AddSingleton<UsbWriterViewModel>();
        services.AddSingleton<MainWindowViewModel>();

        // Views
        services.AddSingleton<MainWindow>();
    }

    private static string FindDistrosDirectory()
    {
        var adjacent = Path.Join(AppContext.BaseDirectory, "distros");
        if (Directory.Exists(adjacent))
        {
            Log.Information("Distros directory: {Dir} (adjacent to exe)", adjacent);
            return adjacent;
        }

        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            var candidate = Path.Join(dir.FullName, "distros");
            if (Directory.Exists(candidate))
            {
                Log.Information("Distros directory: {Dir} (found via parent walk)", candidate);
                return candidate;
            }
            dir = dir.Parent;
        }

        Log.Warning("Distros directory not found - searched from {Base}. " +
                    "Expected 'distros/' adjacent to the exe or in a parent directory.",
                    AppContext.BaseDirectory);
        return adjacent; // fallback - produces empty catalog
    }
}
