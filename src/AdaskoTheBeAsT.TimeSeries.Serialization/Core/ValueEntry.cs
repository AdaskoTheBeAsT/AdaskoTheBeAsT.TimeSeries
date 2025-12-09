using System;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace AdaskoTheBeAsT.TimeSeries.Serialization;

/// <summary>
/// Fixed 24-byte value entry structure (without revisions).
/// </summary>
[StructLayout(LayoutKind.Explicit, Size = 24, Pack = 1)]
public readonly struct ValueEntry : IEquatable<ValueEntry>, IComparable<ValueEntry>
{
    /// <summary>
    /// Date/time ticks (UTC).
    /// </summary>
    [FieldOffset(0)]
    public readonly long DateTicks;

    /// <summary>
    /// Observation value.
    /// </summary>
    [FieldOffset(8)]
    public readonly decimal Value;

    /// <summary>
    /// Initializes a new instance of the <see cref="ValueEntry"/> struct.
    /// </summary>
    /// <param name="date">The observation date.</param>
    /// <param name="value">The observation value.</param>
    public ValueEntry(DateTime date, decimal value)
    {
        DateTicks = date.Ticks;
        Value = value;
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="ValueEntry"/> struct.
    /// </summary>
    /// <param name="dateTicks">The observation date ticks.</param>
    /// <param name="value">The observation value.</param>
    public ValueEntry(long dateTicks, decimal value)
    {
        DateTicks = dateTicks;
        Value = value;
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
    public static bool operator ==(ValueEntry left, ValueEntry right) =>
        left.Equals(right);

    /// <summary>
    /// Inequality operator.
    /// </summary>
    public static bool operator !=(ValueEntry left, ValueEntry right) =>
        !left.Equals(right);

    /// <summary>
    /// Less than operator.
    /// </summary>
    public static bool operator <(ValueEntry left, ValueEntry right) =>
        left.CompareTo(right) < 0;

    /// <summary>
    /// Greater than operator.
    /// </summary>
    public static bool operator >(ValueEntry left, ValueEntry right) =>
        left.CompareTo(right) > 0;

    /// <summary>
    /// Less than or equal operator.
    /// </summary>
    public static bool operator <=(ValueEntry left, ValueEntry right) =>
        left.CompareTo(right) <= 0;

    /// <summary>
    /// Greater than or equal operator.
    /// </summary>
    public static bool operator >=(ValueEntry left, ValueEntry right) =>
        left.CompareTo(right) >= 0;

    /// <inheritdoc />
    public bool Equals(ValueEntry other) =>
        DateTicks == other.DateTicks && Value == other.Value;

    /// <inheritdoc />
    public override bool Equals(object? obj) =>
        obj is ValueEntry other && Equals(other);

    /// <inheritdoc />
    public override int GetHashCode() =>
        HashCode.Combine(DateTicks, Value);

    /// <inheritdoc />
    public int CompareTo(ValueEntry other) =>
        DateTicks.CompareTo(other.DateTicks);

    /// <inheritdoc />
    public override string ToString() =>
        $"ValueEntry {{ Date = {Date:O}, Value = {Value} }}";
}
