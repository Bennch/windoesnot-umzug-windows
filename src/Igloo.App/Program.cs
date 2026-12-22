using System.IO;
using System.Runtime.CompilerServices;

namespace Igloo.App;

#pragma warning disable CA1031 // Top-level crash diagnostics must retain unexpected exceptions.
internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        if (args.Contains("--export-only", StringComparer.OrdinalIgnoreCase))
            return HeadlessExport.RunAsync(args).GetAwaiter().GetResult();
        RecordStage("entry");
        AppDomain.CurrentDomain.UnhandledException += (_, e) => RecordFailure(e.ExceptionObject as Exception);
        RunApplication();
        return 0;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void RunApplication()
    {
        try
        {
            var app = new IglooApp();
            RecordStage("application created");
            app.InitializeComponent();
            RecordStage("resources loaded");
            app.Run();
        }
        catch (Exception ex)
        {
            RecordFailure(ex);
            throw;
        }
    }

    internal static void RecordStage(string stage)
    {
        try
        {
            var directory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "WinDoesNotSetup", "logs");
            Directory.CreateDirectory(directory);
            File.AppendAllText(Path.Combine(directory, "startup-trace.log"), $"{DateTimeOffset.Now:O} WD-DIAG-20261114-B pid={Environment.ProcessId} exe={Environment.ProcessPath} {stage}\n");
        }
        catch (Exception) { }
    }

    private static void RecordFailure(Exception? exception)
    {
        try
        {
            var directory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "WinDoesNotSetup", "logs");
            Directory.CreateDirectory(directory);
            File.AppendAllText(Path.Combine(directory, "startup-error.log"), $"{DateTimeOffset.Now:O}\n{exception}\n");
        }
        catch (Exception)
        {
            // Preserve the original exception if diagnostics cannot be written.
        }
    }
}
