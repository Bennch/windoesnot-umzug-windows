using Igloo.Core.Abstractions;
using Microsoft.Extensions.Logging;

namespace Igloo.Migration;

public sealed partial class FileStagingService : IFileStagingService
{
    private readonly ILogger<FileStagingService> _logger;

    public FileStagingService(ILogger<FileStagingService> logger)
    {
        _logger = logger;
    }

    // Enumeration options used for both scan and (implicitly) copy phases:
    //   • Inaccessible directories fail the scan instead of silently losing data.
    //   • AttributesToSkip    - skip NTFS junction points and symlinks.
    //     Windows places junctions like "My Music", "My Pictures", "My Videos" inside
    //     Documents; following them either duplicates data or raises UnauthorizedAccessException.
    //     We do NOT add Hidden/System here so that user dotfiles and hidden config folders
    //     are included when the user explicitly selects a folder to stage.
    private static readonly EnumerationOptions ScanOptions = new()
    {
        RecurseSubdirectories = true,
        IgnoreInaccessible = false,
        AttributesToSkip = FileAttributes.ReparsePoint,
    };

    public async Task<FileStagingResult> StageAsync(
        FileStagingRequest request,
        IProgress<FileStagingProgress>? progress,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (string.IsNullOrWhiteSpace(request.DistroId) ||
            request.DistroId is "." or ".." ||
            request.DistroId.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not '-' and not '_'))
            throw new ArgumentException("Invalid staging identifier.", nameof(request));

        var stagingRoot = Path.Join(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Igloo", "staging", request.DistroId);

        var pending = stagingRoot + ".pending-" + Guid.NewGuid().ToString("N");
        var backup = stagingRoot + ".previous-" + Guid.NewGuid().ToString("N");
        Directory.CreateDirectory(pending);

        progress?.Report(new FileStagingProgress(FileStagingPhase.Scanning, 0, 0, "Scanning files…"));
        var folders = request.MappedFolders ?? request.FolderPaths
            .Select(path => new StagingFolder(path, Path.GetFileName(path)))
            .ToArray();
        try
        {
            var (jobs, totalBytes) = ScanFolders(folders, pending, request.MappedFolders is not null, ct);
            LogStagingStart(jobs.Count, totalBytes, request.FolderPaths.Count, stagingRoot);
            long bytesCopied = await CopyJobsAsync(jobs, totalBytes, progress, ct).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
            bool hadPrevious = Directory.Exists(stagingRoot);
            if (hadPrevious)
            {
                if ((File.GetAttributes(stagingRoot) & FileAttributes.ReparsePoint) != 0)
                    throw new IOException("Existing staging directory is a link.");
                Directory.Move(stagingRoot, backup);
            }
            try { Directory.Move(pending, stagingRoot); }
            catch
            {
                if (hadPrevious) Directory.Move(backup, stagingRoot);
                throw;
            }
            if (hadPrevious)
            {
                try { Directory.Delete(backup, recursive: true); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                { _logger.LogWarning(ex, "Could not remove previous staging directory {Dir}", backup); }
            }
            LogStagingComplete(bytesCopied, jobs.Count);
            return new FileStagingResult(stagingRoot, bytesCopied, jobs.Count);
        }
        finally
        {
            if (Directory.Exists(pending)) Directory.Delete(pending, recursive: true);
        }
    }

    
    private (List<(string Source, string Destination)> Jobs, long TotalBytes) ScanFolders(
        IReadOnlyList<StagingFolder> folderPaths, string stagingRoot, bool validateTargets, CancellationToken ct)
    {
        var jobs = new List<(string Source, string Destination)>();
        long totalBytes = 0;

        foreach (var mapped in folderPaths)
        {
            ct.ThrowIfCancellationRequested();
            var folder = mapped.SourcePath;

            if (!Directory.Exists(folder))
            {
                LogSkippingMissingFolder(folder);
                continue;
            }

            if (validateTargets && mapped.TargetName is not ("Pictures" or "Documents" or "Downloads" or "Music" or "Videos" or "Desktop" or "Bilder" or "Dokumente" or "Musik" or "Schreibtisch"))
                throw new ArgumentException("Unsupported target folder name", nameof(folderPaths));
            var destRoot = Path.Join(stagingRoot, "files", mapped.TargetName);

            foreach (var file in Directory.EnumerateFiles(folder, "*", ScanOptions))
            {
                ct.ThrowIfCancellationRequested();

                var relPath = Path.GetRelativePath(folder, file);
                jobs.Add((file, Path.Join(destRoot, relPath)));

                totalBytes += TryGetFileLength(file);
            }
        }

        return (jobs, totalBytes);
    }

    
    private static long TryGetFileLength(string file)
    {
        try
        {
            return new FileInfo(file).Length;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            return 0;
        }
    }

    
    private static async Task<long> CopyJobsAsync(
        List<(string Source, string Destination)> jobs, long totalBytes,
        IProgress<FileStagingProgress>? progress, CancellationToken ct)
    {
        long bytesCopied = 0;
        const int BufSize = 128 * 1024;
        var buffer = new byte[BufSize];

        foreach (var (src, dst) in jobs)
        {
            ct.ThrowIfCancellationRequested();

            progress?.Report(new FileStagingProgress(
                FileStagingPhase.Copying,
                bytesCopied,
                totalBytes,
                Path.GetFileName(src)));

            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(dst)!);

                using var inStream = new FileStream(
                    // Do not knowingly copy a file while another process may
                    // modify it: fail the staging operation instead.
                    src, FileMode.Open, FileAccess.Read, FileShare.Read,
                    BufSize, useAsync: true);
                using var outStream = new FileStream(
                    dst, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                    BufSize, useAsync: true);

                int read;
                while ((read = await inStream.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
                {
                    await outStream.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
                    bytesCopied += read;
                }

                // Flush here so the synchronous Dispose below has nothing left to write.
                await outStream.FlushAsync(ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                throw new IOException($"Could not copy selected file: {src}", ex);
            }
        }

        return bytesCopied;
    }

    [LoggerMessage(Level = LogLevel.Information,
        Message = "Staging {Count} file(s) (~{Bytes} bytes) from {Folders} folder(s) to {Dir}")]
    private partial void LogStagingStart(int count, long bytes, int folders, string dir);

    [LoggerMessage(Level = LogLevel.Information,
        Message = "Staging complete: {Bytes} bytes copied in {Count} file(s)")]
    private partial void LogStagingComplete(long bytes, int count);

    [LoggerMessage(Level = LogLevel.Debug, Message = "Skipping non-existent folder {Folder}")]
    private partial void LogSkippingMissingFolder(string folder);

}
