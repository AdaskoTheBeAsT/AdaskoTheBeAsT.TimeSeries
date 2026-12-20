using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Threading;

#pragma warning disable ParallelChecker // False positive - all access protected by ReaderWriterLockSlim

namespace AdaskoTheBeAsT.TimeSeries.Serialization;

/// <summary>
/// In-memory buffer for recent writes, backed by a contiguous dense append array
/// for sequential observations plus a flat inline-slot hash table for sparse updates and tombstones.
/// Thread-safe for concurrent reads and writes.
/// </summary>
public sealed class MemTable : IDisposable
{
    private const byte SlotEmpty = 0;
    private const byte SlotPresent = 1;
    private const byte SlotDeleted = 2;
    private const long ValueEntryMemoryBytes = 4 + 8 + 16; // int key + DateTime + decimal value
    private const int RetainedDenseCapacityLimit = 4096;

    private readonly Dictionary<int, ValueSlot> _sparse = [];
    private readonly Dictionary<int, RevisionBucket> _revisions = [];
    private readonly ReaderWriterLockSlim _lock = new();

    private ValueSlot[] _denseSlots = [];
    private int _denseBaseIndex = -1;
    private int _denseLength;
    private int _denseDeletedCount;
    private bool _denseDatesStrictlyIncreasing = true;
    private long _lastDenseDateTicks = long.MinValue;

    private long _memoryUsage;
    private long _maxSequenceNumber;
    private int _entryCount;
    private int _valueCount;
    private int _deletedCount;
    private int _minValueIndex = int.MaxValue;
    private int _maxValueIndex = int.MinValue;
    private bool _boundsDirty;
    private bool _disposed;

    /// <summary>
    /// Gets the approximate memory usage in bytes.
    /// </summary>
    public long MemoryUsage => Volatile.Read(ref _memoryUsage);

    /// <summary>
    /// Gets the maximum sequence number in this MemTable.
    /// </summary>
    public long MaxSequenceNumber => Volatile.Read(ref _maxSequenceNumber);

    /// <summary>
    /// Gets the number of entries (values + revisions).
    /// </summary>
    public int EntryCount => Volatile.Read(ref _entryCount);

    internal int ValueCount => Volatile.Read(ref _valueCount);

    internal int DeletedCount => Volatile.Read(ref _deletedCount);

    internal bool HasChanges => Volatile.Read(ref _entryCount) > 0 || Volatile.Read(ref _deletedCount) > 0;

    internal bool HasRevisions => _revisions.Count > 0;

    /// <summary>
    /// Gets whether the MemTable should be flushed based on size.
    /// </summary>
    /// <param name="thresholdBytes">Memory threshold in bytes.</param>
    /// <param name="maxEntries">Maximum number of entries.</param>
    public bool ShouldFlush(long thresholdBytes, int maxEntries) =>
        MemoryUsage >= thresholdBytes || EntryCount >= maxEntries || DeletedCount >= maxEntries;

    /// <summary>
    /// Adds or updates a value.
    /// </summary>
    /// <param name="observationIndex">Position of the observation.</param>
    /// <param name="date">Observation date.</param>
    /// <param name="value">Observation value.</param>
    /// <param name="sequenceNumber">Sequence number of the WAL operation.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void AddValue(int observationIndex, DateTime date, decimal value, long sequenceNumber)
    {
        _lock.EnterWriteLock();
        try
        {
            AddValueCore(observationIndex, date, value);
            if (sequenceNumber > _maxSequenceNumber)
            {
                Volatile.Write(ref _maxSequenceNumber, sequenceNumber);
            }
        }
        finally
        {
            _lock.ExitWriteLock();
        }
    }

    /// <summary>
    /// Adds a revision entry.
    /// </summary>
    /// <param name="observationIndex">Position of the observation.</param>
    /// <param name="revision">Revision to add.</param>
    /// <param name="sequenceNumber">Sequence number of the WAL operation.</param>
    public void AddRevision(int observationIndex, in RevisionEntry revision, long sequenceNumber)
    {
        _lock.EnterWriteLock();
        try
        {
            ref var bucket = ref CollectionsMarshal.GetValueRefOrAddDefault(_revisions, observationIndex, out var exists);
            if (!exists || bucket == null)
            {
                bucket = new RevisionBucket();
                Volatile.Write(ref _memoryUsage, _memoryUsage + 4 + 32);
            }

            bucket.Add(in revision);
            Volatile.Write(ref _memoryUsage, _memoryUsage + AtbtConstants.RevisionEntrySize);
            Volatile.Write(ref _entryCount, _entryCount + 1);
            if (sequenceNumber > _maxSequenceNumber)
            {
                Volatile.Write(ref _maxSequenceNumber, sequenceNumber);
            }
        }
        finally
        {
            _lock.ExitWriteLock();
        }
    }

