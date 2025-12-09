using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;

#pragma warning disable SCS0018 // Path traversal - internal paths are controlled
#pragma warning disable SEC0116 // Path tampering - internal paths are controlled

namespace AdaskoTheBeAsT.TimeSeries.Serialization;

/// <summary>
/// Background service that compacts WAL entries into read-optimized files.
/// </summary>
public sealed class CompactionService : IDisposable
{
    private readonly string _basePath;
    private readonly TimeSeriesOptions _options;
    private readonly WalFile _wal;
    private readonly CancellationTokenSource _cts;
    private readonly ManualResetEventSlim _compactionSignal;
    private readonly Lock _swapLock = new();
    private readonly Task? _backgroundTask;
    private MemTable _activeMemTable;
    private bool _disposed;
    private long _lastCompactedSequenceNumber;

    /// <summary>
    /// Initializes a new instance of the <see cref="CompactionService"/> class.
    /// </summary>
    /// <param name="basePath">Base path for time series files (without extension).</param>
    /// <param name="options">Configuration options.</param>
    public CompactionService(string basePath, TimeSeriesOptions? options = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(basePath);

        _basePath = basePath;
        _options = options ?? TimeSeriesOptions.Default;
        _cts = new CancellationTokenSource();
        _compactionSignal = new ManualResetEventSlim(false);
        _activeMemTable = new MemTable();

        var walPath = basePath + WalConstants.FileExtension;
        var walIntegrity = _options.WalIntegrityOptions?.Clone() ?? WalIntegrityOptions.Default.Clone();
        DurabilityOptions walDurability;
        if (_options.WalDurabilityOptions != null)
        {
            walDurability = new DurabilityOptions
            {
                FlushPolicy = _options.WalDurabilityOptions.FlushPolicy,
                FlushInterval = _options.WalDurabilityOptions.FlushInterval,
                EnableFsync = _options.WalDurabilityOptions.EnableFsync,
                UseWriteThrough = _options.WalDurabilityOptions.UseWriteThrough,
            };
        }
        else
        {
            walDurability = new DurabilityOptions
            {
                FlushPolicy = _options.WalSyncOnWrite ? FlushPolicy.EveryWrite : FlushPolicy.None,
                FlushInterval = TimeSpan.Zero,
                EnableFsync = _options.WalSyncOnWrite,
                UseWriteThrough = _options.WalSyncOnWrite,
            };
        }

        var walOptions = new WalOptions
        {
            Durability = walDurability,
            Integrity = walIntegrity,
        };

        _wal = new WalFile(walPath, walOptions);

        // Recover from WAL if needed
        RecoverFromWal();

        // Start background compaction if enabled
        if (_options.EnableBackgroundCompaction)
        {
            _backgroundTask = Task.Run(CompactionLoopAsync);
        }
    }

    /// <summary>
    /// Gets the current sequence number.
    /// </summary>
    public long CurrentSequenceNumber => _wal.CurrentSequenceNumber;

    /// <summary>
    /// Gets the active MemTable for reads.
    /// </summary>
    internal MemTable ActiveMemTable => _activeMemTable;

    /// <summary>
    /// Adds a value with WAL durability.
    /// </summary>
    public long AddValue(int observationIndex, DateTime date, decimal value)
    {
        var seqNum = _wal.AppendValue(observationIndex, date, value);
        _activeMemTable.AddValue(observationIndex, date, value, seqNum);
        CheckCompactionNeeded();
        return seqNum;
    }

    /// <summary>
    /// Adds a revision with WAL durability.
    /// </summary>
    public long AddRevision(int observationIndex, in RevisionEntry revision)
    {
        var seqNum = _wal.AppendRevision(observationIndex, in revision);
        _activeMemTable.AddRevision(observationIndex, in revision, seqNum);
        CheckCompactionNeeded();
        return seqNum;
    }

    /// <summary>
    /// Marks an observation as deleted.
    /// </summary>
    public long Delete(int observationIndex)
    {
        var seqNum = _wal.AppendDelete(observationIndex);
        _activeMemTable.MarkDeleted(observationIndex, seqNum);
        CheckCompactionNeeded();
        return seqNum;
    }

