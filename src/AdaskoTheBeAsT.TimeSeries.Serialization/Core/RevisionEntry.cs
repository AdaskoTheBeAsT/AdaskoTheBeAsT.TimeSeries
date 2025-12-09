using System;
using System.Runtime.InteropServices;

namespace AdaskoTheBeAsT.TimeSeries.Serialization;

/// <summary>
/// Revision entry for observation values with full audit trail.
/// Size: 43 bytes (ReleaseDate(8) + RevisionDate(8) + HasEmbargoDate(1) + EmbargoDate(8) + Flags(2) + Value(16)).
/// </summary>
[StructLayout(LayoutKind.Explicit, Size = AtbtConstants.RevisionEntrySize, Pack = 1)]
public readonly struct RevisionEntry : IEquatable<RevisionEntry>
{
    /// <summary>
    /// When data was officially released by provider (UTC ticks).
    /// </summary>
    [FieldOffset(0)]
    public readonly long ReleaseDateTicks;

    /// <summary>
    /// When this revision record was created (UTC ticks).
    /// </summary>
    [FieldOffset(8)]
    public readonly long RevisionDateTicks;

    /// <summary>
    /// Whether EmbargoDate has a value.
    /// </summary>
    [FieldOffset(16)]
    public readonly byte HasEmbargoDate;

    /// <summary>
    /// Date until which data cannot be published (if HasEmbargoDate=1).
    /// </summary>
    [FieldOffset(17)]
    public readonly long EmbargoDateTicks;

    /// <summary>
    /// Revision flags (deleted, embargoed, etc.).
    /// </summary>
    [FieldOffset(25)]
    public readonly RevisionKinds Flags;

    /// <summary>
    /// The observation value.
    /// </summary>
    [FieldOffset(27)]
    public readonly decimal Value;

    /// <summary>
    /// Initializes a new instance of the <see cref="RevisionEntry"/> struct.
    /// </summary>
    public RevisionEntry(
        DateTime releaseDate,
        DateTime revisionDate,
        DateTime? embargoDate,
        RevisionKinds flags,
        decimal value)
    {
        ReleaseDateTicks = releaseDate.Ticks;
        RevisionDateTicks = revisionDate.Ticks;
        HasEmbargoDate = (byte)(embargoDate.HasValue ? 1 : 0);
        EmbargoDateTicks = embargoDate?.Ticks ?? 0;
        Flags = flags;
        Value = value;
    }

    /// <summary>
    /// Gets the release date.
    /// </summary>
    public DateTime ReleaseDate => new(ReleaseDateTicks, DateTimeKind.Utc);

    /// <summary>
    /// Gets the revision date.
    /// </summary>
    public DateTime RevisionDate => new(RevisionDateTicks, DateTimeKind.Utc);

    /// <summary>
    /// Gets the embargo date if set.
    /// </summary>
    public DateTime? EmbargoDate => HasEmbargoDate == 1
        ? new DateTime(EmbargoDateTicks, DateTimeKind.Utc)
        : null;

    /// <summary>
    /// Gets whether this revision has been logically deleted.
    /// </summary>
    public bool IsDeleted => Flags.HasFlag(RevisionKinds.ReleaseDeleted);

    /// <summary>
    /// Gets whether this revision is currently embargoed.
    /// </summary>
    public bool IsEmbargoed => Flags.HasFlag(RevisionKinds.EmbargoDateSet)
                               && EmbargoDate.HasValue
                               && EmbargoDate.Value > DateTime.UtcNow;

    /// <summary>
    /// Equality operator.
    /// </summary>
    public static bool operator ==(RevisionEntry left, RevisionEntry right) =>
        left.Equals(right);

    /// <summary>
    /// Inequality operator.
    /// </summary>
    public static bool operator !=(RevisionEntry left, RevisionEntry right) =>
        !left.Equals(right);

    /// <summary>
    /// Compares two revision entries ignoring the revision date.
    /// Used for deduplication - if all fields except RevisionDate are the same,
    /// the revision is considered a duplicate and should not be stored.
    /// </summary>
    /// <param name="other">The other revision entry to compare.</param>
    /// <returns>True if the entries are equal ignoring revision date.</returns>
    public bool EqualsIgnoringRevisionDate(RevisionEntry other) =>
        ReleaseDateTicks == other.ReleaseDateTicks
        && HasEmbargoDate == other.HasEmbargoDate
        && EmbargoDateTicks == other.EmbargoDateTicks
        && Flags == other.Flags
        && Value == other.Value;

    /// <inheritdoc />
    public bool Equals(RevisionEntry other) =>
        ReleaseDateTicks == other.ReleaseDateTicks
        && RevisionDateTicks == other.RevisionDateTicks
        && HasEmbargoDate == other.HasEmbargoDate
        && EmbargoDateTicks == other.EmbargoDateTicks
        && Flags == other.Flags
        && Value == other.Value;

    /// <inheritdoc />
    public override bool Equals(object? obj) =>
        obj is RevisionEntry other && Equals(other);

    /// <inheritdoc />
    public override int GetHashCode() =>
        HashCode.Combine(ReleaseDateTicks, RevisionDateTicks, HasEmbargoDate, EmbargoDateTicks, Flags, Value);

    /// <inheritdoc />
    public override string ToString() =>
        $"RevisionEntry {{ ReleaseDate = {ReleaseDate:O}, Value = {Value}, Flags = {Flags} }}";
}