    /// <summary>
    /// Marks an observation as deleted.
    /// </summary>
    /// <param name="observationIndex">Position of the observation.</param>
    /// <param name="sequenceNumber">Sequence number of the WAL operation.</param>
    public void MarkDeleted(int observationIndex, long sequenceNumber)
    {
        _lock.EnterWriteLock();
        try
        {
            var denseOffset = (uint)(observationIndex - _denseBaseIndex);
            if (_denseLength > 0 && denseOffset < (uint)_denseLength)
            {
                if (TryMarkSlotDeleted(ref _denseSlots[denseOffset], observationIndex, alreadyExists: true))
                {
                    _denseDeletedCount++;
                }
            }
            else
            {
                ref var slot = ref CollectionsMarshal.GetValueRefOrAddDefault(_sparse, observationIndex, out var exists);
                TryMarkSlotDeleted(ref slot, observationIndex, exists);
            }

            if (_revisions.Remove(observationIndex, out var removedBucket))
            {
                Volatile.Write(
                    ref _memoryUsage,
                    _memoryUsage - (4 + 32 + ((long)removedBucket.Entries.Count * AtbtConstants.RevisionEntrySize)));
                Volatile.Write(ref _entryCount, _entryCount - removedBucket.Entries.Count);
            }

            if (sequenceNumber > _maxSequenceNumber)
            {
                Volatile.Write(ref _maxSequenceNumber, sequenceNumber);
            }
        }
        finally
        {
            _lock.ExitWriteLock();
        }
    }

