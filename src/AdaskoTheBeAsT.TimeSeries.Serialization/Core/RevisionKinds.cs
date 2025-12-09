using System;

namespace AdaskoTheBeAsT.TimeSeries.Serialization;

/// <summary>
/// Flags for revision entries.
/// </summary>
[Flags]
public enum RevisionKinds : ushort
{
    /// <summary>
    /// No special flags.
    /// </summary>
    None = 0,

    /// <summary>
    /// Revision has been logically deleted.
    /// </summary>
    ReleaseDeleted = 1 << 0,

    /// <summary>
    /// EmbargoDate field contains valid data.
    /// </summary>
    EmbargoDateSet = 1 << 1,
}
