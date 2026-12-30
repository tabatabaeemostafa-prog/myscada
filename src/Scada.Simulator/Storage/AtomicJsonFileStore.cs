using System.Text;
using Scada.Simulator.Domain;

namespace Scada.Simulator.Storage;

public enum AtomicReadStatus
{
    NotFound,
    Main,
    Backup,
}

/// <summary>Outcome of reading one JSON file with backup recovery. <see cref="Error"/> is null on a clean main read.</summary>
public sealed record AtomicReadResult(AtomicReadStatus Status, string? Text, string? Error);

/// <summary>
/// Atomic JSON file storage shared by the config and state files:
/// write to a temp file in the same directory, flush to disk, then atomically replace the target while keeping
/// the previous valid version as "&lt;file&gt;.bak". Corrupt or missing main files are recovered from the backup when
/// it validates; leftover "*.tmp-*" files from interrupted writes are ignored. Writes are serialized.
/// </summary>
public sealed class AtomicJsonFileStore
{
    /// <summary>Maximum accepted size of a config/state JSON file; protects the UI from unbounded input.</summary>
    public const int MaxFileBytes = 16 * 1024 * 1024;

    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly Action<string>? _beforeCommit;
    private readonly Action<string>? _beforeRead;

    public AtomicJsonFileStore()
        : this(null, null)
    {
    }

    internal AtomicJsonFileStore(Action<string>? beforeCommit, Action<string>? beforeRead = null)
    {
        _beforeCommit = beforeCommit;
        _beforeRead = beforeRead;
    }

    public static string BackupPath(string path) => path + ".bak";

    public async Task WriteAsync(string path, string json, bool keepBackup = true, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(path))
            throw new ArgumentException("File path must not be empty.", nameof(path));
        ArgumentNullException.ThrowIfNull(json);

        string fullPath;
        try
        {
            fullPath = Path.GetFullPath(path);
        }
        catch (Exception ex) when (IsStorageError(ex))
        {
            throw new StorageException($"Invalid storage path '{path}': {ex.Message}", ex);
        }

        string backupPath = BackupPath(fullPath);
        string directory = Path.GetDirectoryName(fullPath) ?? throw new StorageException($"Cannot determine the directory of '{fullPath}'.");

