using System;
using System.Collections.Generic;

namespace AdaskoTheBeAsT.TimeSeries.Serialization;

/// <summary>
/// High-level facade for time series storage with WAL durability and background compaction.
/// Provides unified read/write API with automatic optimization.
/// </summary>
public sealed class TimeSeriesStore : IDisposable
{
    private readonly CompactionService _compactionService;

    /// <summary>
    /// Initializes a new instance of the <see cref="TimeSeriesStore"/> class.
    /// </summary>
    /// <param name="basePath">Base path for time series files (without extension).</param>
    /// <param name="options">Configuration options.</param>
    public TimeSeriesStore(string basePath, TimeSeriesOptions? options = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(basePath);

        _compactionService = new CompactionService(basePath, options ?? TimeSeriesOptions.Default);
    }

    /// <summary>
    /// Gets the current observation count (from optimized file + MemTable).
    /// </summary>
    public int ObservationCount
    {
        get
        {
            lock (_compactionService.SyncRoot)
            {
                _compactionService.ThrowIfUnavailable();
                var fileCount = GetOptimizedFileCount();
                var memTableCount = _compactionService.ActiveMemTable.ValueCount;

                // This is approximate - some MemTable entries may already exist in file
                return Math.Max(fileCount, memTableCount);
            }
        }
    }

    /// <summary>
    /// Gets the current WAL sequence number.
    /// </summary>
    public long CurrentSequenceNumber => _compactionService.CurrentSequenceNumber;

    internal Action<CompactionStage>? CompactionObserver
    {
        get => _compactionService.CompactionObserver;
        set => _compactionService.CompactionObserver = value;
    }

    internal Action<WalWriteStage>? WalWriteObserver
    {
        get => _compactionService.WalWriteObserver;
        set => _compactionService.WalWriteObserver = value;
    }

    /// <summary>
    /// Appends a single observation.
    /// </summary>
    /// <param name="date">Observation date.</param>
    /// <param name="value">Observation value.</param>
    /// <returns>WAL sequence number.</returns>
    public long Append(DateTime date, decimal value)
    {
        lock (_compactionService.SyncRoot)
        {
            _compactionService.ThrowIfUnavailable();
            var index = GetNextIndex();
            return _compactionService.AddValue(index, date, value);
        }
    }

    /// <summary>
    /// Appends a batch of observations.
    /// </summary>
    /// <param name="observations">Observations to append.</param>
    /// <returns>Last WAL sequence number.</returns>
    public long AppendBatch(ReadOnlySpan<(DateTime Date, decimal Value)> observations)
    {
        lock (_compactionService.SyncRoot)
        {
            _compactionService.ThrowIfUnavailable();
            if (observations.IsEmpty)
            {
                return 0;
            }

            var startIndex = GetNextIndex();
            return _compactionService.AddValuesBatch(startIndex, observations);
        }
    }

    /// <summary>
    /// Gets a value at specific index.
    /// </summary>
    /// <param name="index">Zero-based index.</param>
    /// <param name="value">The value if found.</param>
    /// <returns>True if found.</returns>
    public bool TryGetValue(int index, out decimal value)
    {
        return _compactionService.TryGetLatestValue(index, out value);
    }

    /// <summary>
    /// Gets the first observation.
    /// </summary>
    /// <returns>First observation or null if empty.</returns>
    public (DateTime Date, decimal Value)? GetFirst()
    {
        lock (_compactionService.SyncRoot)
        {
            _compactionService.ThrowIfUnavailable();
            var reader = _compactionService.PersistedReader;
            if (reader != null && reader.ObservationCount > 0)
            {
                return reader.GetFirst();
            }

            if (_compactionService.ActiveMemTable.TryGetMinValue(out _, out var date, out var value))
            {
                return (date, value);
            }

            return null;
        }
    }

