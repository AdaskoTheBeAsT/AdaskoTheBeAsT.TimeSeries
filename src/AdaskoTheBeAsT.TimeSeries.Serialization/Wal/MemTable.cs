using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;

#pragma warning disable ParallelChecker // False positive - all access protected by ReaderWriterLockSlim

namespace AdaskoTheBeAsT.TimeSeries.Serialization;

/// <summary>
/// In-memory buffer for recent writes, optimized for fast writes and sorted iteration.
/// Thread-safe for concurrent reads and writes.
/// </summary>
public sealed class MemTable : IDisposable
{
    private readonly SortedDictionary<int, (DateTime Date, decimal Value)> _values = new();
    private readonly SortedDictionary<int, List<RevisionEntry>> _revisions = new();
    private readonly SortedSet<int> _deletedIndices = [];
    private readonly ReaderWriterLockSlim _lock = new();
    private long _memoryUsage;
    private long _maxSequenceNumber;
    private int _entryCount;
    private bool _disposed;

    /// <summary>
    /// Gets the approximate memory usage in bytes.
    /// </summary>
    public long MemoryUsage => Interlocked.Read(ref _memoryUsage);

    /// <summary>
    /// Gets the maximum sequence number in this MemTable.
    /// </summary>
    public long MaxSequenceNumber => Interlocked.Read(ref _maxSequenceNumber);

    /// <summary>
    /// Gets the number of entries.
    /// </summary>
    public int EntryCount => Volatile.Read(ref _entryCount);

    /// <summary>
    /// Gets whether the MemTable should be flushed based on size.
    /// </summary>
    /// <param name="thresholdBytes">Memory threshold in bytes.</param>
    /// <param name="maxEntries">Maximum number of entries.</param>
    public bool ShouldFlush(long thresholdBytes, int maxEntries) =>
        MemoryUsage >= thresholdBytes || EntryCount >= maxEntries;

    /// <summary>
    /// Adds or updates a value.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void AddValue(int observationIndex, DateTime date, decimal value, long sequenceNumber)
    {
        _lock.EnterWriteLock();
        try
        {
            var isNew = !_values.ContainsKey(observationIndex);
            _values[observationIndex] = (date, value);
            _deletedIndices.Remove(observationIndex);

            if (isNew)
            {
                Interlocked.Add(ref _memoryUsage, 4 + 8 + 16); // int key + DateTime + decimal value
                Interlocked.Increment(ref _entryCount);
            }

            UpdateMaxSequenceNumber(sequenceNumber);
        }
        finally
        {
            _lock.ExitWriteLock();
        }
    }

    /// <summary>
    /// Adds a revision entry.
    /// </summary>
    public void AddRevision(int observationIndex, in RevisionEntry revision, long sequenceNumber)
    {
        _lock.EnterWriteLock();
        try
        {
            if (!_revisions.TryGetValue(observationIndex, out var list))
            {
                list = [];
                _revisions[observationIndex] = list;
                Interlocked.Add(ref _memoryUsage, 4 + 32); // int key + list overhead
            }

            list.Add(revision);
            Interlocked.Add(ref _memoryUsage, AtbtConstants.RevisionEntrySize);
            Interlocked.Increment(ref _entryCount);
            UpdateMaxSequenceNumber(sequenceNumber);
        }
        finally
        {
            _lock.ExitWriteLock();
        }
    }

    /// <summary>
    /// Marks an observation as deleted.
    /// </summary>
    public void MarkDeleted(int observationIndex, long sequenceNumber)
    {
        _lock.EnterWriteLock();
        try
        {
            _deletedIndices.Add(observationIndex);
            _values.Remove(observationIndex);
            UpdateMaxSequenceNumber(sequenceNumber);
        }
        finally
        {
            _lock.ExitWriteLock();
        }
    }

    /// <summary>
    /// Tries to get the latest value for an observation.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool TryGetLatestValue(int observationIndex, out decimal value)
    {
        _lock.EnterReadLock();
        try
        {
            if (_deletedIndices.Contains(observationIndex))
            {
                value = default;
                return false;
            }

            if (_values.TryGetValue(observationIndex, out var entry))
            {
                value = entry.Value;
                return true;
            }

            value = default;
            return false;
        }
        finally
        {
            _lock.ExitReadLock();
        }
    }

