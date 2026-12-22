using System;
using System.Collections.Generic;

namespace AdaskoTheBeAsT.TimeSeries.Serialization;

/// <summary>
/// Immutable snapshot of MemTable state for compaction.
/// </summary>
public sealed class MemTableSnapshot(
    IReadOnlyDictionary<int, (DateTime Date, decimal Value)> values,
    IReadOnlyDictionary<int, IReadOnlyList<RevisionEntry>> revisions,
    IReadOnlyList<int> deletedIndices,
    long maxSequenceNumber)
{
    /// <summary>
    /// Gets the values dictionary with dates.
    /// </summary>
    public IReadOnlyDictionary<int, (DateTime Date, decimal Value)> Values { get; } = values;

    /// <summary>
    /// Gets the revisions dictionary.
    /// </summary>
    public IReadOnlyDictionary<int, IReadOnlyList<RevisionEntry>> Revisions { get; } = revisions;

    /// <summary>
    /// Gets the deleted indices.
    /// </summary>
    public IReadOnlyList<int> DeletedIndices { get; } = deletedIndices;

    /// <summary>
    /// Gets the maximum sequence number in this snapshot.
    /// </summary>
    public long MaxSequenceNumber { get; } = maxSequenceNumber;
}
