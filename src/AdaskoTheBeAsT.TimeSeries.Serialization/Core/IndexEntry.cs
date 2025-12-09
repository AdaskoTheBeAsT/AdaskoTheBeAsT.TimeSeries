using System;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace AdaskoTheBeAsT.TimeSeries.Serialization;

/// <summary>
/// Fixed 12-byte index entry structure for fast date lookups.
/// </summary>
[StructLayout(LayoutKind.Explicit, Size = 12, Pack = 1)]
public readonly struct IndexEntry : IEquatable<IndexEntry>, IComparable<IndexEntry>
{
    /// <summary>
    /// Date/time ticks (UTC).
    /// </summary>
    [FieldOffset(0)]
    public readonly long DateTicks;

    /// <summary>
    /// Byte offset to the corresponding value entry.
    /// </summary>
    [FieldOffset(8)]
    public readonly int ValueOffset;

    /// <summary>
    /// Initializes a new instance of the <see cref="IndexEntry"/> struct.
    /// </summary>
    /// <param name="date">The observation date.</param>
    /// <param name="valueOffset">Byte offset to value entry.</param>
    public IndexEntry(DateTime date, int valueOffset)
    {
        DateTicks = date.Ticks;
        ValueOffset = valueOffset;
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="IndexEntry"/> struct.
    /// </summary>
    /// <param name="dateTicks">The observation date ticks.</param>
    /// <param name="valueOffset">Byte offset to value entry.</param>
    public IndexEntry(long dateTicks, int valueOffset)
    {
        DateTicks = dateTicks;
        ValueOffset = valueOffset;
    }

    /// <summary>
    /// Gets the date/time.
    /// </summary>
    public DateTime Date
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get => new(DateTicks, DateTimeKind.Utc);
    }

    /// <summary>
    /// Equality operator.
    /// </summary>
    public static bool operator ==(IndexEntry left, IndexEntry right) =>
        left.Equals(right);

    /// <summary>
    /// Inequality operator.
    /// </summary>
    public static bool operator !=(IndexEntry left, IndexEntry right) =>
        !left.Equals(right);

    /// <summary>
    /// Less than operator.
    /// </summary>
    public static bool operator <(IndexEntry left, IndexEntry right) =>
        left.CompareTo(right) < 0;

    /// <summary>
    /// Greater than operator.
    /// </summary>
    public static bool operator >(IndexEntry left, IndexEntry right) =>
        left.CompareTo(right) > 0;

    /// <summary>
    /// Less than or equal operator.
    /// </summary>
    public static bool operator <=(IndexEntry left, IndexEntry right) =>
        left.CompareTo(right) <= 0;

    /// <summary>
    /// Greater than or equal operator.
    /// </summary>
    public static bool operator >=(IndexEntry left, IndexEntry right) =>
        left.CompareTo(right) >= 0;

    /// <inheritdoc />
    public bool Equals(IndexEntry other) =>
        DateTicks == other.DateTicks && ValueOffset == other.ValueOffset;

    /// <inheritdoc />
    public override bool Equals(object? obj) =>
        obj is IndexEntry other && Equals(other);

    /// <inheritdoc />
    public override int GetHashCode() =>
        HashCode.Combine(DateTicks, ValueOffset);

    /// <inheritdoc />
    public int CompareTo(IndexEntry other) =>
        DateTicks.CompareTo(other.DateTicks);

    /// <inheritdoc />
    public override string ToString() =>
        $"IndexEntry {{ Date = {Date:O}, Offset = {ValueOffset} }}";
}
