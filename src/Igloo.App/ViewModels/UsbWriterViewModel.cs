using System.Collections.ObjectModel;
using System.Globalization;
using System.Text;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Igloo.Core.Abstractions;
using Microsoft.Extensions.Logging;

namespace Igloo.App.ViewModels;

public sealed partial class UsbWriterViewModel : ObservableObject
{
    private static string T(string key) => Application.Current?.TryFindResource(key) as string ?? key;
    private readonly IUsbWriterService _writer;
    private readonly IPartitionResizeService _resizer;
    private readonly ILogger<UsbWriterViewModel> _logger;

    private string? _isoPath;
    private string? _stagingDirectory;
    private string? _isoSha256;
    private DiskInfo? _targetDisk;
    private DiskInstallMode _installMode = DiskInstallMode.ReplaceDisk;
    private int _linuxSizeGb;

    //   Observable state                            

    [ObservableProperty]
    private ObservableCollection<UsbDriveInfo> _drives = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanWrite))]
    [NotifyPropertyChangedFor(nameof(ShowConfirm))]
    private UsbDriveInfo? _selectedDrive;

    // The user must type a confirmation word before anything is erased.
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanWrite))]
    private string _confirmText = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanWrite))]
    private bool _isEnumerating;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanWrite))]
    [NotifyPropertyChangedFor(nameof(IsCancelable))]
    [NotifyPropertyChangedFor(nameof(ShowConfirm))]
    private bool _isRunning;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowConfirm))]
    private bool _isComplete;
    [ObservableProperty] private bool _hasError;
    [ObservableProperty] private string? _errorMessage;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasGrubPatchNote))]
    private string? _grubPatchNote;

    public bool HasGrubPatchNote => !string.IsNullOrEmpty(GrubPatchNote);

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasErrorDetail))]
    private string? _errorDetail;

    public bool HasErrorDetail => !string.IsNullOrEmpty(ErrorDetail);

    [ObservableProperty] private string? _phaseDisplay;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsCancelable))]
    private UsbWritePhase _currentPhase;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ProgressPercent))]
    [NotifyPropertyChangedFor(nameof(IsProgressIndeterminate))]
    private long _bytesWritten;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ProgressPercent))]
    [NotifyPropertyChangedFor(nameof(IsProgressIndeterminate))]
    private long _bytesTotal;

    //   Derived                                ─

    public bool CanWrite => WinDoesNotFeatureGate.UsbWritingEnabled
        && SelectedDrive is not null && !IsRunning && !IsEnumerating && !IsComplete && ConfirmationTyped;

    partial void OnConfirmTextChanged(string value) => WriteCommand.NotifyCanExecuteChanged();
    partial void OnSelectedDriveChanged(UsbDriveInfo? value) { ConfirmText = ""; WriteCommand.NotifyCanExecuteChanged(); }

    public bool ConfirmationTyped => ConfirmText.Trim().ToUpperInvariant() is "LÖSCHEN" or "LOESCHEN" or "ERASE";

    public bool ShowConfirm => SelectedDrive is not null && !IsRunning && !IsComplete;

    public bool IsCancelable => !IsRunning || CurrentPhase != UsbWritePhase.CreatingOemdrv;

    public double ProgressPercent => BytesTotal > 0 ? BytesWritten * 100.0 / BytesTotal : 0;
    public bool IsProgressIndeterminate => BytesTotal == 0;

    //   Constructor                              ─

    public UsbWriterViewModel(
        IUsbWriterService writer,
        IPartitionResizeService resizer,
        ILogger<UsbWriterViewModel> logger)
    {
        _writer = writer;
        _resizer = resizer;
        _logger = logger;
    }

    //   API called by MainWindowViewModel                   ─

    public void Prepare(
        IsoAcquisitionResult isoResult,
        FileStagingResult? stagingResult,
        DiskInfo? targetDisk = null,
        DiskInstallMode installMode = DiskInstallMode.ReplaceDisk,
        int linuxSizeGb = 0)
    {
        ArgumentNullException.ThrowIfNull(isoResult);

        _isoPath = isoResult.LocalPath;
        _stagingDirectory = stagingResult?.StagingDirectory ?? "";
        _isoSha256 = isoResult.Sha256;
        _targetDisk = targetDisk;
        _installMode = installMode;
        _linuxSizeGb = linuxSizeGb;

        IsComplete = false;
        HasError = false;
        ErrorMessage = null;
        ErrorDetail = null;
        PhaseDisplay = null;
        BytesWritten = 0;
        BytesTotal = 0;
        IsRunning = false;
        CurrentPhase = UsbWritePhase.WritingIso;
        GrubPatchNote = null;
    }

    //   Commands                                

    
    [RelayCommand]
    private async Task RefreshDrivesAsync(CancellationToken ct)
    {
        IsEnumerating = true;
        try
        {
            var found = await _writer.EnumerateDrivesAsync(ct);
            Drives.Clear();
            foreach (var d in found)
                Drives.Add(d);

            SelectedDrive = Drives.Count == 1 ? Drives[0] : null;

            _logger.LogInformation("Drive enumeration complete: {Count} USB drive(s) found", Drives.Count);
        }
        catch (OperationCanceledException)
        {
            _logger.LogDebug("USB drive enumeration cancelled (navigated away)");
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogError(ex, "Failed to enumerate USB drives");
        }
        finally
        {
            IsEnumerating = false;
        }
    }

    [RelayCommand(IncludeCancelCommand = true, CanExecute = nameof(CanWrite))]
    private async Task WriteAsync(CancellationToken ct)
    {
        if (!WinDoesNotFeatureGate.UsbWritingEnabled)
        {
            HasError = true;
            ErrorMessage = T("UsbWriter.Disabled");
            return;
        }
        if (SelectedDrive is null || _isoPath is null || string.IsNullOrEmpty(_isoSha256))
            return;

        IsRunning = true;
        HasError = false;
        ErrorMessage = null;
        ErrorDetail = null;
        BytesWritten = 0;
        BytesTotal = 0;
        PhaseDisplay = T("UsbWriter.Phase.Preparing");

        var progress = new Progress<UsbWriteProgress>(p =>
        {
            BytesWritten = p.BytesWritten;
            BytesTotal = p.BytesTotal;
            CurrentPhase = p.Phase;    // drives IsCancelable and cancel-message logic
            PhaseDisplay = p.Phase switch
            {
                UsbWritePhase.ShrinkingPartition => T("UsbWriter.Phase.Shrinking"),
                UsbWritePhase.WritingIso => T("UsbWriter.Phase.WritingIso"),
                UsbWritePhase.CreatingOemdrv => T("UsbWriter.Phase.CreatingOemdrv"),
                UsbWritePhase.PatchingGrub => T("UsbWriter.Phase.PatchingGrub"),
                UsbWritePhase.CopyingFiles => T("UsbWriter.Phase.CopyingFiles"),
                UsbWritePhase.Complete => T("Phase.Complete"),
                _ => string.Empty,
            };

            // Capture the last GRUB patch message so it is displayed on completion.
            if (p.Phase == UsbWritePhase.PatchingGrub && !string.IsNullOrEmpty(p.Message))
                GrubPatchNote = p.Message;
        });

        try
        {
            //   Step 1-4: Write USB                      ─
            await _writer.WriteAsync(
                SelectedDrive, _isoPath, _isoSha256 ?? "", progress, ct);

            IsComplete = true;
        }
        catch (OperationCanceledException)
        {
            _logger.LogInformation("USB write cancelled at phase {Phase}", CurrentPhase);

            HasError = true;
            ErrorMessage = CurrentPhase == UsbWritePhase.WritingIso
                // Cancelled mid-ISO: the image on the stick is truncated.
                ? T("UsbWriter.CancelledIso")
                // Cancelled after Phase 1 (during file copy): ISO is intact, files incomplete.
                : T("UsbWriter.CancelledFiles");
        }
        catch (UnauthorizedAccessException ex)
        {
            _logger.LogError(ex, "USB write failed - insufficient rights");
            HasError = true;
            ErrorMessage = ex.Message;
            ErrorDetail = BuildErrorDetail(ex);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogError(ex, "USB write failed");
            HasError = true;
            ErrorMessage = ex.Message;
            ErrorDetail = BuildErrorDetail(ex);
        }
        finally
        {
            IsRunning = false;
            if (HasError)
                ConfirmText = "";
        }
    }

    
    [RelayCommand]
    private static void Finish() => Application.Current.Shutdown();

    //   Error formatting                            

    private static string BuildErrorDetail(Exception ex)
    {
        var sb = new StringBuilder();
        var current = ex;
        var depth = 0;

        while (current is not null)
        {
            if (depth > 0)
                sb.AppendLine().AppendLine("  inner exception                ─");

            sb.Append('[').Append(current.GetType().FullName).AppendLine("]");
            sb.AppendLine(current.Message);

            if (current is System.ComponentModel.Win32Exception w32)
                sb.Append("Win32 error code: ").Append(w32.NativeErrorCode)
                  .Append(" (0x").Append(w32.NativeErrorCode.ToString("X8", CultureInfo.InvariantCulture)).AppendLine(")");

            if (!string.IsNullOrWhiteSpace(current.StackTrace))
            {
                sb.AppendLine();
                sb.AppendLine(current.StackTrace);
            }

            current = current.InnerException;
            depth++;
        }

        return sb.ToString().TrimEnd();
    }
}