    /// <summary>
    /// Gets the latest observation.
    /// </summary>
    /// <returns>Latest observation or null if empty.</returns>
    public (DateTime Date, decimal Value)? GetLatest()
    {
        lock (_compactionService.SyncRoot)
        {
            _compactionService.ThrowIfUnavailable();

            var memTable = _compactionService.ActiveMemTable;
            var hasMemValue = memTable.TryGetMaxValue(out var maxMemIndex, out var memDate, out var memValue);

            var reader = _compactionService.PersistedReader;
            var maxPersistedIndex = reader != null ? (int)reader.ObservationCount - 1 : -1;

            if (hasMemValue && maxMemIndex >= maxPersistedIndex)
            {
                return (memDate, memValue);
            }

            if (reader != null)
            {
                for (var idx = maxPersistedIndex; idx >= 0; idx--)
                {
                    if (hasMemValue && idx <= maxMemIndex)
                    {
                        return (memDate, memValue);
                    }

                    if (!memTable.IsDeleted(idx))
                    {
                        return reader.GetAt(idx);
                    }
                }
            }

            if (hasMemValue)
            {
                return (memDate, memValue);
            }

            return null;
        }
    }

    /// <summary>
    /// Gets observations in a date range.
    /// </summary>
    /// <param name="startDate">Start date (inclusive).</param>
    /// <param name="endDate">End date (inclusive).</param>
    /// <returns>Array of observations.</returns>
    public (DateTime Date, decimal Value)[] GetRange(DateTime startDate, DateTime endDate)
    {
        lock (_compactionService.SyncRoot)
        {
            _compactionService.ThrowIfUnavailable();
            var reader = _compactionService.PersistedReader;
            var memTable = _compactionService.ActiveMemTable;
            if (reader == null)
            {
                return memTable.GetRangeStandalone(startDate, endDate);
            }

            var persistedSlice = reader.GetRangeSpan(startDate, endDate);
            return memTable.MergeRangeWithPersisted(startDate, endDate, persistedSlice);
        }
    }

    /// <summary>
    /// Adds a revision to an observation.
    /// </summary>
    /// <param name="observationIndex">Index of the observation.</param>
    /// <param name="revision">The revision entry.</param>
    /// <returns>WAL sequence number.</returns>
    public long AddRevision(int observationIndex, in RevisionEntry revision)
    {
        return _compactionService.AddRevision(observationIndex, in revision);
    }

    /// <summary>
    /// Gets all revisions for an observation (newest first).
    /// </summary>
    /// <param name="observationIndex">Index of the observation.</param>
    /// <returns>List of revisions.</returns>
    public IReadOnlyList<RevisionEntry> GetRevisions(int observationIndex)
    {
        return _compactionService.GetRevisions(observationIndex);
    }

    /// <summary>
    /// Deletes an observation (logical delete).
    /// </summary>
    /// <param name="observationIndex">Index to delete.</param>
    /// <returns>WAL sequence number.</returns>
    public long Delete(int observationIndex)
    {
        return _compactionService.Delete(observationIndex);
    }

    /// <summary>
    /// Forces immediate compaction.
    /// </summary>
    public void Flush()
    {
        _compactionService.ForceCompaction();
    }

    /// <summary>
    /// Writes a checkpoint marker for recovery.
    /// </summary>
    /// <returns>WAL sequence number.</returns>
    public long Checkpoint()
    {
        return _compactionService.WriteCheckpoint();
    }

    /// <summary>
    /// Gets all values as a list.
    /// </summary>
    /// <returns>List of all observations.</returns>
#pragma warning disable MA0016 // Prefer abstraction - List allows efficient indexing and modification
    public List<(DateTime Date, decimal Value)> GetAll()
#pragma warning restore MA0016
    {
        lock (_compactionService.SyncRoot)
        {
            _compactionService.ThrowIfUnavailable();
            var reader = _compactionService.PersistedReader;
            if (reader == null)
            {
                return [];
            }

            var values = reader.View.GetValuesSpan();
            var results = new List<(DateTime Date, decimal Value)>(values.Length);
            for (var i = 0; i < values.Length; i++)
            {
                ref readonly var entry = ref values[i];
                results.Add((entry.Date, entry.Value));
            }

            return results;
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        // Do not hold the operation lock while joining background compaction.
        _compactionService.Dispose();
    }

    private int GetNextIndex()
    {
        var fileCount = GetOptimizedFileCount();
        if (_compactionService.ActiveMemTable.TryGetMaxValueIndex(out var maxMemIndex))
        {
            return Math.Max(fileCount, maxMemIndex + 1);
        }

        return fileCount;
    }

    private int GetOptimizedFileCount()
    {
        return (int)(_compactionService.PersistedReader?.ObservationCount ?? 0);
    }
}
