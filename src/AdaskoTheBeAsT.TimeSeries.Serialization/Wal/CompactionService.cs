using System;
using System.Buffers;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Hashing;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;

#pragma warning disable SCS0018 // Path traversal - internal paths are controlled
#pragma warning disable SEC0116 // Path tampering - internal paths are controlled

namespace AdaskoTheBeAsT.TimeSeries.Serialization;

/// <summary>
/// Background service that compacts WAL entries into read-optimized files.
/// </summary>
public sealed partial class CompactionService : IDisposable
{
    private const int CompactionBufferSize = 256 * 1024;

    private readonly string _basePath;
    private readonly TimeSeriesOptions _options;
    private readonly WalFile _wal;
    private readonly CompactionJournal _journal;
    private readonly CancellationTokenSource _cts;
    private readonly AutoResetEvent _compactionSignal;
    private readonly Lock _operationLock = new();
    private readonly Task? _backgroundTask;
    private MemTable _activeMemTable;
    private TimeSeriesReader? _persistedReader;
    private byte[]? _persistedFileDigest;
    private bool _disposed;
    private int _disposeStarted;
    private Exception? _publicationFailure;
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
        _options = (options ?? TimeSeriesOptions.Default).Clone();
        _cts = new CancellationTokenSource();
        _compactionSignal = new AutoResetEvent(initialState: false);
        _activeMemTable = new MemTable();

        var walPath = basePath + WalConstants.FileExtension;
        var walIntegrity = _options.WalIntegrityOptions?.Clone() ?? WalIntegrityOptions.Default.Clone();
        var walOptions = new WalOptions
        {
            Durability = CreateWalDurability(_options),
            Integrity = walIntegrity,
        };

        try
        {
            // Defer WAL scan so header validation, cutoff recovery, full WAL verification,
            // tail repair, and MemTable replay all happen in a single sequential pass.
            _wal = new WalFile(walPath, walOptions, deferScan: true);
            _journal = new CompactionJournal(basePath, walIntegrity.BlockProtector ?? NoOpBlockProtector.Instance);
            _lastCompactedSequenceNumber = _journal.RecoverCutoff(basePath + ".atbt", out _persistedFileDigest);
            if (_lastCompactedSequenceNumber < _wal.RecoveryFloor)
            {
                throw new InvalidDataException("Compaction journal is missing or older than the retained WAL generation.");
            }

            OpenPersistedReader();
            var replayVisitor = new WalReplayVisitor(_activeMemTable);
            _wal.ScanAndRecover(_lastCompactedSequenceNumber + 1, ref replayVisitor, _lastCompactedSequenceNumber);
        }
        catch
        {
            ReleasePersistedReader();
            _wal?.Dispose();
            _activeMemTable.Dispose();
            _compactionSignal.Dispose();
            _cts.Dispose();
            throw;
        }

