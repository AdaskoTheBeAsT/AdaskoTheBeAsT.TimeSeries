using System;
using System.Collections.Generic;

namespace AdaskoTheBeAsT.TimeSeries.Serialization;

/// <summary>
/// Immutable snapshot of MemTable state for compaction.
/// </summary>
public sealed class MemTableSnapshot
{
    /// <summary>
    /// Initializes a new instance of the <see cref="MemTableSnapshot"/> class.
    /// </summary>
    public MemTableSnapshot(
        IReadOnlyDictionary<int, (DateTime Date, decimal Value)> values,
        IReadOnlyDictionary<int, IReadOnlyList<RevisionEntry>> revisions,
        IReadOnlyList<int> deletedIndices,
        long maxSequenceNumber)
    {
        Values = values;
        Revisions = revisions;
        DeletedIndices = deletedIndices;
        MaxSequenceNumber = maxSequenceNumber;
    }

    /// <summary>
    /// Gets the values dictionary with dates.
    /// </summary>
    public IReadOnlyDictionary<int, (DateTime Date, decimal Value)> Values { get; }

    /// <summary>
    /// Gets the revisions dictionary.
    /// </summary>
    public IReadOnlyDictionary<int, IReadOnlyList<RevisionEntry>> Revisions { get; }

    /// <summary>
    /// Gets the deleted indices.
    /// </summary>
    public IReadOnlyList<int> DeletedIndices { get; }

    /// <summary>
    /// Gets the maximum sequence number in this snapshot.
    /// </summary>
    public long MaxSequenceNumber { get; }
}
