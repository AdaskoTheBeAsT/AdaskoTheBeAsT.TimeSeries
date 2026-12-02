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
    private const long ValueEntryMemoryBytes = 4 + 8 + 16;
    private const long RevisionBucketMemoryBytes = 4 + 32;

    private State _state = State.Empty;
    private bool _disposed;

    /// <summary>
    /// Gets the approximate memory usage in bytes.
    /// </summary>
    public long MemoryUsage => Volatile.Read(ref _state).MemoryUsage;

    /// <summary>
    /// Gets the maximum sequence number in this MemTable.
    /// </summary>
    public long MaxSequenceNumber => Volatile.Read(ref _state).MaxSequenceNumber;

    /// <summary>
    /// Gets the number of entries.
    /// </summary>
    public int EntryCount => Volatile.Read(ref _state).EntryCount;

    /// <summary>
    /// Gets whether the MemTable should be flushed based on size.
    /// </summary>
    /// <param name="thresholdBytes">Memory threshold in bytes.</param>
    /// <param name="maxEntries">Maximum number of entries.</param>
    public bool ShouldFlush(long thresholdBytes, int maxEntries)
    {
        var state = Volatile.Read(ref _state);
        return state.MemoryUsage >= thresholdBytes
            || state.EntryCount >= maxEntries
            || state.DeletedIndices.Count >= maxEntries;
    }

    /// <summary>
    /// Adds or updates a value using lock-free CAS.
    /// </summary>
    /// <param name="observationIndex">Position of the observation.</param>
    /// <param name="date">Observation date.</param>
    /// <param name="value">Observation value.</param>
    /// <param name="sequenceNumber">Sequence number of the WAL operation.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void AddValue(int observationIndex, DateTime date, decimal value, long sequenceNumber)
    {
        SpinWait spin = default;

        while (true)
        {
            var current = Volatile.Read(ref _state);
            var isNew = !current.Values.ContainsKey(observationIndex);
            var updatedValues = current.Values.SetItem(observationIndex, (date, value));
            var updatedDeleted = current.DeletedIndices.Remove(observationIndex);
            var updatedMemory = isNew ? current.MemoryUsage + ValueEntryMemoryBytes : current.MemoryUsage;
            var updatedCount = isNew ? current.EntryCount + 1 : current.EntryCount;
            var updatedMaxSeq = Math.Max(current.MaxSequenceNumber, sequenceNumber);

            var next = new State(
                updatedValues,
                current.Revisions,
                updatedDeleted,
                updatedMemory,
                updatedCount,
                updatedMaxSeq);

            if (ReferenceEquals(Interlocked.CompareExchange(ref _state, next, current), current))
            {
                return;
            }

            spin.SpinOnce();
        }
    }

    /// <summary>
    /// Adds a revision entry using lock-free CAS.
    /// </summary>
    /// <param name="observationIndex">Position of the observation.</param>
    /// <param name="revision">Revision to add.</param>
    /// <param name="sequenceNumber">Sequence number of the WAL operation.</param>
    public void AddRevision(int observationIndex, in RevisionEntry revision, long sequenceNumber)
    {
        SpinWait spin = default;

        while (true)
        {
            var current = Volatile.Read(ref _state);
            ImmutableSortedDictionary<int, ImmutableList<RevisionEntry>> updatedRevisions;
            long memoryDelta;

            if (current.Revisions.TryGetValue(observationIndex, out var existingList))
            {
                updatedRevisions = current.Revisions.SetItem(observationIndex, existingList.Add(revision));
                memoryDelta = AtbtConstants.RevisionEntrySize;
            }
            else
            {
                updatedRevisions = current.Revisions.SetItem(observationIndex, [revision]);
                memoryDelta = RevisionBucketMemoryBytes + AtbtConstants.RevisionEntrySize;
            }

            var next = new State(
                current.Values,
                updatedRevisions,
                current.DeletedIndices,
                current.MemoryUsage + memoryDelta,
                current.EntryCount + 1,
                Math.Max(current.MaxSequenceNumber, sequenceNumber));

            if (ReferenceEquals(Interlocked.CompareExchange(ref _state, next, current), current))
            {
                return;
            }

            spin.SpinOnce();
        }
    }

    /// <summary>
    /// Marks an observation as deleted using lock-free CAS.
    /// </summary>
    /// <param name="observationIndex">Position of the observation.</param>
    /// <param name="sequenceNumber">Sequence number of the WAL operation.</param>
    public void MarkDeleted(int observationIndex, long sequenceNumber)
    {
        SpinWait spin = default;

        while (true)
        {
            var current = Volatile.Read(ref _state);
            var updatedDeleted = current.DeletedIndices.Add(observationIndex);
            var updatedValues = current.Values;
            var updatedRevisions = current.Revisions;
            var updatedMemory = current.MemoryUsage;
            var updatedCount = current.EntryCount;

            if (updatedValues.ContainsKey(observationIndex))
            {
                updatedValues = updatedValues.Remove(observationIndex);
                updatedMemory -= ValueEntryMemoryBytes;
                updatedCount--;
            }

            if (updatedRevisions.TryGetValue(observationIndex, out var removedRevisions))
            {
                updatedRevisions = updatedRevisions.Remove(observationIndex);
                updatedMemory -= RevisionBucketMemoryBytes + ((long)removedRevisions.Count * AtbtConstants.RevisionEntrySize);
                updatedCount -= removedRevisions.Count;
            }

            var next = new State(
                updatedValues,
                updatedRevisions,
                updatedDeleted,
                updatedMemory,
                updatedCount,
                Math.Max(current.MaxSequenceNumber, sequenceNumber));

            if (ReferenceEquals(Interlocked.CompareExchange(ref _state, next, current), current))
            {
                return;
            }

            spin.SpinOnce();
        }
    }

    /// <summary>
    /// Lock-free read - just grab current snapshot.
    /// </summary>
    /// <param name="observationIndex">Position of the observation.</param>
    /// <param name="value">Latest value, if found.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool TryGetLatestValue(int observationIndex, out decimal value)
    {
        var state = Volatile.Read(ref _state);
        if (state.DeletedIndices.Contains(observationIndex))
        {
            value = default;
            return false;
        }

        if (state.Values.TryGetValue(observationIndex, out var entry))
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
    /// <param name="observationIndex">Position of the observation.</param>
    /// <param name="date">Observation date, if found.</param>
    /// <param name="value">Latest value, if found.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool TryGetLatestValueWithDate(int observationIndex, out DateTime date, out decimal value)
    {
        var state = Volatile.Read(ref _state);
        if (state.DeletedIndices.Contains(observationIndex))
        {
            date = default;
            value = default;
            return false;
        }

        if (state.Values.TryGetValue(observationIndex, out var entry))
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
    /// <param name="observationIndex">Position of the observation.</param>
    public IReadOnlyList<RevisionEntry> GetRevisions(int observationIndex)
    {
        var state = Volatile.Read(ref _state);
        if (state.Revisions.TryGetValue(observationIndex, out var list))
        {
            return list.OrderByDescending(r => r.RevisionDateTicks).ToList();
        }

        return [];
    }

    /// <summary>
    /// Checks if an observation is marked as deleted.
    /// </summary>
    /// <param name="observationIndex">Position of the observation.</param>
    public bool IsDeleted(int observationIndex)
    {
        return Volatile.Read(ref _state).DeletedIndices.Contains(observationIndex);
    }

    /// <summary>
    /// Gets all observation indices with values (sorted).
    /// </summary>
    public IReadOnlyList<int> GetValueIndices()
    {
        return [.. Volatile.Read(ref _state).Values.Keys];
    }

    /// <summary>
    /// Gets all observation indices with revisions (sorted).
    /// </summary>
    public IReadOnlyList<int> GetRevisionIndices()
    {
        return [.. Volatile.Read(ref _state).Revisions.Keys];
    }

    /// <summary>
    /// Gets all deleted indices (sorted).
    /// </summary>
    public IReadOnlyList<int> GetDeletedIndices()
    {
        return [.. Volatile.Read(ref _state).DeletedIndices.OrderBy(x => x)];
    }

    /// <summary>
    /// Creates a snapshot for compaction. Lock-free operation.
    /// </summary>
    public MemTableSnapshot CreateSnapshot()
    {
        var state = Volatile.Read(ref _state);

        return new MemTableSnapshot(
            values: state.Values.ToDictionary(kv => kv.Key, kv => kv.Value),
            revisions: state.Revisions.ToDictionary(
                kv => kv.Key,
                kv => (IReadOnlyList<RevisionEntry>)kv.Value.ToList()),
            deletedIndices: [.. state.DeletedIndices],
            maxSequenceNumber: state.MaxSequenceNumber);
    }

    /// <summary>
    /// Clears all entries.
    /// </summary>
    public void Clear()
    {
        SpinWait spin = default;

        while (true)
        {
            var current = Volatile.Read(ref _state);
            var next = new State(
                ImmutableSortedDictionary<int, (DateTime Date, decimal Value)>.Empty,
                ImmutableSortedDictionary<int, ImmutableList<RevisionEntry>>.Empty,
                ImmutableHashSet<int>.Empty,
                memoryUsage: 0,
                entryCount: 0,
                maxSequenceNumber: current.MaxSequenceNumber);

            if (ReferenceEquals(Interlocked.CompareExchange(ref _state, next, current), current))
            {
                return;
            }

            spin.SpinOnce();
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
    }

    private sealed class State
    {
        public static readonly State Empty = new(
            ImmutableSortedDictionary<int, (DateTime Date, decimal Value)>.Empty,
            ImmutableSortedDictionary<int, ImmutableList<RevisionEntry>>.Empty,
            ImmutableHashSet<int>.Empty,
            memoryUsage: 0,
            entryCount: 0,
            maxSequenceNumber: 0);

        public State(
            ImmutableSortedDictionary<int, (DateTime Date, decimal Value)> values,
            ImmutableSortedDictionary<int, ImmutableList<RevisionEntry>> revisions,
            ImmutableHashSet<int> deletedIndices,
            long memoryUsage,
            int entryCount,
            long maxSequenceNumber)
        {
            Values = values;
            Revisions = revisions;
            DeletedIndices = deletedIndices;
            MemoryUsage = memoryUsage;
            EntryCount = entryCount;
            MaxSequenceNumber = maxSequenceNumber;
        }

        public ImmutableSortedDictionary<int, (DateTime Date, decimal Value)> Values { get; }

        public ImmutableSortedDictionary<int, ImmutableList<RevisionEntry>> Revisions { get; }

        public ImmutableHashSet<int> DeletedIndices { get; }

        public long MemoryUsage { get; }

        public int EntryCount { get; }

        public long MaxSequenceNumber { get; }
    }
}