    /// <summary>
    /// Tries to get the latest value (checks MemTable first, then optimized file).
    /// </summary>
    public bool TryGetLatestValue(int observationIndex, out decimal value)
    {
        // Get reference to current MemTable (may be swapped during compaction)
#pragma warning disable IDISP003 // Dispose previous before re-assigning - false positive: Volatile.Read is not reassignment
        var memTable = Volatile.Read(ref _activeMemTable);
#pragma warning restore IDISP003

        // Check MemTable first (most recent writes)
        if (memTable.TryGetLatestValue(observationIndex, out value))
        {
            return true;
        }

        // Check if deleted in MemTable
        if (memTable.IsDeleted(observationIndex))
        {
            value = default;
            return false;
        }

        // Fall back to optimized file
        var optimizedPath = _basePath + ".atbt";
        if (!File.Exists(optimizedPath))
        {
            value = default;
            return false;
        }

        try
        {
            using var reader = CreateReader(optimizedPath);
            if (observationIndex < 0 || observationIndex >= reader.ObservationCount)
            {
                value = default;
                return false;
            }

            var result = reader.GetAt(observationIndex);
            value = result.Value;
            return true;
        }
        catch (IOException)
        {
            // File may have been swapped during read
            value = default;
            return false;
        }
    }

    /// <summary>
    /// Tries to get the latest value with its date (checks MemTable first, then optimized file).
    /// </summary>
    public bool TryGetLatestValueWithDate(int observationIndex, out DateTime date, out decimal value)
    {
        // Get reference to current MemTable (may be swapped during compaction)
#pragma warning disable IDISP003 // Dispose previous before re-assigning - false positive: Volatile.Read is not reassignment
        var memTable = Volatile.Read(ref _activeMemTable);
#pragma warning restore IDISP003

        // Check MemTable first (most recent writes)
        if (memTable.TryGetLatestValueWithDate(observationIndex, out date, out value))
        {
            return true;
        }

        // Check if deleted in MemTable
        if (memTable.IsDeleted(observationIndex))
        {
            date = default;
            value = default;
            return false;
        }

        // Fall back to optimized file
        var optimizedPath = _basePath + ".atbt";
        if (!File.Exists(optimizedPath))
        {
            date = default;
            value = default;
            return false;
        }

        try
        {
            using var reader = CreateReader(optimizedPath);
            if (observationIndex < 0 || observationIndex >= reader.ObservationCount)
            {
                date = default;
                value = default;
                return false;
            }

            var result = reader.GetAt(observationIndex);
            date = result.Date;
            value = result.Value;
            return true;
        }
        catch (IOException)
        {
            // File may have been swapped during read
            date = default;
            value = default;
            return false;
        }
    }

    /// <summary>
    /// Gets revisions for an observation (merges MemTable + file).
    /// </summary>
    public IReadOnlyList<RevisionEntry> GetRevisions(int observationIndex)
    {
        // Returns MemTable revisions; file-based revisions not yet implemented
#pragma warning disable IDISP003 // Dispose previous before re-assigning - false positive: Volatile.Read is not reassignment
        var memTable = Volatile.Read(ref _activeMemTable);
#pragma warning restore IDISP003
        return memTable.GetRevisions(observationIndex);
    }

    /// <summary>
    /// Forces immediate compaction.
    /// </summary>
    public void ForceCompaction()
    {
        RunCompaction();
    }

    /// <summary>
    /// Writes a checkpoint marker.
    /// </summary>
    public long WriteCheckpoint()
    {
        return _wal.WriteCheckpoint();
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;

        // Signal background task to stop
        _cts.Cancel();
        _compactionSignal.Set();

        // Wait for background task
        try
        {
            _backgroundTask?.Wait(TimeSpan.FromSeconds(5));
        }
        catch (AggregateException)
        {
            // Ignore cancellation exceptions
        }

        // Run final compaction if configured
        if (_options.CompactOnClose)
        {
            try
            {
                RunCompaction();
            }
            catch
            {
                // Best effort
            }
        }

        _activeMemTable.Dispose();
        _wal.Dispose();
        _compactionSignal.Dispose();
        _cts.Dispose();
    }