        await _gate.WaitAsync(ct).ConfigureAwait(false);
        string? tempPath = null;
        try
        {
            try
            {
                Directory.CreateDirectory(directory);
            }
            catch (Exception ex) when (IsStorageError(ex))
            {
                throw new StorageException($"Failed to create directory '{directory}': {ex.Message}", ex);
            }

            tempPath = Path.Combine(directory, $"{Path.GetFileName(fullPath)}.tmp-{Guid.NewGuid():N}");
            byte[] bytes = Utf8NoBom.GetBytes(json);

            try
            {
                await using (var stream = new FileStream(
                                 tempPath,
                                 FileMode.CreateNew,
                                 FileAccess.Write,
                                 FileShare.None,
                                 bufferSize: 4096,
                                 FileOptions.Asynchronous | FileOptions.WriteThrough))
                {
                    await stream.WriteAsync(bytes, ct).ConfigureAwait(false);
                    await stream.FlushAsync(ct).ConfigureAwait(false);
                    stream.Flush(flushToDisk: true);
                }

                // Test seam: lets tests simulate disk-full / IO faults after the temp file was written and before commit.
                _beforeCommit?.Invoke(fullPath);

                if (File.Exists(fullPath))
                {
                    try
                    {
                        File.Replace(tempPath, fullPath, keepBackup ? backupPath : null, ignoreMetadataErrors: true);
                    }
                    catch (PlatformNotSupportedException)
                    {
                        CommitWithFallback(tempPath, fullPath, backupPath, keepBackup);
                    }

                    tempPath = null;
                }
                else
                {
                    File.Move(tempPath, fullPath);
                    tempPath = null;
                }
            }
            catch (StorageException)
            {
                throw;
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex) when (IsStorageError(ex))
            {
                throw new StorageException($"Failed to write '{fullPath}': {ex.Message}", ex);
            }
        }
        finally
        {
            if (tempPath is not null)
            {
                try
                {
                    File.Delete(tempPath);
                }
                catch (Exception)
                {
                    // Best-effort cleanup of the temp file; a leftover *.tmp-* file is ignored by readers.
                }
            }

            _gate.Release();
        }
    }

    /// <summary>
    /// Reads the main file and validates it with <paramref name="validate"/> (returns null when valid, otherwise an
    /// error description). If the main file is missing or invalid, tries the ".bak" file. Only IO/permission
    /// failures throw <see cref="StorageException"/>; corrupt content is reported through <see cref="AtomicReadResult.Error"/>.
    /// </summary>
    public async Task<AtomicReadResult> ReadWithBackupAsync(string path, Func<string, string?> validate, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(path))
            throw new ArgumentException("File path must not be empty.", nameof(path));
        ArgumentNullException.ThrowIfNull(validate);

        string fullPath;
        try
        {
            fullPath = Path.GetFullPath(path);
        }
        catch (Exception ex) when (IsStorageError(ex))
        {
            throw new StorageException($"Invalid storage path '{path}': {ex.Message}", ex);
        }

        string backupPath = BackupPath(fullPath);

        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            (bool mainExists, string? mainText, string? mainReadError) = await TryReadTextAsync(fullPath, ct).ConfigureAwait(false);
            string? mainError = mainReadError;
            if (mainExists && mainText is not null)
            {
                string? validationError = Validate(validate, mainText);
                if (validationError is null)
                    return new AtomicReadResult(AtomicReadStatus.Main, mainText, null);
                mainError = $"'{fullPath}' is invalid: {validationError}";
            }

            (bool backupExists, string? backupText, string? backupReadError) = await TryReadTextAsync(backupPath, ct).ConfigureAwait(false);
            string? backupError = backupReadError;
            if (backupExists && backupText is not null)
            {
                string? validationError = Validate(validate, backupText);
                if (validationError is null)
                {
                    string warning = mainError ?? $"'{fullPath}' is missing; recovered from backup '{backupPath}'.";
                    // Repair the main file from the validated backup so the next write cannot promote the corrupt
                    // main file into ".bak" and poison the backup chain.
                    bool repaired = await TryRepairMainFromBackupAsync(fullPath, backupText, ct).ConfigureAwait(false);
                    if (!repaired)
                        warning += $" The main file could not be repaired from backup '{backupPath}'.";
                    return new AtomicReadResult(AtomicReadStatus.Backup, backupText, warning);
                }

                backupError = $"backup '{backupPath}' is invalid: {validationError}";
            }

            string? combined = mainError is null && backupError is null
                ? null
                : string.Join(" ", new[] { mainError, backupError }.Where(e => e is not null));

            return new AtomicReadResult(AtomicReadStatus.NotFound, null, combined);
        }
        finally
        {
            _gate.Release();
        }
    }

    private static void CommitWithFallback(string tempPath, string fullPath, string backupPath, bool keepBackup)
    {
        if (keepBackup)
            File.Copy(fullPath, backupPath, overwrite: true);
        File.Move(tempPath, fullPath, overwrite: true);
    }

    private static string? Validate(Func<string, string?> validate, string text)
    {
        try
        {
            return validate(text);
        }
        catch (Exception ex)
        {
            return ex.Message;
        }
    }

    private async Task<bool> TryRepairMainFromBackupAsync(string fullPath, string backupText, CancellationToken ct)
    {
        string directory = Path.GetDirectoryName(fullPath) ?? string.Empty;
        string tempPath = Path.Combine(directory, $"{Path.GetFileName(fullPath)}.tmp-{Guid.NewGuid():N}");
        try
        {
            byte[] bytes = Utf8NoBom.GetBytes(backupText);
            await using (var stream = new FileStream(
                             tempPath,
                             FileMode.CreateNew,
                             FileAccess.Write,
                             FileShare.None,
                             bufferSize: 4096,
                             FileOptions.Asynchronous | FileOptions.WriteThrough))
            {
                await stream.WriteAsync(bytes, ct).ConfigureAwait(false);
                await stream.FlushAsync(ct).ConfigureAwait(false);
                stream.Flush(flushToDisk: true);
            }

            if (!File.Exists(fullPath))
            {
                File.Move(tempPath, fullPath);
            }
            else
            {
                try
                {
                    // Never pass backupPath here: the existing .bak already holds the validated content and must be kept.
                    File.Replace(tempPath, fullPath, destinationBackupFileName: null, ignoreMetadataErrors: true);
                }
                catch (PlatformNotSupportedException)
                {
                    File.Move(tempPath, fullPath, overwrite: true);
                }
            }

            return true;
        }
        catch (Exception)
        {
            try
            {
                if (File.Exists(tempPath))
                    File.Delete(tempPath);
            }
            catch (Exception)
            {
                // Best-effort cleanup.
            }

            return false;
        }
    }

    private async Task<(bool Exists, string? Text, string? Error)> TryReadTextAsync(string fullPath, CancellationToken ct)
    {
        try
        {
            _beforeRead?.Invoke(fullPath);

            if (!File.Exists(fullPath))
            {
                if (Directory.Exists(fullPath))
                    return (true, null, $"'{fullPath}' is a directory, not a file.");
                return (false, null, null);
            }

            long length;
            try
            {
                length = new FileInfo(fullPath).Length;
            }
            catch (Exception ex) when (IsStorageError(ex))
            {
                throw new StorageException($"Failed to inspect '{fullPath}': {ex.Message}", ex);
            }

            if (length > MaxFileBytes)
                return (true, null, $"'{fullPath}' exceeds the maximum supported size of {MaxFileBytes} bytes.");

            string text = await File.ReadAllTextAsync(fullPath, Encoding.UTF8, ct).ConfigureAwait(false);
            return (true, text, null);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex) when (IsStorageError(ex))
        {
            throw new StorageException($"Failed to read '{fullPath}': {ex.Message}", ex);
        }
    }

    private static bool IsStorageError(Exception ex)
        => ex is IOException or UnauthorizedAccessException or NotSupportedException or System.Security.SecurityException or ArgumentException;
}