    /// <summary>
    /// Tries to get the latest value with its date for an observation.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool TryGetLatestValueWithDate(int observationIndex, out DateTime date, out decimal value)
    {
        _lock.EnterReadLock();
        try
        {
            if (_deletedIndices.Contains(observationIndex))
            {
                date = default;
                value = default;
                return false;
            }

            if (_values.TryGetValue(observationIndex, out var entry))
            {
                date = entry.Date;
                value = entry.Value;
                return true;
            }

            date = default;
            value = default;
            return false;
        }
        finally
        {
            _lock.ExitReadLock();
        }
    }

    /// <summary>
    /// Gets all revisions for an observation (newest first).
    /// </summary>
    public IReadOnlyList<RevisionEntry> GetRevisions(int observationIndex)
    {
        _lock.EnterReadLock();
        try
        {
            if (_revisions.TryGetValue(observationIndex, out var list))
            {
                return list
                    .OrderByDescending(r => r.RevisionDateTicks)
                    .ToList();
            }

            return [];
        }
        finally
        {
            _lock.ExitReadLock();
        }
    }

    /// <summary>
    /// Checks if an observation is marked as deleted.
    /// </summary>
    public bool IsDeleted(int observationIndex)
    {
        _lock.EnterReadLock();
        try
        {
            return _deletedIndices.Contains(observationIndex);
        }
        finally
        {
            _lock.ExitReadLock();
        }
    }

    /// <summary>
    /// Gets all observation indices with values (sorted).
    /// </summary>
    public IReadOnlyList<int> GetValueIndices()
    {
        _lock.EnterReadLock();
        try
        {
            return [.. _values.Keys];
        }
        finally
        {
            _lock.ExitReadLock();
        }
    }

    /// <summary>
    /// Gets all observation indices with revisions (sorted).
    /// </summary>
    public IReadOnlyList<int> GetRevisionIndices()
    {
        _lock.EnterReadLock();
        try
        {
            return [.. _revisions.Keys];
        }
        finally
        {
            _lock.ExitReadLock();
        }
    }

    /// <summary>
    /// Gets all deleted indices (sorted).
    /// </summary>
    public IReadOnlyList<int> GetDeletedIndices()
    {
        _lock.EnterReadLock();
        try
        {
            return [.. _deletedIndices];
        }
        finally
        {
            _lock.ExitReadLock();
        }
    }

    /// <summary>
    /// Creates a snapshot for compaction (freezes current state).
    /// </summary>
    public MemTableSnapshot CreateSnapshot()
    {
        _lock.EnterReadLock();
        try
        {
            var revisionsSnapshot = _revisions.ToDictionary(
                kv => kv.Key,
                kv => (IReadOnlyList<RevisionEntry>)kv.Value.ToList());

            return new MemTableSnapshot(
                values: new Dictionary<int, (DateTime Date, decimal Value)>(_values),
                revisions: revisionsSnapshot,
                deletedIndices: [.. _deletedIndices],
                maxSequenceNumber: _maxSequenceNumber);
        }
        finally
        {
            _lock.ExitReadLock();
        }
    }

    /// <summary>
    /// Clears all entries.
    /// </summary>
    public void Clear()
    {
        _lock.EnterWriteLock();
        try
        {
            _values.Clear();
            _revisions.Clear();
            _deletedIndices.Clear();
            Interlocked.Exchange(ref _memoryUsage, 0);
            Interlocked.Exchange(ref _entryCount, 0);
        }
        finally
        {
            _lock.ExitWriteLock();
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _lock.Dispose();
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private void UpdateMaxSequenceNumber(long sequenceNumber)
    {
        long current;
        do
        {
            current = Interlocked.Read(ref _maxSequenceNumber);
            if (sequenceNumber <= current)
            {
                return;
            }
        }
        while (Interlocked.CompareExchange(ref _maxSequenceNumber, sequenceNumber, current) != current);
    }
}
