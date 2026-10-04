using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;

namespace AdaskoTheBeAsT.TimeSeries.Serialization;

/// <summary>
/// Lock-free in-memory buffer using immutable collections and CAS operations.
/// Optimized for read-heavy workloads with concurrent access.
/// </summary>
public sealed class LockFreeMemTable : IDisposable
{
    private ImmutableSortedDictionary<int, (DateTime Date, decimal Value)> _values =
        ImmutableSortedDictionary<int, (DateTime Date, decimal Value)>.Empty;

    private ImmutableSortedDictionary<int, ImmutableList<RevisionEntry>> _revisions =
        ImmutableSortedDictionary<int, ImmutableList<RevisionEntry>>.Empty;

    private ImmutableHashSet<int> _deletedIndices = ImmutableHashSet<int>.Empty;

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
    public bool ShouldFlush(long thresholdBytes, int maxEntries) =>
        Volatile.Read(ref _memoryUsage) >= thresholdBytes ||
        Volatile.Read(ref _entryCount) >= maxEntries;

    /// <summary>
    /// Adds or updates a value using lock-free CAS.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void AddValue(int observationIndex, DateTime date, decimal value, long sequenceNumber)
    {
        SpinWait spin = default;

        while (true)
        {
            var current = Volatile.Read(ref _values);
            var isNew = !current.ContainsKey(observationIndex);
            var updated = current.SetItem(observationIndex, (date, value));

            if (ReferenceEquals(
                Interlocked.CompareExchange(ref _values, updated, current),
                current))
            {
                if (isNew)
                {
                    Interlocked.Add(ref _memoryUsage, 4 + 8 + 16);
                    Interlocked.Increment(ref _entryCount);
                }

                RemoveFromDeletedCAS(observationIndex);
                UpdateMaxSequenceNumber(sequenceNumber);
                return;
            }

            spin.SpinOnce();
        }
    }

    /// <summary>
    /// Adds a revision entry using lock-free CAS.
    /// </summary>
    public void AddRevision(int observationIndex, in RevisionEntry revision, long sequenceNumber)
    {
        SpinWait spin = default;

        while (true)
        {
            var current = Volatile.Read(ref _revisions);
            ImmutableSortedDictionary<int, ImmutableList<RevisionEntry>> updated;
            bool isNewKey;

            if (current.TryGetValue(observationIndex, out var existingList))
            {
                updated = current.SetItem(observationIndex, existingList.Add(revision));
                isNewKey = false;
            }
            else
            {
                updated = current.SetItem(observationIndex, [revision]);
                isNewKey = true;
            }

            if (ReferenceEquals(
                Interlocked.CompareExchange(ref _revisions, updated, current),
                current))
            {
                if (isNewKey)
                {
                    Interlocked.Add(ref _memoryUsage, 4 + 32);
                }

                Interlocked.Add(ref _memoryUsage, AtbtConstants.RevisionEntrySize);
                Interlocked.Increment(ref _entryCount);
                UpdateMaxSequenceNumber(sequenceNumber);
                return;
            }

            spin.SpinOnce();
        }
    }

    /// <summary>
    /// Marks an observation as deleted using lock-free CAS.
    /// </summary>
    public void MarkDeleted(int observationIndex, long sequenceNumber)
    {
        SpinWait spin = default;

        // Add to deleted set
        while (true)
        {
            var current = Volatile.Read(ref _deletedIndices);
            var updated = current.Add(observationIndex);

            if (ReferenceEquals(
                Interlocked.CompareExchange(ref _deletedIndices, updated, current),
                current))
            {
                break;
            }

            spin.SpinOnce();
        }

        // Remove from values
        spin = default;
        while (true)
        {
            var current = Volatile.Read(ref _values);
            if (!current.ContainsKey(observationIndex))
            {
                break;
            }

            var updated = current.Remove(observationIndex);
            if (ReferenceEquals(
                Interlocked.CompareExchange(ref _values, updated, current),
                current))
            {
                break;
            }

            spin.SpinOnce();
        }

        UpdateMaxSequenceNumber(sequenceNumber);
    }