    /// <summary>
    /// Tries to get the latest value for an observation.
    /// </summary>
    /// <param name="observationIndex">Position of the observation.</param>
    /// <param name="value">Latest value, if found.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool TryGetLatestValue(int observationIndex, out decimal value)
    {
        _lock.EnterReadLock();
        try
        {
            if (TryLookupSlot(observationIndex, out var slot) && slot.State == SlotPresent)
            {
                value = slot.Value;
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
    /// <param name="observationIndex">Position of the observation.</param>
    /// <param name="date">Observation date, if found.</param>
    /// <param name="value">Latest value, if found.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool TryGetLatestValueWithDate(int observationIndex, out DateTime date, out decimal value)
    {
        _lock.EnterReadLock();
        try
        {
            if (TryLookupSlot(observationIndex, out var slot) && slot.State == SlotPresent)
            {
                date = slot.Date;
                value = slot.Value;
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
    /// <param name="observationIndex">Position of the observation.</param>
    public IReadOnlyList<RevisionEntry> GetRevisions(int observationIndex)
    {
        _lock.EnterReadLock();
        try
        {
            if (_revisions.TryGetValue(observationIndex, out var bucket))
            {
                return bucket.ToSortedDescendingArray();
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
    /// <param name="observationIndex">Position of the observation.</param>
    public bool IsDeleted(int observationIndex)
    {
        _lock.EnterReadLock();
        try
        {
            return TryLookupSlot(observationIndex, out var slot) && slot.State == SlotDeleted;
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
            if (_valueCount == 0)
            {
                return [];
            }

            var indices = new int[_valueCount];
            var pos = 0;
            for (var i = 0; i < _denseLength; i++)
            {
                if (_denseSlots[i].State == SlotPresent)
                {
                    indices[pos++] = _denseBaseIndex + i;
                }
            }

            if (_sparse.Count > 0)
            {
                foreach (var (idx, slot) in _sparse)
                {
                    if (slot.State == SlotPresent)
                    {
                        indices[pos++] = idx;
                    }
                }

                Array.Sort(indices, 0, pos);
            }

            return indices;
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
            if (_revisions.Count == 0)
            {
                return [];
            }

            var indices = new int[_revisions.Count];
            var pos = 0;
            foreach (var key in _revisions.Keys)
            {
                indices[pos++] = key;
            }

            Array.Sort(indices);
            return indices;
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
            if (_deletedCount == 0)
            {
                return [];
            }

            var indices = new int[_deletedCount];
            var pos = 0;
            if (_denseDeletedCount > 0)
            {
                for (var i = 0; i < _denseLength; i++)
                {
                    if (_denseSlots[i].State == SlotDeleted)
                    {
                        indices[pos++] = _denseBaseIndex + i;
                    }
                }
            }

            if (_sparse.Count > 0)
            {
                foreach (var (idx, slot) in _sparse)
                {
                    if (slot.State == SlotDeleted)
                    {
                        indices[pos++] = idx;
                    }
                }

                Array.Sort(indices, 0, pos);
            }

            return indices;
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
            var values = new Dictionary<int, (DateTime Date, decimal Value)>(_valueCount);
            for (var i = 0; i < _denseLength; i++)
            {
                ref readonly var slot = ref _denseSlots[i];
                if (slot.State == SlotPresent)
                {
                    values[_denseBaseIndex + i] = (slot.Date, slot.Value);
                }
            }

            foreach (var (idx, slot) in _sparse)
            {
                if (slot.State == SlotPresent)
                {
                    values[idx] = (slot.Date, slot.Value);
                }
            }

            var revisionsSnapshot = new Dictionary<int, IReadOnlyList<RevisionEntry>>(_revisions.Count);
            foreach (var (idx, bucket) in _revisions)
            {
                revisionsSnapshot[idx] = bucket.Entries.ToArray();
            }

            return new MemTableSnapshot(
                values: values,
                revisions: revisionsSnapshot,
                deletedIndices: CollectDeletedSnapshotIndices(),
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
            if (_denseSlots.Length > RetainedDenseCapacityLimit)
            {
                _denseSlots = [];
            }
            else if (_denseLength > 0)
            {
                Array.Clear(_denseSlots, 0, _denseLength);
            }

            _denseBaseIndex = -1;
            _denseLength = 0;
            _denseDeletedCount = 0;
            _denseDatesStrictlyIncreasing = true;
            _lastDenseDateTicks = long.MinValue;
            _sparse.Clear();
            _revisions.Clear();
            _minValueIndex = int.MaxValue;
            _maxValueIndex = int.MinValue;
            _boundsDirty = false;
            Volatile.Write(ref _memoryUsage, 0);
            Volatile.Write(ref _entryCount, 0);
            Volatile.Write(ref _valueCount, 0);
            Volatile.Write(ref _deletedCount, 0);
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
    internal bool TryGetValueOrDeleted(int observationIndex, out decimal value, out bool isDeleted)
    {
        _lock.EnterReadLock();
        try
        {
            if (TryLookupSlot(observationIndex, out var slot))
            {
                if (slot.State == SlotPresent)
                {
                    value = slot.Value;
                    isDeleted = false;
                    return true;
                }

                if (slot.State == SlotDeleted)
                {
                    value = default;
                    isDeleted = true;
                    return false;
                }
            }

            value = default;
            isDeleted = false;
            return false;
        }
        finally
        {
            _lock.ExitReadLock();
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal bool TryGetValueWithDateOrDeleted(int observationIndex, out DateTime date, out decimal value, out bool isDeleted)
    {
        _lock.EnterReadLock();
        try
        {
            if (TryLookupSlot(observationIndex, out var slot))
            {
                if (slot.State == SlotPresent)
                {
                    date = slot.Date;
                    value = slot.Value;
                    isDeleted = false;
                    return true;
                }

                if (slot.State == SlotDeleted)
                {
                    date = default;
                    value = default;
                    isDeleted = true;
                    return false;
                }
            }

            date = default;
            value = default;
            isDeleted = false;
            return false;
        }
        finally
        {
            _lock.ExitReadLock();
        }
    }

    internal bool TryGetMinValue(out int minIndex, out DateTime date, out decimal value)
    {
        _lock.EnterReadLock();
        try
        {
            if (_valueCount == 0)
            {
                minIndex = -1;
                date = default;
                value = default;
                return false;
            }

            var idx = _boundsDirty ? ComputeMinValueIndex() : _minValueIndex;
            if (TryLookupSlot(idx, out var slot) && slot.State == SlotPresent)
            {
                minIndex = idx;
                date = slot.Date;
                value = slot.Value;
                return true;
            }

            minIndex = -1;
            date = default;
            value = default;
            return false;
        }
        finally
        {
            _lock.ExitReadLock();
        }
    }

    internal bool TryGetMaxValue(out int maxIndex, out DateTime date, out decimal value)
    {
        _lock.EnterReadLock();
        try
        {
            if (_valueCount == 0)
            {
                maxIndex = -1;
                date = default;
                value = default;
                return false;
            }

            var idx = _boundsDirty ? ComputeMaxValueIndex() : _maxValueIndex;
            if (TryLookupSlot(idx, out var slot) && slot.State == SlotPresent)
            {
                maxIndex = idx;
                date = slot.Date;
                value = slot.Value;
                return true;
            }

            maxIndex = -1;
            date = default;
            value = default;
            return false;
        }
        finally
        {
            _lock.ExitReadLock();
        }
    }

    internal bool TryGetMaxValueIndex(out int maxIndex)
    {
        _lock.EnterReadLock();
        try
        {
            if (_valueCount == 0)
            {
                maxIndex = -1;
                return false;
            }

            maxIndex = _boundsDirty ? ComputeMaxValueIndex() : _maxValueIndex;
            return true;
        }
        finally
        {
            _lock.ExitReadLock();
        }
    }

    internal void AddValuesBatch(int startIndex, ReadOnlySpan<(DateTime Date, decimal Value)> observations, long firstSequenceNumber)
    {
        if (observations.IsEmpty)
        {
            return;
        }

        _lock.EnterWriteLock();
        try
        {
            if (_sparse.Count == 0 && (_denseLength == 0 || startIndex == _denseBaseIndex + _denseLength))
            {
                AppendDenseBatch(startIndex, observations);
            }
            else
            {
                for (var i = 0; i < observations.Length; i++)
                {
                    var (date, value) = observations[i];
                    AddValueCore(startIndex + i, date, value);
                }
            }

            var lastSeq = firstSequenceNumber + observations.Length - 1;
            if (lastSeq > _maxSequenceNumber)
            {
                Volatile.Write(ref _maxSequenceNumber, lastSeq);
            }
        }
        finally
        {
            _lock.ExitWriteLock();
        }
    }

    internal (DateTime Date, decimal Value)[] GetRangeStandalone(DateTime startDate, DateTime endDate)
    {
        if (startDate > endDate)
        {
            return [];
        }

        _lock.EnterReadLock();
        try
        {
            if (_valueCount == 0)
            {
                return [];
            }

            var startTicks = startDate.Ticks;
            var endTicks = endDate.Ticks;

            if (_sparse.Count == 0 && _denseDeletedCount == 0 && _denseDatesStrictlyIncreasing && _denseLength > 0)
            {
                return GetRangeDenseFast(startTicks, endTicks);
            }

            var byDate = new Dictionary<long, (DateTime Date, decimal Value)>();
            CollectSortedValuesInRangeIntoMap(startTicks, endTicks, byDate);
            if (byDate.Count == 0)
            {
                return [];
            }

            var result = new (DateTime Date, decimal Value)[byDate.Count];
            var idx = 0;
            foreach (var entry in byDate.Values)
            {
                result[idx++] = entry;
            }

            Array.Sort(result, static (a, b) => a.Date.Ticks.CompareTo(b.Date.Ticks));
            return result;
        }
        finally
        {
            _lock.ExitReadLock();
        }
    }

    internal (DateTime Date, decimal Value)[] MergeRangeWithPersisted(
        DateTime startDate,
        DateTime endDate,
        ReadOnlySpan<ValueEntry> persistedSlice)
    {
        if (startDate > endDate)
        {
            return [];
        }

        _lock.EnterReadLock();
        try
        {
            if (_valueCount == 0)
            {
                return CopyPersistedSlice(persistedSlice);
            }

            var memMatches = CollectMemRangeMatches(startDate.Ticks, endDate.Ticks);
            if (memMatches == null)
            {
                return CopyPersistedSlice(persistedSlice);
            }

            var results = new List<(DateTime Date, decimal Value)>(persistedSlice.Length + memMatches.Count);
            for (var i = 0; i < persistedSlice.Length; i++)
            {
                ref readonly var entry = ref persistedSlice[i];
                if (!memMatches.ContainsKey(entry.DateTicks))
                {
                    results.Add((entry.Date, entry.Value));
                }
            }

            foreach (var entry in memMatches.Values)
            {
                results.Add(entry);
            }

            var array = results.ToArray();
            Array.Sort(array, static (a, b) => a.Date.Ticks.CompareTo(b.Date.Ticks));
            return array;
        }
        finally
        {
            _lock.ExitReadLock();
        }
    }

    // Internal compaction read helpers - caller (CompactionService) already holds _operationLock.
    internal bool HasChangesBelow(int persistedCount)
    {
        if (persistedCount <= 0)
        {
            return false;
        }

        if (_denseLength > 0 && _denseBaseIndex < persistedCount)
        {
            return true;
        }

#pragma warning disable S3267 // Avoid LINQ allocation in hot compaction path
        foreach (var idx in _sparse.Keys)
        {
            if (idx >= 0 && idx < persistedCount)
            {
                return true;
            }
        }
#pragma warning restore S3267

        return false;
    }

    internal bool TryGetSlotForCompaction(int observationIndex, out DateTime date, out decimal value, out bool isDeleted)
    {
        if (TryLookupSlot(observationIndex, out var slot))
        {
            if (slot.State == SlotPresent)
            {
                date = slot.Date;
                value = slot.Value;
                isDeleted = false;
                return true;
            }

            if (slot.State == SlotDeleted)
            {
                date = default;
                value = default;
                isDeleted = true;
                return false;
            }
        }

        date = default;
        value = default;
        isDeleted = false;
        return false;
    }

    internal bool TryGetRawRevisionsForCompaction(int observationIndex, out List<RevisionEntry>? entries)
    {
        if (_revisions.TryGetValue(observationIndex, out var bucket))
        {
            entries = bucket.Entries;
            return true;
        }

        entries = null;
        return false;
    }

    internal int CountDeletedBelow(int persistedCount)
    {
        if (_deletedCount == 0 || persistedCount <= 0)
        {
            return 0;
        }

        var count = 0;
        if (_denseDeletedCount > 0 && _denseBaseIndex < persistedCount)
        {
            var limit = Math.Min(_denseLength, persistedCount - _denseBaseIndex);
            for (var i = 0; i < limit; i++)
            {
                if (_denseSlots[i].State == SlotDeleted)
                {
                    count++;
                }
            }
        }

        foreach (var (idx, slot) in _sparse)
        {
            if (idx >= 0 && idx < persistedCount && slot.State == SlotDeleted)
            {
                count++;
            }
        }

        return count;
    }

    internal List<(int Index, DateTime Date, decimal Value)> CollectNewEntriesAtOrAbove(int persistedCount)
    {
        var list = new List<(int Index, DateTime Date, decimal Value)>();
        CollectDenseEntriesAtOrAbove(persistedCount, list);
        var hadSparse = CollectSparseEntriesAtOrAbove(persistedCount, list);
        var hadRevisionOnly = CollectRevisionOnlyEntriesAtOrAbove(persistedCount, list);

        if ((hadSparse || hadRevisionOnly) && list.Count > 1)
        {
            list.Sort(static (a, b) => a.Index.CompareTo(b.Index));
        }

        return list;
    }

    internal void CollectRevisionIndicesInRange(int persistedCount, List<int> indices)
    {
#pragma warning disable S3267 // Avoid LINQ allocation in hot compaction path
        foreach (var idx in _revisions.Keys)
        {
            if (idx >= 0 && idx < persistedCount)
            {
                indices.Add(idx);
            }
        }
#pragma warning restore S3267
    }

    private static (DateTime Date, decimal Value)[] CopyPersistedSlice(ReadOnlySpan<ValueEntry> persistedSlice)
    {
        if (persistedSlice.IsEmpty)
        {
            return [];
        }

        var copy = new (DateTime Date, decimal Value)[persistedSlice.Length];
        for (var i = 0; i < persistedSlice.Length; i++)
        {
            ref readonly var entry = ref persistedSlice[i];
            copy[i] = (entry.Date, entry.Value);
        }

        return copy;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private bool TryLookupSlot(int observationIndex, out ValueSlot slot)
    {
        var offset = (uint)(observationIndex - _denseBaseIndex);
        if (_denseLength > 0 && offset < (uint)_denseLength)
        {
            slot = _denseSlots[offset];
            return slot.State != SlotEmpty;
        }

        if (_sparse.Count > 0)
        {
            return _sparse.TryGetValue(observationIndex, out slot);
        }

        slot = default;
        return false;
    }

    private int[] CollectDeletedSnapshotIndices()
    {
        if (_deletedCount == 0)
        {
            return [];
        }

        var deleted = new int[_deletedCount];
        var delPos = 0;
        if (_denseDeletedCount > 0)
        {
            for (var i = 0; i < _denseLength; i++)
            {
                if (_denseSlots[i].State == SlotDeleted)
                {
                    deleted[delPos++] = _denseBaseIndex + i;
                }
            }
        }

        if (_sparse.Count > 0)
        {
            foreach (var (idx, slot) in _sparse)
            {
                if (slot.State == SlotDeleted)
                {
                    deleted[delPos++] = idx;
                }
            }

            Array.Sort(deleted, 0, delPos);
        }

        return deleted;
    }

    private void AppendDenseBatch(int startIndex, ReadOnlySpan<(DateTime Date, decimal Value)> observations)
    {
        if (_denseLength == 0)
        {
            _denseBaseIndex = startIndex;
            _denseDatesStrictlyIncreasing = true;
            _lastDenseDateTicks = long.MinValue;
        }

        var newLength = checked(_denseLength + observations.Length);
        EnsureDenseCapacity(newLength);

        var writePos = _denseLength;
        var strictlyIncreasing = _denseDatesStrictlyIncreasing;
        var lastTicks = _lastDenseDateTicks;

        for (var i = 0; i < observations.Length; i++)
        {
            var (date, value) = observations[i];
            var ticks = date.Ticks;
            if (strictlyIncreasing)
            {
                if (writePos > 0 && ticks <= lastTicks)
                {
                    strictlyIncreasing = false;
                }
                else
                {
                    lastTicks = ticks;
                }
            }

            _denseSlots[writePos++] = new ValueSlot { Date = date, Value = value, State = SlotPresent };
        }

        _denseLength = newLength;
        _denseDatesStrictlyIncreasing = strictlyIncreasing;
        _lastDenseDateTicks = lastTicks;

        Volatile.Write(ref _valueCount, _valueCount + observations.Length);
        Volatile.Write(ref _entryCount, _entryCount + observations.Length);
        Volatile.Write(ref _memoryUsage, _memoryUsage + ((long)observations.Length * ValueEntryMemoryBytes));

        if (!_boundsDirty)
        {
            if (startIndex < _minValueIndex)
            {
                _minValueIndex = startIndex;
            }

            var endIndex = startIndex + observations.Length - 1;
            if (endIndex > _maxValueIndex)
            {
                _maxValueIndex = endIndex;
            }
        }
    }

    private (DateTime Date, decimal Value)[] GetRangeDenseFast(long startTicks, long endTicks)
    {
        var startIdx = BinarySearchDenseLowerBound(startTicks);
        if (startIdx >= _denseLength)
        {
            return [];
        }

        var endIdx = BinarySearchDenseUpperBound(startIdx, endTicks);
        var count = endIdx - startIdx + 1;
        if (count <= 0)
        {
            return [];
        }

        var fastResult = new (DateTime Date, decimal Value)[count];
        for (var i = 0; i < count; i++)
        {
            ref readonly var slot = ref _denseSlots[startIdx + i];
            fastResult[i] = (slot.Date, slot.Value);
        }

        return fastResult;
    }

    private Dictionary<long, (DateTime Date, decimal Value)>? CollectMemRangeMatches(long startTicks, long endTicks)
    {
        if (_sparse.Count == 0 && _denseDeletedCount == 0 && _denseDatesStrictlyIncreasing && _denseLength > 0)
        {
            var lo = BinarySearchDenseLowerBound(startTicks);
            if (lo >= _denseLength)
            {
                return null;
            }

            var hi = BinarySearchDenseUpperBound(lo, endTicks);
            var count = hi - lo + 1;
            if (count <= 0)
            {
                return null;
            }

            var matches = new Dictionary<long, (DateTime Date, decimal Value)>(count);
            for (var i = lo; i <= hi; i++)
            {
                ref readonly var slot = ref _denseSlots[i];
                matches[slot.Date.Ticks] = (slot.Date, slot.Value);
            }

            return matches;
        }

        var generalMatches = new Dictionary<long, (DateTime Date, decimal Value)>();
        CollectSortedValuesInRangeIntoMap(startTicks, endTicks, generalMatches);
        return generalMatches.Count == 0 ? null : generalMatches;
    }

    private void AddValueCore(int observationIndex, DateTime date, decimal value)
    {
        if (_denseLength == 0 && _sparse.Count == 0)
        {
            InitializeFirstDenseSlot(observationIndex, date, value);
            return;
        }

        if (_denseLength > 0)
        {
            var offset = observationIndex - _denseBaseIndex;
            if ((uint)offset < (uint)_denseLength)
            {
                UpdateExistingDenseSlot(observationIndex, offset, date, value);
                return;
            }

            if (offset == _denseLength)
            {
                AppendNextDenseSlot(observationIndex, date, value);
                return;
            }
        }

        AddOrUpdateSparseSlot(observationIndex, date, value);
    }

    private void InitializeFirstDenseSlot(int observationIndex, DateTime date, decimal value)
    {
        _denseBaseIndex = observationIndex;
        EnsureDenseCapacity(1);
        _denseSlots[0] = new ValueSlot { Date = date, Value = value, State = SlotPresent };
        _denseLength = 1;
        _denseDatesStrictlyIncreasing = true;
        _lastDenseDateTicks = date.Ticks;

        Volatile.Write(ref _valueCount, 1);
        Volatile.Write(ref _entryCount, _entryCount + 1);
        Volatile.Write(ref _memoryUsage, _memoryUsage + ValueEntryMemoryBytes);
        _minValueIndex = observationIndex;
        _maxValueIndex = observationIndex;
        _boundsDirty = false;
    }

    private void UpdateExistingDenseSlot(int observationIndex, int offset, DateTime date, decimal value)
    {
        ref var existingSlot = ref _denseSlots[offset];
        var prevState = existingSlot.State;
        existingSlot = new ValueSlot { Date = date, Value = value, State = SlotPresent };
        _denseDatesStrictlyIncreasing = false;

        if (prevState == SlotDeleted)
        {
            _denseDeletedCount--;
            Volatile.Write(ref _deletedCount, _deletedCount - 1);
            RecordNewValueAccounting(observationIndex);
        }
        else if (prevState == SlotEmpty)
        {
            RecordNewValueAccounting(observationIndex);
        }
    }

    private void AppendNextDenseSlot(int observationIndex, DateTime date, decimal value)
    {
        EnsureDenseCapacity(_denseLength + 1);
        ValueSlot prevSparse = default;
        var hadSparse = _sparse.Count > 0 && _sparse.Remove(observationIndex, out prevSparse);

        _denseSlots[_denseLength] = new ValueSlot { Date = date, Value = value, State = SlotPresent };
        var ticks = date.Ticks;
        if (_denseDatesStrictlyIncreasing)
        {
            if (ticks <= _lastDenseDateTicks)
            {
                _denseDatesStrictlyIncreasing = false;
            }
            else
            {
                _lastDenseDateTicks = ticks;
            }
        }

        _denseLength++;

        if (!hadSparse || prevSparse.State == SlotEmpty)
        {
            RecordNewValueAccounting(observationIndex);
        }
        else if (prevSparse.State == SlotDeleted)
        {
            Volatile.Write(ref _deletedCount, _deletedCount - 1);
            RecordNewValueAccounting(observationIndex);
        }
    }

    private void AddOrUpdateSparseSlot(int observationIndex, DateTime date, decimal value)
    {
        ref var sparseSlot = ref CollectionsMarshal.GetValueRefOrAddDefault(_sparse, observationIndex, out var exists);
        if (!exists || sparseSlot.State == SlotEmpty)
        {
            sparseSlot = new ValueSlot { Date = date, Value = value, State = SlotPresent };
            RecordNewValueAccounting(observationIndex);
        }
        else if (sparseSlot.State == SlotDeleted)
        {
            sparseSlot = new ValueSlot { Date = date, Value = value, State = SlotPresent };
            Volatile.Write(ref _deletedCount, _deletedCount - 1);
            RecordNewValueAccounting(observationIndex);
        }
        else
        {
            sparseSlot.Date = date;
            sparseSlot.Value = value;
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private void RecordNewValueAccounting(int observationIndex)
    {
        Volatile.Write(ref _valueCount, _valueCount + 1);
        Volatile.Write(ref _entryCount, _entryCount + 1);
        Volatile.Write(ref _memoryUsage, _memoryUsage + ValueEntryMemoryBytes);
        OnValueAdded(observationIndex);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private void EnsureDenseCapacity(int required)
    {
        if (required <= _denseSlots.Length)
        {
            return;
        }

        var nextCapacity = _denseSlots.Length == 0 ? 16 : _denseSlots.Length * 2;
        if (nextCapacity < required)
        {
            nextCapacity = required;
        }

        Array.Resize(ref _denseSlots, nextCapacity);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private void OnValueAdded(int observationIndex)
    {
        if (!_boundsDirty)
        {
            if (observationIndex < _minValueIndex)
            {
                _minValueIndex = observationIndex;
            }

            if (observationIndex > _maxValueIndex)
            {
                _maxValueIndex = observationIndex;
            }
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private void OnValueRemoved(int observationIndex)
    {
        if (_valueCount == 0)
        {
            _minValueIndex = int.MaxValue;
            _maxValueIndex = int.MinValue;
            _boundsDirty = false;
        }
        else if (observationIndex == _minValueIndex || observationIndex == _maxValueIndex)
        {
            _boundsDirty = true;
        }
    }

    private int ComputeMinValueIndex()
    {
        var min = int.MaxValue;
        for (var i = 0; i < _denseLength; i++)
        {
            if (_denseSlots[i].State == SlotPresent)
            {
                min = _denseBaseIndex + i;
                break;
            }
        }

        foreach (var (idx, slot) in _sparse)
        {
            if (slot.State == SlotPresent && idx < min)
            {
                min = idx;
            }
        }

        return min;
    }

    private int ComputeMaxValueIndex()
    {
        var max = int.MinValue;
        for (var i = _denseLength - 1; i >= 0; i--)
        {
            if (_denseSlots[i].State == SlotPresent)
            {
                max = _denseBaseIndex + i;
                break;
            }
        }

        foreach (var (idx, slot) in _sparse)
        {
            if (slot.State == SlotPresent && idx > max)
            {
                max = idx;
            }
        }

        return max;
    }

    private int BinarySearchDenseLowerBound(long targetTicks)
    {
        var lo = 0;
        var hi = _denseLength;
        while (lo < hi)
        {
            var mid = lo + ((hi - lo) >> 1);
            if (_denseSlots[mid].Date.Ticks < targetTicks)
            {
                lo = mid + 1;
            }
            else
            {
                hi = mid;
            }
        }

        return lo;
    }

    private int BinarySearchDenseUpperBound(int startIdx, long endTicks)
    {
        if (_denseSlots[startIdx].Date.Ticks > endTicks)
        {
            return startIdx - 1;
        }

        if (_denseSlots[_denseLength - 1].Date.Ticks <= endTicks)
        {
            return _denseLength - 1;
        }

        var lo = startIdx;
        var step = 1;
        while (lo + step < _denseLength && _denseSlots[lo + step].Date.Ticks <= endTicks)
        {
            lo += step;
            step <<= 1;
        }

        var hi = Math.Min(_denseLength, lo + step);
        while (lo < hi)
        {
            var mid = lo + ((hi - lo) >> 1);
            if (_denseSlots[mid].Date.Ticks <= endTicks)
            {
                lo = mid + 1;
            }
            else
            {
                hi = mid;
            }
        }

        return lo - 1;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private bool TryMarkSlotDeleted(ref ValueSlot slot, int observationIndex, bool alreadyExists)
    {
        if (alreadyExists && slot.State == SlotDeleted)
        {
            return false;
        }

        if (alreadyExists && slot.State == SlotPresent)
        {
            Volatile.Write(ref _valueCount, _valueCount - 1);
            Volatile.Write(ref _entryCount, _entryCount - 1);
            Volatile.Write(ref _memoryUsage, _memoryUsage - ValueEntryMemoryBytes);
            OnValueRemoved(observationIndex);
        }

        slot = new ValueSlot { State = SlotDeleted };
        Volatile.Write(ref _deletedCount, _deletedCount + 1);
        return true;
    }

    private void CollectDenseEntriesAtOrAbove(int persistedCount, List<(int Index, DateTime Date, decimal Value)> list)
    {
        if (_denseLength <= 0 || _denseBaseIndex + _denseLength <= persistedCount)
        {
            return;
        }

        var startOffset = Math.Max(0, persistedCount - _denseBaseIndex);
        for (var i = startOffset; i < _denseLength; i++)
        {
            ref readonly var slot = ref _denseSlots[i];
            if (slot.State == SlotPresent)
            {
                list.Add((_denseBaseIndex + i, slot.Date, slot.Value));
            }
        }
    }

    private bool CollectSparseEntriesAtOrAbove(int persistedCount, List<(int Index, DateTime Date, decimal Value)> list)
    {
        var added = false;
        foreach (var (idx, slot) in _sparse)
        {
            if (idx >= persistedCount && slot.State == SlotPresent)
            {
                list.Add((idx, slot.Date, slot.Value));
                added = true;
            }
        }

        return added;
    }

    private bool CollectRevisionOnlyEntriesAtOrAbove(int persistedCount, List<(int Index, DateTime Date, decimal Value)> list)
    {
        // Preserve legacy support for revision-only indices >= persistedCount that have no Value entry.
        if (_revisions.Count == 0)
        {
            return false;
        }

        var added = false;
        foreach (var (idx, bucket) in _revisions)
        {
            if (idx < persistedCount || (TryLookupSlot(idx, out var slot) && slot.State != SlotEmpty))
            {
                continue;
            }

            var sorted = bucket.ToSortedDescendingArray();
            var revisionDate = sorted.Length > 0
                ? new DateTime(sorted[0].ReleaseDateTicks, DateTimeKind.Utc)
                : DateTime.UtcNow;
            var revisionValue = sorted.Length > 0 ? sorted[0].Value : 0m;
            list.Add((idx, revisionDate, revisionValue));
            added = true;
        }

        return added;
    }

    private void CollectSortedValuesInRangeIntoMap(
        long startTicks,
        long endTicks,
        Dictionary<long, (DateTime Date, decimal Value)> byDate)
    {
        if (_sparse.Count == 0)
        {
            CollectDenseValuesInRangeIntoMap(startTicks, endTicks, byDate);
            return;
        }

        // Preserve ascending observation-index override order when sparse entries exist.
        var sparseMatches = CollectSortedSparseMatchesInRange(startTicks, endTicks);
        var sp = 0;
        for (var i = 0; i < _denseLength; i++)
        {
            var denseIdx = _denseBaseIndex + i;
            while (sp < sparseMatches.Count && sparseMatches[sp].Index < denseIdx)
            {
                var item = sparseMatches[sp++];
                byDate[item.Date.Ticks] = (item.Date, item.Value);
            }

            ref readonly var slot = ref _denseSlots[i];
            var ticks = slot.Date.Ticks;
            if (slot.State == SlotPresent && ticks >= startTicks && ticks <= endTicks)
            {
                byDate[ticks] = (slot.Date, slot.Value);
            }
        }

        while (sp < sparseMatches.Count)
        {
            var item = sparseMatches[sp++];
            byDate[item.Date.Ticks] = (item.Date, item.Value);
        }
    }

    private List<(int Index, DateTime Date, decimal Value)> CollectSortedSparseMatchesInRange(long startTicks, long endTicks)
    {
        var sparseMatches = new List<(int Index, DateTime Date, decimal Value)>();
        foreach (var (idx, slot) in _sparse)
        {
            if (slot.State != SlotPresent)
            {
                continue;
            }

            var ticks = slot.Date.Ticks;
            if (ticks >= startTicks && ticks <= endTicks)
            {
                sparseMatches.Add((idx, slot.Date, slot.Value));
            }
        }

        sparseMatches.Sort(static (a, b) => a.Index.CompareTo(b.Index));
        return sparseMatches;
    }

    private void CollectDenseValuesInRangeIntoMap(
        long startTicks,
        long endTicks,
        Dictionary<long, (DateTime Date, decimal Value)> byDate)
    {
        for (var i = 0; i < _denseLength; i++)
        {
            ref readonly var slot = ref _denseSlots[i];
            if (slot.State == SlotPresent)
            {
                var ticks = slot.Date.Ticks;
                if (ticks >= startTicks && ticks <= endTicks)
                {
                    byDate[ticks] = (slot.Date, slot.Value);
                }
            }
        }
    }

    [StructLayout(LayoutKind.Auto)]
    private struct ValueSlot
    {
        public DateTime Date;
        public decimal Value;
        public byte State;
    }

    private sealed class RevisionBucket
    {
        public List<RevisionEntry> Entries { get; } = [];

        public bool IsNonIncreasing { get; private set; } = true;

        public bool IsStrictlyIncreasing { get; private set; } = true;

        public void Add(in RevisionEntry revision)
        {
            if (Entries.Count > 0)
            {
                var previousTicks = Entries[^1].RevisionDateTicks;
                if (revision.RevisionDateTicks > previousTicks)
                {
                    IsNonIncreasing = false;
                }

                if (revision.RevisionDateTicks <= previousTicks)
                {
                    IsStrictlyIncreasing = false;
                }
            }

            Entries.Add(revision);
        }

        public RevisionEntry[] ToSortedDescendingArray()
        {
            var count = Entries.Count;
            if (count == 0)
            {
                return [];
            }

            if (count == 1)
            {
                return [Entries[0]];
            }

            if (IsNonIncreasing)
            {
                return Entries.ToArray();
            }

            var span = CollectionsMarshal.AsSpan(Entries);
            if (IsStrictlyIncreasing)
            {
                var reversed = new RevisionEntry[count];
                for (var i = 0; i < count; i++)
                {
                    reversed[i] = span[count - 1 - i];
                }

                return reversed;
            }

            return Entries.OrderByDescending(r => r.RevisionDateTicks).ToArray();
        }
    }
}
