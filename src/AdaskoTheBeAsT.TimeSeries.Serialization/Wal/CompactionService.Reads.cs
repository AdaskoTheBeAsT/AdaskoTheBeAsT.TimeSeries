using System;
using System.Collections.Generic;
using System.Linq;

namespace AdaskoTheBeAsT.TimeSeries.Serialization;

public sealed partial class CompactionService
{
    private bool TryGetLatestValueCore(int observationIndex, out decimal value)
    {
        if (_activeMemTable.TryGetValueOrDeleted(observationIndex, out value, out var isDeleted))
        {
            return true;
        }

        if (isDeleted)
        {
            return false;
        }

        var reader = _persistedReader;
        if (reader == null || observationIndex < 0 || observationIndex >= reader.ObservationCount)
        {
            value = default;
            return false;
        }

        value = reader.GetAt(observationIndex).Value;
        return true;
    }

    private bool TryGetLatestValueWithDateCore(int observationIndex, out DateTime date, out decimal value)
    {
        if (_activeMemTable.TryGetValueWithDateOrDeleted(observationIndex, out date, out value, out var isDeleted))
        {
            return true;
        }

        var reader = _persistedReader;
        if (isDeleted || reader == null
            || observationIndex < 0 || observationIndex >= reader.ObservationCount)
        {
            date = default;
            value = default;
            return false;
        }

        (date, value) = reader.GetAt(observationIndex);
        return true;
    }

    private IReadOnlyList<RevisionEntry> GetRevisionsCore(int observationIndex)
    {
        if (_activeMemTable.IsDeleted(observationIndex))
        {
            return [];
        }

        var revisions = _activeMemTable.GetRevisions(observationIndex);
        var reader = _persistedReader;
        if (reader == null || observationIndex < 0 || observationIndex >= reader.ObservationCount)
        {
            return revisions;
        }

        var persisted = reader.GetRevisions(reader.GetAt(observationIndex).Date);
        if (persisted.Length == 0)
        {
            return revisions;
        }

        if (revisions.Count == 0)
        {
            return persisted;
        }

        return revisions.Concat(persisted).OrderByDescending(r => r.RevisionDateTicks).ToArray();
    }
}