        // Start background compaction if enabled
        if (_options.EnableBackgroundCompaction)
        {
            _backgroundTask = Task.Run(CompactionLoopAsync, CancellationToken.None);
        }
    }

    /// <summary>
    /// Gets the current sequence number.
    /// </summary>
    public long CurrentSequenceNumber
    {
        get
        {
            lock (_operationLock)
            {
                ThrowIfUnavailable();
                return _wal.CurrentSequenceNumber;
            }
        }
    }

    /// <summary>
    /// Gets the active MemTable for reads.
    /// </summary>
    internal MemTable ActiveMemTable => _activeMemTable;

    internal Lock SyncRoot => _operationLock;

    // Borrow only while holding SyncRoot. Publication/disposal drain every
    // borrower before releasing the mapping; no span or reader may escape.
    internal TimeSeriesReader? PersistedReader
    {
        get
        {
            Debug.Assert(_operationLock.IsHeldByCurrentThread, "A generation read requires the operation lock.");
            return _persistedReader;
        }
    }

    internal Action<CompactionStage>? CompactionObserver { get; set; }

    internal Action<WalWriteStage>? WalWriteObserver
    {
        get => _wal.WriteObserver;
        set => _wal.WriteObserver = value;
    }

    /// <summary>
    /// Adds a value with WAL durability.
    /// </summary>
    /// <param name="observationIndex">Position of the observation.</param>
    /// <param name="date">Observation date.</param>
    /// <param name="value">Observation value.</param>
    public long AddValue(int observationIndex, DateTime date, decimal value)
    {
        lock (_operationLock)
        {
            ThrowIfUnavailable();
            var seqNum = _wal.AppendValue(observationIndex, date, value);
            _activeMemTable.AddValue(observationIndex, date, value, seqNum);
            CheckCompactionNeeded();
            return seqNum;
        }
    }

    /// <summary>
    /// Adds a revision with WAL durability.
    /// </summary>
    /// <param name="observationIndex">Position of the observation.</param>
    /// <param name="revision">Revision to add.</param>
    public long AddRevision(int observationIndex, in RevisionEntry revision)
    {
        lock (_operationLock)
        {
            ThrowIfUnavailable();
            var seqNum = _wal.AppendRevision(observationIndex, in revision);
            _activeMemTable.AddRevision(observationIndex, in revision, seqNum);
            CheckCompactionNeeded();
            return seqNum;
        }
    }

    /// <summary>
    /// Marks an observation as deleted.
    /// </summary>
    /// <param name="observationIndex">Position to delete.</param>
    public long Delete(int observationIndex)
    {
        lock (_operationLock)
        {
            ThrowIfUnavailable();
            var seqNum = _wal.AppendDelete(observationIndex);
            _activeMemTable.MarkDeleted(observationIndex, seqNum);
            CheckCompactionNeeded();
            return seqNum;
        }
    }

    /// <summary>
    /// Tries to get the latest value (checks MemTable first, then optimized file).
    /// </summary>
    /// <param name="observationIndex">Position of the observation.</param>
    /// <param name="value">Latest value, if found.</param>
    public bool TryGetLatestValue(int observationIndex, out decimal value)
    {
        lock (_operationLock)
        {
            ThrowIfUnavailable();
            return TryGetLatestValueCore(observationIndex, out value);
        }
    }

    /// <summary>
    /// Tries to get the latest value with its date (checks MemTable first, then optimized file).
    /// </summary>
    /// <param name="observationIndex">Position of the observation.</param>
    /// <param name="date">Observation date, if found.</param>
    /// <param name="value">Latest value, if found.</param>
    public bool TryGetLatestValueWithDate(int observationIndex, out DateTime date, out decimal value)
    {
        lock (_operationLock)
        {
            ThrowIfUnavailable();
            return TryGetLatestValueWithDateCore(observationIndex, out date, out value);
        }
    }

    /// <summary>
    /// Gets revisions for an observation (merges MemTable + file).
    /// </summary>
    /// <param name="observationIndex">Position of the observation.</param>
    public IReadOnlyList<RevisionEntry> GetRevisions(int observationIndex)
    {
        lock (_operationLock)
        {
            ThrowIfUnavailable();
            return GetRevisionsCore(observationIndex);
        }
    }

    /// <summary>
    /// Forces immediate compaction.
    /// </summary>
    public void ForceCompaction()
    {
        lock (_operationLock)
        {
            ThrowIfUnavailable();
            RunCompactionCore();
        }
    }

    /// <summary>
    /// Writes a checkpoint marker.
    /// </summary>
    public long WriteCheckpoint()
    {
        lock (_operationLock)
        {
            ThrowIfUnavailable();
            return _wal.WriteCheckpoint();
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposeStarted, 1) != 0)
        {
            return;
        }

        // Signal background task to stop
        _cts.Cancel();
        _compactionSignal.Set();

        // Wait for background task
        try
        {
            // The loop's token is already canceled; shutdown must still wait for it.
#pragma warning disable VSTHRD002 // IDisposable must join its private, context-free worker before releasing resources.
            _backgroundTask?.GetAwaiter().GetResult();
#pragma warning restore VSTHRD002
        }
        catch (OperationCanceledException)
        {
            Debug.Assert(_cts.IsCancellationRequested, "Shutdown canceled the private compaction worker.");
        }

        lock (_operationLock)
        {
            // Run final compaction if configured
            if (_options.CompactOnClose && _publicationFailure == null && !_wal.IsFaulted)
            {
                try
                {
                    RunCompactionCore();
                }
                catch (Exception)
                {
                    Debug.WriteLine("Final compaction failed; recovery can use the retained WAL.");
                }
            }

            _disposed = true;
            ReleasePersistedReader();
            _activeMemTable.Dispose();
            _wal.Dispose();
            _compactionSignal.Dispose();
            _cts.Dispose();
        }
    }

    internal long AddValuesBatch(int startIndex, ReadOnlySpan<(DateTime Date, decimal Value)> observations)
    {
        Debug.Assert(_operationLock.IsHeldByCurrentThread, "AddValuesBatch requires SyncRoot.");
        if (observations.IsEmpty)
        {
            return _wal.CurrentSequenceNumber;
        }

        var lastSeqNum = _wal.AppendValuesBatch(startIndex, observations, out var firstSeqNum);
        _activeMemTable.AddValuesBatch(startIndex, observations, firstSeqNum);
        CheckCompactionNeeded();
        return lastSeqNum;
    }

    internal void ThrowIfUnavailable()
    {
        ObjectDisposedException.ThrowIf(_disposed || Volatile.Read(ref _disposeStarted) != 0, this);
        if (_publicationFailure != null)
        {
            throw new InvalidOperationException("Publication outcome is uncertain. Close and reopen the store to recover.", _publicationFailure);
        }

        _wal.ThrowIfUnavailable();
    }

    private static DurabilityOptions CreateWalDurability(TimeSeriesOptions options)
    {
        if (options.WalDurabilityOptions is { } configured)
        {
            return new DurabilityOptions
            {
                FlushPolicy = configured.FlushPolicy,
                FlushInterval = configured.FlushInterval,
                EnableFsync = configured.EnableFsync,
                UseWriteThrough = configured.UseWriteThrough,
            };
        }

        return new DurabilityOptions
        {
            FlushPolicy = options.WalSyncOnWrite ? FlushPolicy.EveryWrite : FlushPolicy.None,
            FlushInterval = TimeSpan.Zero,
            EnableFsync = options.WalSyncOnWrite,
            UseWriteThrough = options.WalSyncOnWrite,
        };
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
        catch (Exception)
        {
            Debug.WriteLine("Compaction temporary-file cleanup failed.");
        }
    }

    private static TimeSeriesReader CreateReader(string filePath)
    {
#pragma warning disable IDISP001 // Returned reader owns the source; failure disposes it below.
        var source = new MemoryMappedByteSource(filePath);
#pragma warning restore IDISP001
        try
        {
            return new TimeSeriesReader(source, ownsSource: true);
        }
        catch
        {
            source.Dispose();
            throw;
        }
    }

    private static void AddRevisionHistory(
        Dictionary<long, List<RevisionEntry>> byDate,
        long dateTicks,
        ReadOnlySpan<RevisionEntry> revisions)
    {
        if (!byDate.TryGetValue(dateTicks, out var history))
        {
            history = new List<RevisionEntry>(revisions.Length);
            byDate[dateTicks] = history;
        }

        if (history.Count + revisions.Length > ushort.MaxValue)
        {
            throw new InvalidOperationException($"Cannot store more than {ushort.MaxValue} revisions for a single observation date.");
        }

        foreach (ref readonly var revision in revisions)
        {
            history.Add(revision);
        }
    }

    private void OpenPersistedReader(bool required = false)
    {
        Debug.Assert(_persistedReader == null, "The preceding generation must be retired before opening its replacement.");
        var path = _basePath + ".atbt";
#pragma warning disable IDISP003 // Only initialization or publication after ReleasePersistedReader calls this method.
        _persistedReader = required || File.Exists(path) ? CreateReader(path) : null;
#pragma warning restore IDISP003
    }

    private void ReleasePersistedReader()
    {
        _persistedReader?.Dispose();
        _persistedReader = null;
    }

    private void CheckCompactionNeeded()
    {
        // Use Volatile.Read to get consistent view of MemTable reference
#pragma warning disable IDISP003 // Dispose previous before re-assigning - false positive: Volatile.Read is not reassignment
        var memTable = Volatile.Read(ref _activeMemTable);
#pragma warning restore IDISP003
        var hasPendingChanges = memTable.HasChanges;
        if (hasPendingChanges
            && (memTable.ShouldFlush(_options.MemTableFlushThresholdBytes, _options.MemTableMaxEntries)
                || _wal.Size > _options.WalMaxSizeBytes))
        {
            _compactionSignal.Set();
        }
    }

    private async Task CompactionLoopAsync()
    {
        var waitInterval = _options.CompactionCheckInterval;
        if (waitInterval <= TimeSpan.Zero)
        {
            waitInterval = TimeSpan.FromMilliseconds(10);
        }
        else if (waitInterval.TotalMilliseconds > int.MaxValue)
        {
            waitInterval = TimeSpan.FromMilliseconds(int.MaxValue);
        }

        var waitHandles = new WaitHandle[] { _compactionSignal, _cts.Token.WaitHandle };

        while (!_cts.Token.IsCancellationRequested)
        {
            try
            {
                // AutoResetEvent atomically consumes a single signal without dropping wakeups.
                var signaled = WaitHandle.WaitAny(waitHandles, waitInterval);
                if (signaled == 1 || _cts.Token.IsCancellationRequested)
                {
                    break;
                }

                RunCompaction();
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (ObjectDisposedException)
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

    private void RunCompaction()
    {
        lock (_operationLock)
        {
            if (!_disposed && Volatile.Read(ref _disposeStarted) == 0 && _publicationFailure == null && !_wal.IsFaulted)
            {
                RunCompactionCore();
            }
        }
    }

    private void RunCompactionCore()
    {
        // The operation lock drains WAL+MemTable writers and keeps this
        // generation alive and visible until publication completes.
        if (!_activeMemTable.HasChanges)
        {
            return;
        }

        var cutoff = _wal.CurrentSequenceNumber;
        var optimizedPath = _basePath + ".atbt";
        string? tempPath = null;
        try
        {
            var previousDigest = _persistedFileDigest;
            if (previousDigest == null && File.Exists(optimizedPath))
            {
                previousDigest = CompactionJournal.FileDigest(optimizedPath);
                _persistedFileDigest = previousDigest;
            }

            tempPath = $"{_basePath}.new.{Guid.NewGuid():N}.atbt";
            var newDigest = StreamCompactedFile(tempPath);
            _journal.Prepare(previousDigest, newDigest, _lastCompactedSequenceNumber, cutoff);
            CompactionObserver?.Invoke(CompactionStage.Prepared);

            try
            {
                // Windows mappings intentionally deny delete sharing. The
                // coordinator has drained readers, so retire before replacement.
                ReleasePersistedReader();
                DurableFilePublication.Replace(tempPath, optimizedPath);
                OpenPersistedReader(required: true);
                _persistedFileDigest = newDigest;
            }
            catch (Exception ex)
            {
                // A rename can succeed before its durability barrier fails.
                // Do not admit operations against an uncertain generation.
                _publicationFailure = ex;
                throw;
            }

            tempPath = null;
            _lastCompactedSequenceNumber = cutoff;
            _activeMemTable.Clear();
            CompactionObserver?.Invoke(CompactionStage.Published);
            _wal.TruncateTo(_lastCompactedSequenceNumber + 1);
            CompactionObserver?.Invoke(CompactionStage.WalCleaned);
            _wal.WriteCheckpoint();
        }
        finally
        {
            if (tempPath != null)
            {
                TryDeleteFile(tempPath);
            }
        }
    }

    [SkipLocalsInit]
#pragma warning disable MA0051 // Method is too long
    private byte[] StreamCompactedFile(string tempPath)
    {
        var reader = _persistedReader;
        var persistedValues = reader != null
            ? reader.View.GetValuesSpan()
            : ReadOnlySpan<ValueEntry>.Empty;
        var persistedCount = persistedValues.Length;

        var deletedInPersisted = _activeMemTable.CountDeletedBelow(persistedCount);
        var newEntries = _activeMemTable.CollectNewEntriesAtOrAbove(persistedCount);
        var outputCount = checked(persistedCount - deletedInPersisted + newEntries.Count);
        var hasChangesBelowPersisted = _activeMemTable.HasChangesBelow(persistedCount);

        var (revisionKeys, revisionsByDate, revisionsSectionSize) = BuildMergedRevisions(
            reader,
            persistedValues,
            newEntries);

        var indexOffset = (long)AtbtConstants.HeaderSize;
        var valuesOffset = checked(indexOffset + sizeof(int) + ((long)outputCount * AtbtConstants.IndexEntrySize));
        var valuesBytes = checked((long)outputCount * AtbtConstants.ValueEntrySize);
        var hasRevisions = revisionKeys.Length > 0;
        var revisionsOffsetLong = hasRevisions ? checked(valuesOffset + valuesBytes) : 0L;
        if (revisionsOffsetLong > int.MaxValue)
        {
            throw new InvalidOperationException("ATBT revisions offset exceeds 32-bit signed integer range.");
        }

        var revisionsOffset = (int)revisionsOffsetLong;
        var footerOffset = checked(valuesOffset + valuesBytes + revisionsSectionSize);
        var header = new AtbtHeader(
            flags: hasRevisions ? AtbtFeatures.HasRevisions : AtbtFeatures.None,
            metadataOffset: 0,
            indexOffset: indexOffset,
            valuesOffset: valuesOffset,
            footerOffset: footerOffset,
            metadataLength: 0,
            indexEntrySize: AtbtConstants.IndexEntrySize,
            valueEntrySize: AtbtConstants.ValueEntrySize,
            revisionsOffset: revisionsOffset);

        Span<byte> headerBytes = stackalloc byte[AtbtConstants.HeaderSize];
        MemoryMarshal.Write(headerBytes, in header);
        var headerChecksum = Crc32.HashToUInt32(headerBytes);

        var buffer = ArrayPool<byte>.Shared.Rent(CompactionBufferSize);
        var crc64 = new Crc64();
        using var sha256 = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);

        try
        {
            using var stream = new FileStream(
                tempPath,
                FileMode.CreateNew,
                FileAccess.Write,
                FileShare.None,
                bufferSize: 1,
                FileOptions.None);

            var writer = new HashedBufferedWriter(stream, sha256, buffer);

            // 1. Header (64 bytes)
            writer.Write(headerBytes);

            // 2. Index section: int count + outputCount * 12 bytes
            Span<byte> intBuf = stackalloc byte[sizeof(int)];
            BinaryPrimitives.WriteInt32LittleEndian(intBuf, outputCount);
            writer.Write(intBuf);

            WriteMergedIndexSection(ref writer, persistedValues, newEntries, hasChangesBelowPersisted);

            // 3. Values section: outputCount * 24 bytes (fed into both SHA-256 and CRC64)
            WriteMergedValuesSection(ref writer, crc64, persistedValues, newEntries, hasChangesBelowPersisted);

            // 4. Revisions section (if any)
            if (hasRevisions && revisionsByDate != null)
            {
                BinaryPrimitives.WriteInt32LittleEndian(intBuf, revisionKeys.Length);
                writer.Write(intBuf);

                Span<byte> revGroupHeader = stackalloc byte[AtbtConstants.ValueEntryWithRevisionBaseSize];
                for (var i = 0; i < revisionKeys.Length; i++)
                {
                    var dateTicks = revisionKeys[i];
                    var list = revisionsByDate[dateTicks];
                    BinaryPrimitives.WriteInt64LittleEndian(revGroupHeader, dateTicks);
                    BinaryPrimitives.WriteUInt16LittleEndian(revGroupHeader.Slice(8), checked((ushort)list.Count));
                    writer.Write(revGroupHeader);
                    writer.Write(MemoryMarshal.AsBytes(CollectionsMarshal.AsSpan(list)));
                }
            }

            // 5. Footer (32 bytes)
            var footer = new AtbtFooter(outputCount, crc64.GetCurrentHashAsUInt64(), headerChecksum);
            Span<byte> footerBytes = stackalloc byte[AtbtConstants.FooterSize];
            MemoryMarshal.Write(footerBytes, in footer);
            writer.Write(footerBytes);

            writer.FlushToStream();
            stream.Flush(flushToDisk: true);
            return sha256.GetHashAndReset();
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer, clearArray: true);
        }
    }
#pragma warning restore MA0051

    private (long[] SortedKeys, Dictionary<long, List<RevisionEntry>>? ByDate, long SectionSize) BuildMergedRevisions(
        TimeSeriesReader? reader,
        ReadOnlySpan<ValueEntry> persistedValues,
        List<(int Index, DateTime Date, decimal Value)> newEntries)
    {
        var persistedHasRevisions = reader?.HasRevisions == true;
        var memHasRevisions = _activeMemTable.HasRevisions;
        if (!persistedHasRevisions && !memHasRevisions)
        {
            return ([], null, 0L);
        }

        var persistedRevsByTicks = persistedHasRevisions
            ? reader!.View.GetAllRevisionsByTicks()
            : null;
        var mergedByDate = new Dictionary<long, List<RevisionEntry>>();

        if (persistedRevsByTicks is { Count: > 0 })
        {
            MergePersistedWithMemRevisions(persistedValues, persistedRevsByTicks, mergedByDate);
        }
        else if (memHasRevisions && persistedValues.Length > 0)
        {
            MergeMemOnlyRevisionsForPersisted(persistedValues, mergedByDate);
        }

        if (memHasRevisions)
        {
            MergeNewEntryRevisions(newEntries, mergedByDate);
        }

        if (mergedByDate.Count == 0)
        {
            return ([], null, 0L);
        }

        var sortedKeys = new long[mergedByDate.Count];
        var keyPos = 0;
        long sectionSize = sizeof(int);
        foreach (var (dateTicks, list) in mergedByDate)
        {
            sortedKeys[keyPos++] = dateTicks;
            sectionSize = checked(
                sectionSize
                + AtbtConstants.ValueEntryWithRevisionBaseSize
                + ((long)list.Count * AtbtConstants.RevisionEntrySize));
        }

        Array.Sort(sortedKeys);
        return (sortedKeys, mergedByDate, sectionSize);
    }

    private void MergePersistedWithMemRevisions(
        ReadOnlySpan<ValueEntry> persistedValues,
        Dictionary<long, RevisionEntry[]> persistedRevsByTicks,
        Dictionary<long, List<RevisionEntry>> mergedByDate)
    {
        for (var i = 0; i < persistedValues.Length; i++)
        {
            var hasMemOverride = _activeMemTable.TryGetSlotForCompaction(i, out var overrideDate, out _, out var isDeleted);
            if (isDeleted)
            {
                continue;
            }

            var origDateTicks = persistedValues[i].DateTicks;
            var effectiveDateTicks = hasMemOverride ? overrideDate.Ticks : origDateTicks;
            persistedRevsByTicks.TryGetValue(origDateTicks, out var persistedRevs);
            var hasMemRevs = _activeMemTable.TryGetRawRevisionsForCompaction(i, out var memRevs) && memRevs!.Count > 0;

            if (hasMemRevs)
            {
                var combined = persistedRevs is { Length: > 0 }
                    ? memRevs!.Concat(persistedRevs).OrderByDescending(r => r.RevisionDateTicks).ToArray()
                    : memRevs!.OrderByDescending(r => r.RevisionDateTicks).ToArray();
                AddRevisionHistory(mergedByDate, effectiveDateTicks, combined.AsSpan());
            }
            else if (persistedRevs is { Length: > 0 })
            {
                AddRevisionHistory(mergedByDate, effectiveDateTicks, persistedRevs.AsSpan());
            }
        }
    }

    private void MergeMemOnlyRevisionsForPersisted(
        ReadOnlySpan<ValueEntry> persistedValues,
        Dictionary<long, List<RevisionEntry>> mergedByDate)
    {
        var persistedRevIndices = new List<int>();
        _activeMemTable.CollectRevisionIndicesInRange(persistedValues.Length, persistedRevIndices);
        persistedRevIndices.Sort();

        for (var k = 0; k < persistedRevIndices.Count; k++)
        {
            var i = persistedRevIndices[k];
            var hasMemOverride = _activeMemTable.TryGetSlotForCompaction(i, out var overrideDate, out _, out var isDeleted);
            if (isDeleted)
            {
                continue;
            }

            if (_activeMemTable.TryGetRawRevisionsForCompaction(i, out var memRevs) && memRevs!.Count > 0)
            {
                var effectiveDateTicks = hasMemOverride ? overrideDate.Ticks : persistedValues[i].DateTicks;
                var sorted = memRevs.OrderByDescending(r => r.RevisionDateTicks).ToArray();
                AddRevisionHistory(mergedByDate, effectiveDateTicks, sorted.AsSpan());
            }
        }
    }

    private void MergeNewEntryRevisions(
        List<(int Index, DateTime Date, decimal Value)> newEntries,
        Dictionary<long, List<RevisionEntry>> mergedByDate)
    {
        for (var i = 0; i < newEntries.Count; i++)
        {
            var (idx, date, _) = newEntries[i];
            if (_activeMemTable.TryGetRawRevisionsForCompaction(idx, out var memRevs) && memRevs!.Count > 0)
            {
                var sorted = memRevs.OrderByDescending(r => r.RevisionDateTicks).ToArray();
                AddRevisionHistory(mergedByDate, date.Ticks, sorted.AsSpan());
            }
        }
    }

    private void WriteMergedIndexSection(
        ref HashedBufferedWriter writer,
        ReadOnlySpan<ValueEntry> persistedValues,
        List<(int Index, DateTime Date, decimal Value)> newEntries,
        bool hasChangesBelowPersisted)
    {
        var outIdx = 0;

        if (!hasChangesBelowPersisted)
        {
            for (var i = 0; i < persistedValues.Length; i++)
            {
                writer.WriteIndexEntry(persistedValues[i].DateTicks, checked(outIdx * AtbtConstants.ValueEntrySize));
                outIdx++;
            }
        }
        else
        {
            for (var i = 0; i < persistedValues.Length; i++)
            {
                if (_activeMemTable.TryGetSlotForCompaction(i, out var overrideDate, out _, out var isDeleted))
                {
                    writer.WriteIndexEntry(overrideDate.Ticks, checked(outIdx * AtbtConstants.ValueEntrySize));
                    outIdx++;
                }
                else if (!isDeleted)
                {
                    writer.WriteIndexEntry(persistedValues[i].DateTicks, checked(outIdx * AtbtConstants.ValueEntrySize));
                    outIdx++;
                }
            }
        }

        for (var i = 0; i < newEntries.Count; i++)
        {
            writer.WriteIndexEntry(newEntries[i].Date.Ticks, checked(outIdx * AtbtConstants.ValueEntrySize));
            outIdx++;
        }
    }

    private void WriteMergedValuesSection(
        ref HashedBufferedWriter writer,
        Crc64 crc64,
        ReadOnlySpan<ValueEntry> persistedValues,
        List<(int Index, DateTime Date, decimal Value)> newEntries,
        bool hasChangesBelowPersisted)
    {
        if (!hasChangesBelowPersisted)
        {
            if (!persistedValues.IsEmpty)
            {
                var persistedBytes = MemoryMarshal.AsBytes(persistedValues);
                crc64.Append(persistedBytes);
                writer.Write(persistedBytes);
            }
        }
        else
        {
            Span<byte> entryBytes = stackalloc byte[AtbtConstants.ValueEntrySize];
            for (var i = 0; i < persistedValues.Length; i++)
            {
                if (_activeMemTable.TryGetSlotForCompaction(i, out var overrideDate, out var overrideValue, out var isDeleted))
                {
                    var entry = new ValueEntry(overrideDate, overrideValue);
                    MemoryMarshal.Write(entryBytes, in entry);
                    crc64.Append(entryBytes);
                    writer.Write(entryBytes);
                }
                else if (!isDeleted)
                {
                    var entry = persistedValues[i];
                    MemoryMarshal.Write(entryBytes, in entry);
                    crc64.Append(entryBytes);
                    writer.Write(entryBytes);
                }
            }
        }

        if (newEntries.Count > 0)
        {
            Span<byte> entryBytes = stackalloc byte[AtbtConstants.ValueEntrySize];
            for (var i = 0; i < newEntries.Count; i++)
            {
                var (_, date, value) = newEntries[i];
                var entry = new ValueEntry(date, value);
                MemoryMarshal.Write(entryBytes, in entry);
                crc64.Append(entryBytes);
                writer.Write(entryBytes);
            }
        }
    }

    private readonly struct WalReplayVisitor(MemTable memTable) : IWalEntryVisitor
    {
        public void Visit(in WalEntryHeader header, ReadOnlySpan<byte> payload, ReadOnlySpan<byte> integrityTag)
        {
            switch (header.EntryType)
            {
                case WalEntryType.AddValue:
                    if (payload.Length >= 24)
                    {
                        var dateTicks = MemoryMarshal.Read<long>(payload);
                        var date = new DateTime(dateTicks, DateTimeKind.Utc);
                        var value = MemoryMarshal.Read<decimal>(payload.Slice(8));
                        memTable.AddValue(header.ObservationIndex, date, value, header.SequenceNumber);
                    }

                    break;
                case WalEntryType.AddRevision:
                    if (payload.Length >= AtbtConstants.RevisionEntrySize)
                    {
                        var revision = RevisionEntrySerializer.Read(payload);
                        memTable.AddRevision(header.ObservationIndex, in revision, header.SequenceNumber);
                    }

                    break;
                case WalEntryType.DeleteValue:
                    memTable.MarkDeleted(header.ObservationIndex, header.SequenceNumber);
                    break;
                case WalEntryType.Checkpoint:
                default:
                    break;
            }
        }
    }

    private ref struct HashedBufferedWriter(FileStream stream, IncrementalHash sha256, byte[] buffer)
    {
        private int _offset;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void WriteIndexEntry(long dateTicks, int valueOffset)
        {
            if (_offset + AtbtConstants.IndexEntrySize > buffer.Length)
            {
                FlushToStream();
            }

            var dst = buffer.AsSpan(_offset, AtbtConstants.IndexEntrySize);
            BinaryPrimitives.WriteInt64LittleEndian(dst, dateTicks);
            BinaryPrimitives.WriteInt32LittleEndian(dst.Slice(8), valueOffset);
            _offset += AtbtConstants.IndexEntrySize;
        }

        public void Write(scoped ReadOnlySpan<byte> data)
        {
            while (!data.IsEmpty)
            {
                var space = buffer.Length - _offset;
                if (space == 0)
                {
                    FlushToStream();
                    space = buffer.Length;
                }

                if (_offset == 0 && data.Length >= buffer.Length)
                {
                    var chunk = data[..buffer.Length];
                    sha256.AppendData(chunk);
                    stream.Write(chunk);
                    data = data[buffer.Length..];
                    continue;
                }

                var toCopy = Math.Min(space, data.Length);
                data[..toCopy].CopyTo(buffer.AsSpan(_offset, toCopy));
                _offset += toCopy;
                data = data[toCopy..];
            }
        }

        public void FlushToStream()
        {
            if (_offset > 0)
            {
                var slice = buffer.AsSpan(0, _offset);
                sha256.AppendData(slice);
                stream.Write(slice);
                _offset = 0;
            }
        }
    }
}

#pragma warning restore SEC0116
#pragma warning restore SCS0018