    private static List<(int Index, DateTime Date, decimal Value, List<RevisionEntry> Revisions)> MergeData(
        List<(int Index, DateTime Date, decimal Value, List<RevisionEntry> Revisions)> existing,
        MemTableSnapshot snapshot)
    {
        var result = new Dictionary<int, (DateTime Date, decimal Value, List<RevisionEntry> Revisions)>();

        // Use HashSet for O(1) lookup of deleted indices
        var deletedSet = snapshot.DeletedIndices as HashSet<int>
            ?? new HashSet<int>(snapshot.DeletedIndices);

        // Add existing data
        foreach (var (index, date, value, revisions) in existing)
        {
            if (!deletedSet.Contains(index))
            {
                result[index] = (date, value, [.. revisions]);
            }
        }

        // Apply MemTable values (overwrites existing)
        foreach (var (index, (date, value)) in snapshot.Values)
        {
            if (result.TryGetValue(index, out var entry))
            {
                result[index] = (date, value, entry.Revisions);
            }
            else
            {
                result[index] = (date, value, []);
            }
        }

        // Merge revisions (newest first)
        foreach (var (index, revisions) in snapshot.Revisions)
        {
            if (result.TryGetValue(index, out var entry))
            {
                var merged = revisions
                    .Concat(entry.Revisions)
                    .OrderByDescending(r => r.RevisionDateTicks)
                    .ToList();
                result[index] = (entry.Date, entry.Value, merged);
            }
            else
            {
                var sorted = revisions
                    .OrderByDescending(r => r.RevisionDateTicks)
                    .ToList();

                // Use revision date as observation date if no value exists
                var revisionDate = sorted.Count > 0
                    ? new DateTime(sorted[0].ReleaseDateTicks, DateTimeKind.Utc)
                    : DateTime.UtcNow;
                result[index] = (revisionDate, sorted.Count > 0 ? sorted[0].Value : 0m, sorted);
            }
        }

        return result
            .OrderBy(kv => kv.Key)
            .Select(kv => (kv.Key, kv.Value.Date, kv.Value.Value, kv.Value.Revisions))
            .ToList();
    }

    private static void WriteOptimizedFile(
        string tempPath,
        List<(int Index, DateTime Date, decimal Value, List<RevisionEntry> Revisions)> data)
    {
        // Write to main ATBT file format
        // Revision files not yet implemented
        // Use data count as initial capacity to avoid file growth during write
        var initialCapacity = Math.Max(data.Count, 1000);
        using var writer = new TimeSeriesWriter(tempPath, createNew: true, initialCapacity: initialCapacity);

        // Use actual dates from the data
        var observations = data
            .Select(d => (d.Date, d.Value))
            .ToArray();

        if (observations.Length > 0)
        {
            writer.AppendBatch(observations.AsSpan());
        }
    }

    private static void FlushFileToDisk(string filePath)
    {
        // Open the file and flush to disk to ensure all data is persisted
        // This is critical before atomic swap to prevent data loss on crash
        using var stream = new FileStream(
            filePath,
            FileMode.Open,
            FileAccess.Read,
            FileShare.None,
            bufferSize: 1,
            FileOptions.WriteThrough);

        stream.Flush(flushToDisk: true);
    }

    private static void SyncParentDirectory(string filePath)
    {
        // On POSIX systems, we need to fsync the directory to ensure
        // the rename/link operation is persisted
        var directory = Path.GetDirectoryName(filePath);
        if (string.IsNullOrEmpty(directory))
        {
            return;
        }

        try
        {
            // Opening a directory for read and flushing syncs the directory metadata
            // This ensures the rename operation is durable
            using var dirHandle = File.OpenHandle(
                directory,
                FileMode.Open,
                FileAccess.Read,
                FileShare.ReadWrite);

            RandomAccess.FlushToDisk(dirHandle);
        }
        catch
        {
            // Directory sync is best-effort on some filesystems
        }
    }

