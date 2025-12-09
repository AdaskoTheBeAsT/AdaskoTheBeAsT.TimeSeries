using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace AdaskoTheBeAsT.TimeSeries.Serialization;

/// <summary>
/// High-level facade for time series storage with WAL durability and background compaction.
/// Provides unified read/write API with automatic optimization.
/// </summary>
public sealed class TimeSeriesStore : IDisposable
{
    private readonly string _basePath;
    private readonly CompactionService _compactionService;
    private bool _disposed;

    /// <summary>
    /// Initializes a new instance of the <see cref="TimeSeriesStore"/> class.
    /// </summary>
    /// <param name="basePath">Base path for time series files (without extension).</param>
    /// <param name="options">Configuration options.</param>
    public TimeSeriesStore(string basePath, TimeSeriesOptions? options = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(basePath);

        _basePath = basePath;
        _compactionService = new CompactionService(basePath, options ?? TimeSeriesOptions.Default);
    }

    /// <summary>
    /// Gets the current observation count (from optimized file + MemTable).
    /// </summary>
    public int ObservationCount
    {
        get
        {
            var fileCount = GetOptimizedFileCount();
            var memTableCount = GetActiveMemTableValueIndices().Count;

            // This is approximate - some MemTable entries may already exist in file
            return Math.Max(fileCount, memTableCount);
        }
    }

    /// <summary>
    /// Gets the current WAL sequence number.
    /// </summary>
    public long CurrentSequenceNumber => _compactionService.CurrentSequenceNumber;

    /// <summary>
    /// Appends a single observation.
    /// </summary>
    /// <param name="date">Observation date.</param>
    /// <param name="value">Observation value.</param>
    /// <returns>WAL sequence number.</returns>
    public long Append(DateTime date, decimal value)
    {
        var index = GetNextIndex();
        return _compactionService.AddValue(index, date, value);
    }

    /// <summary>
    /// Appends a batch of observations.
    /// </summary>
    /// <param name="observations">Observations to append.</param>
    /// <returns>Last WAL sequence number.</returns>
    public long AppendBatch(ReadOnlySpan<(DateTime Date, decimal Value)> observations)
    {
        var startIndex = GetNextIndex();
        long lastSeqNum = 0;

        for (var i = 0; i < observations.Length; i++)
        {
            var (date, value) = observations[i];
            lastSeqNum = _compactionService.AddValue(startIndex + i, date, value);
        }

        return lastSeqNum;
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
        var optimizedPath = _basePath + ".atbt";
        if (File.Exists(optimizedPath))
        {
            try
            {
                using var reader = CreateReader(optimizedPath);
                if (reader.ObservationCount > 0)
                {
                    return reader.GetFirst();
                }
            }
            catch (IOException)
            {
                // File may have been swapped during read, fall through to MemTable
            }
        }

        // Check MemTable
        var indices = GetActiveMemTableValueIndices();
        if (indices.Count > 0 && _compactionService.TryGetLatestValueWithDate(indices[0], out var date, out var value))
        {
            return (date, value);
        }

        return null;
    }

    /// <summary>
    /// Gets the latest observation.
    /// </summary>
    /// <returns>Latest observation or null if empty.</returns>
    public (DateTime Date, decimal Value)? GetLatest()
    {
        // Check MemTable first (most recent)
        var indices = GetActiveMemTableValueIndices();
        if (indices.Count > 0)
        {
            var lastIndex = indices[^1];
            if (_compactionService.TryGetLatestValueWithDate(lastIndex, out var date, out var value))
            {
                return (date, value);
            }
        }

        // Fall back to optimized file
        var optimizedPath = _basePath + ".atbt";
        if (File.Exists(optimizedPath))
        {
            try
            {
                using var reader = CreateReader(optimizedPath);
                if (reader.ObservationCount > 0)
                {
                    return reader.GetLatest();
                }
            }
            catch (IOException)
            {
                // File may have been swapped during read
            }
        }

        return null;
    }

    /// <summary>
    /// Gets observations in a date range.
    /// </summary>
    /// <param name="startDate">Start date (inclusive).</param>
    /// <param name="endDate">End date (inclusive).</param>
    /// <returns>Array of observations.</returns>
    public (DateTime Date, decimal Value)[] GetRange(DateTime startDate, DateTime endDate)
    {
        var results = new List<(DateTime Date, decimal Value)>();

        // Get from optimized file
        var optimizedPath = _basePath + ".atbt";
        if (File.Exists(optimizedPath))
        {
            try
            {
                using var reader = CreateReader(optimizedPath);
                var fileResults = reader.GetRange(startDate, endDate);
                results.AddRange(fileResults.Select(e => (e.Date, e.Value)));
            }
            catch (IOException)
            {
                // File may have been swapped during read, continue with MemTable only
            }
        }

        // Merge with MemTable (MemTable values override file values)
        var memIndices = GetActiveMemTableValueIndices();

        foreach (var index in memIndices)
        {
            if (_compactionService.TryGetLatestValueWithDate(index, out var date, out var value)
                && date >= startDate && date <= endDate)
            {
                // Remove existing entry with same date if any
                results.RemoveAll(r => r.Date == date);
                results.Add((date, value));
            }
        }

        return [.. results.OrderBy(r => r.Date)];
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
        var results = new List<(DateTime Date, decimal Value)>();

        var optimizedPath = _basePath + ".atbt";
        if (File.Exists(optimizedPath))
        {
            try
            {
                using var reader = CreateReader(optimizedPath);
                var count = reader.ObservationCount;
                for (var i = 0; i < count; i++)
                {
                    results.Add(reader.GetAt(i));
                }
            }
            catch (IOException)
            {
                // File may have been swapped during read
            }
        }

        return results;
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _compactionService.Dispose();
    }

    private static TimeSeriesReader CreateReader(string filePath)
    {
        return new TimeSeriesReader(new MemoryMappedByteSource(filePath), ownsSource: true);
    }

    /// <summary>
    /// Gets the value indices from the active MemTable safely.
    /// </summary>
    private IReadOnlyList<int> GetActiveMemTableValueIndices()
    {
        // Use the CompactionService's thread-safe accessor
        return _compactionService.ActiveMemTable.GetValueIndices();
    }

    private int GetNextIndex()
    {
        var fileCount = GetOptimizedFileCount();
        var memIndices = GetActiveMemTableValueIndices();

        if (memIndices.Count > 0)
        {
            return Math.Max(fileCount, memIndices[^1] + 1);
        }

        return fileCount;
    }

    private int GetOptimizedFileCount()
    {
        var optimizedPath = _basePath + ".atbt";
        if (!File.Exists(optimizedPath))
        {
            return 0;
        }

        try
        {
            using var reader = CreateReader(optimizedPath);
            return (int)reader.ObservationCount;
        }
        catch (IOException)
        {
            // File may have been swapped during read
            return 0;
        }
    }
}
