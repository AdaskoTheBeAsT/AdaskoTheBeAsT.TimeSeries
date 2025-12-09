namespace AdaskoTheBeAsT.TimeSeries.Serialization;

/// <summary>
/// Type of WAL entry operation.
/// </summary>
public enum WalEntryType : byte
{
    /// <summary>
    /// Add or update a value.
    /// </summary>
    AddValue = 0x01,

    /// <summary>
    /// Add a revision to an observation.
    /// </summary>
    AddRevision = 0x02,

    /// <summary>
    /// Logically delete an observation.
    /// </summary>
    DeleteValue = 0x03,

    /// <summary>
    /// Checkpoint marker - indicates safe truncation point.
    /// </summary>
    Checkpoint = 0x04,
}