    private static void TryDeleteFile(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch
        {
            // Best effort cleanup
        }
    }

    private static TimeSeriesReader CreateReader(string filePath)
    {
        return new TimeSeriesReader(new MemoryMappedByteSource(filePath), ownsSource: true);
    }

    private void CheckCompactionNeeded()
    {
        // Use Volatile.Read to get consistent view of MemTable reference
#pragma warning disable IDISP003 // Dispose previous before re-assigning - false positive: Volatile.Read is not reassignment
        var memTable = Volatile.Read(ref _activeMemTable);
#pragma warning restore IDISP003
        if (memTable.ShouldFlush(_options.MemTableFlushThresholdBytes, _options.MemTableMaxEntries)
            || _wal.Size > _options.WalMaxSizeBytes)
        {
            _compactionSignal.Set();
        }
    }

    private async Task CompactionLoopAsync()
    {
        while (!_cts.Token.IsCancellationRequested)
        {
            try
            {
                // Wait for signal or timeout
                _compactionSignal.Wait(_options.CompactionCheckInterval, _cts.Token);
                _compactionSignal.Reset();

                if (_cts.Token.IsCancellationRequested)
                {
                    break;
                }

                RunCompaction();
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (Exception)
            {
                // Log error but continue
                await Task.Delay(TimeSpan.FromSeconds(1), _cts.Token).ConfigureAwait(false);
            }
        }
    }

#pragma warning disable MA0051 // Method is too long
    private void RunCompaction()
#pragma warning restore MA0051
    {
        // 1. Freeze current MemTable and create new one
        var newMemTable = new MemTable();
        var frozenMemTable = Interlocked.Exchange(ref _activeMemTable, newMemTable);

        // Create snapshot early - before any operations that might need it for recovery
        var snapshot = frozenMemTable.CreateSnapshot();

        if (snapshot.Values.Count == 0 && snapshot.Revisions.Count == 0)
        {
            // Nothing to compact - dispose frozen table
            frozenMemTable.Dispose();
            return;
        }

        string? tempPath = null;
        var compactionSucceeded = false;
        try
        {
            // 2. Read existing optimized file (if exists)
            var existingData = LoadExistingOptimizedData();

            // 3. Merge with frozen MemTable
            var merged = MergeData(existingData, snapshot);

            // 4. Write to temp file
            tempPath = $"{_basePath}.new.{Guid.NewGuid():N}.atbt";
            WriteOptimizedFile(tempPath, merged);

            // 5. Atomic swap
            lock (_swapLock)
            {
                AtomicSwapFiles(tempPath);
            }

            tempPath = null; // Swap succeeded, don't delete

            // 6. Truncate WAL
            _lastCompactedSequenceNumber = snapshot.MaxSequenceNumber;
            _wal.TruncateTo(_lastCompactedSequenceNumber + 1);

            // 7. Write checkpoint
            _wal.WriteCheckpoint();

            compactionSucceeded = true;
        }
        catch
        {
            // Compaction failed - restore frozen data to new MemTable to prevent data loss
            if (tempPath != null)
            {
                TryDeleteFile(tempPath);
            }

            // Restore frozen data to the active MemTable using pre-created snapshot
            if (!compactionSucceeded)
            {
                RestoreSnapshotToActiveMemTable(snapshot);
            }

            throw;
        }
        finally
        {
            // Always dispose frozen table - either after success or failure recovery
            frozenMemTable.Dispose();
        }
    }

    private void RestoreSnapshotToActiveMemTable(MemTableSnapshot snapshot)
    {
        // Restore values with their dates
        foreach (var (index, (date, value)) in snapshot.Values)
        {
            _activeMemTable.AddValue(index, date, value, snapshot.MaxSequenceNumber);
        }

        // Restore revisions
        foreach (var (index, revisions) in snapshot.Revisions)
        {
            foreach (var revision in revisions)
            {
                _activeMemTable.AddRevision(index, in revision, snapshot.MaxSequenceNumber);
            }
        }

        // Restore deleted indices
        foreach (var index in snapshot.DeletedIndices)
        {
            _activeMemTable.MarkDeleted(index, snapshot.MaxSequenceNumber);
        }
    }

    private void RecoverFromWal()
    {
        var entries = _wal.ReadFrom(_lastCompactedSequenceNumber + 1);

        foreach (var entry in entries)
        {
            switch (entry.Header.EntryType)
            {
                case WalEntryType.AddValue:
                    RecoverValue(entry);
                    break;
                case WalEntryType.AddRevision:
                    RecoverRevision(entry);
                    break;
                case WalEntryType.DeleteValue:
                    _activeMemTable.MarkDeleted(entry.Header.ObservationIndex, entry.Header.SequenceNumber);
                    break;
                case WalEntryType.Checkpoint:
                    // Checkpoints don't need recovery action
                    break;
                default:
                    // Unknown entry type - skip for forward compatibility
                    break;
            }
        }
    }

    private void RecoverValue(WalEntry entry)
    {
        if (entry.Payload.Length < 24)
        {
            return;
        }

        var payload = entry.Payload.AsSpan();
        var dateTicks = MemoryMarshal.Read<long>(payload);
        var date = new DateTime(dateTicks, DateTimeKind.Utc);
        var value = MemoryMarshal.Read<decimal>(payload.Slice(8));

        _activeMemTable.AddValue(entry.Header.ObservationIndex, date, value, entry.Header.SequenceNumber);
    }

    private void RecoverRevision(WalEntry entry)
    {
        if (entry.Payload.Length < AtbtConstants.RevisionEntrySize)
        {
            return;
        }

        unsafe
        {
            fixed (byte* ptr = entry.Payload.AsSpan())
            {
                var revision = RevisionEntrySerializer.Read(ptr);
                _activeMemTable.AddRevision(entry.Header.ObservationIndex, in revision, entry.Header.SequenceNumber);
            }
        }
    }

    private List<(int Index, DateTime Date, decimal Value, List<RevisionEntry> Revisions)> LoadExistingOptimizedData()
    {
        var result = new List<(int Index, DateTime Date, decimal Value, List<RevisionEntry> Revisions)>();
        var optimizedPath = _basePath + ".atbt";

        if (!File.Exists(optimizedPath))
        {
            return result;
        }

        using var reader = CreateReader(optimizedPath);
        var count = reader.ObservationCount;

        for (var i = 0; i < count; i++)
        {
            var (date, value) = reader.GetAt(i);
            result.Add((i, date, value, []));
        }

        return result;
    }

    private void AtomicSwapFiles(string tempPath)
    {
        var targetPath = _basePath + ".atbt";
        var backupPath = _basePath + ".atbt.bak";

        // Ensure temp file data is flushed to disk before swap
        FlushFileToDisk(tempPath);

        // Remove old backup if exists
        if (File.Exists(backupPath))
        {
            File.Delete(backupPath);
        }

        if (File.Exists(targetPath))
        {
            // File.Replace is atomic on NTFS (Windows) - it replaces target with source atomically
            // On Linux/macOS, it uses rename() which is atomic on the same filesystem
            File.Replace(tempPath, targetPath, backupPath);

            // Clean up backup after successful replace
            try
            {
                if (File.Exists(backupPath))
                {
                    File.Delete(backupPath);
                }
            }
            catch
            {
                // Backup cleanup is best-effort; data integrity is already ensured
            }
        }
        else
        {
            // No existing file - Move is atomic on same filesystem (uses rename syscall)
            File.Move(tempPath, targetPath);
        }

        // On non-Windows platforms, sync the directory to ensure the rename is persisted
        if (!OperatingSystem.IsWindows())
        {
            SyncParentDirectory(targetPath);
        }
    }
}

#pragma warning restore SEC0116
#pragma warning restore SCS0018