    /// <summary>
    /// Lock-free read - just grab current snapshot.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool TryGetLatestValue(int observationIndex, out decimal value)
    {
        var deleted = Volatile.Read(ref _deletedIndices);
        if (deleted.Contains(observationIndex))
        {
            value = default;
            return false;
        }

        var values = Volatile.Read(ref _values);
        if (values.TryGetValue(observationIndex, out var entry))
        {
            value = entry.Value;
            return true;
        }

        value = default;
        return false;
    }

    /// <summary>
    /// Lock-free read with date.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool TryGetLatestValueWithDate(int observationIndex, out DateTime date, out decimal value)
    {
        var deleted = Volatile.Read(ref _deletedIndices);
        if (deleted.Contains(observationIndex))
        {
            date = default;
            value = default;
            return false;
        }

        var values = Volatile.Read(ref _values);
        if (values.TryGetValue(observationIndex, out var entry))
        {
            date = entry.Date;
            value = entry.Value;
            return true;
        }

        date = default;
        value = default;
        return false;
    }

    /// <summary>
    /// Gets all revisions for an observation (newest first).
    /// </summary>
    public IReadOnlyList<RevisionEntry> GetRevisions(int observationIndex)
    {
        var revisions = Volatile.Read(ref _revisions);
        if (revisions.TryGetValue(observationIndex, out var list))
        {
            return list.OrderByDescending(r => r.RevisionDateTicks).ToList();
        }

        return [];
    }

    /// <summary>
    /// Checks if an observation is marked as deleted.
    /// </summary>
    public bool IsDeleted(int observationIndex)
    {
        return Volatile.Read(ref _deletedIndices).Contains(observationIndex);
    }

    /// <summary>
    /// Gets all observation indices with values (sorted).
    /// </summary>
    public IReadOnlyList<int> GetValueIndices()
    {
        return [.. Volatile.Read(ref _values).Keys];
    }

    /// <summary>
    /// Gets all observation indices with revisions (sorted).
    /// </summary>
    public IReadOnlyList<int> GetRevisionIndices()
    {
        return [.. Volatile.Read(ref _revisions).Keys];
    }

    /// <summary>
    /// Gets all deleted indices (sorted).
    /// </summary>
    public IReadOnlyList<int> GetDeletedIndices()
    {
        return [.. Volatile.Read(ref _deletedIndices).OrderBy(x => x)];
    }

    /// <summary>
    /// Creates a snapshot for compaction. Lock-free operation.
    /// </summary>
    public MemTableSnapshot CreateSnapshot()
    {
        var values = Volatile.Read(ref _values);
        var revisions = Volatile.Read(ref _revisions);
        var deleted = Volatile.Read(ref _deletedIndices);

        return new MemTableSnapshot(
            values: values.ToDictionary(kv => kv.Key, kv => kv.Value),
            revisions: revisions.ToDictionary(
                kv => kv.Key,
                kv => (IReadOnlyList<RevisionEntry>)kv.Value.ToList()),
            deletedIndices: [.. deleted],
            maxSequenceNumber: Interlocked.Read(ref _maxSequenceNumber));
    }

    /// <summary>
    /// Clears all entries.
    /// </summary>
    public void Clear()
    {
        Volatile.Write(
            ref _values,
            ImmutableSortedDictionary<int, (DateTime, decimal)>.Empty);
        Volatile.Write(
            ref _revisions,
            ImmutableSortedDictionary<int, ImmutableList<RevisionEntry>>.Empty);
        Volatile.Write(ref _deletedIndices, ImmutableHashSet<int>.Empty);
        Interlocked.Exchange(ref _memoryUsage, 0);
        Interlocked.Exchange(ref _entryCount, 0);
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
    }

    private void RemoveFromDeletedCAS(int observationIndex)
    {
        SpinWait spin = default;

        while (true)
        {
            var current = Volatile.Read(ref _deletedIndices);
            if (!current.Contains(observationIndex))
            {
                return;
            }

            var updated = current.Remove(observationIndex);
            if (ReferenceEquals(
                Interlocked.CompareExchange(ref _deletedIndices, updated, current),
                current))
            {
                return;
            }

            spin.SpinOnce();
        }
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
