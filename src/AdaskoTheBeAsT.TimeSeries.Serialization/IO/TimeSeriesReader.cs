using System;
using System.Buffers;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace AdaskoTheBeAsT.TimeSeries.Serialization;

/// <summary>
/// High-performance reader with zero-allocation query methods.
/// </summary>
public sealed class TimeSeriesReader : IDisposable
{
#pragma warning disable IDISP008 // Don't assign member with injected and created disposables
    private readonly AtbtDataView _view;
#pragma warning restore IDISP008 // Don't assign member with injected and created disposables
    private readonly bool _ownsView;
    private bool _disposed;

    /// <summary>
    /// Initializes a new instance of the <see cref="TimeSeriesReader"/> class.
    /// </summary>
    /// <param name="byteSource">Underlying byte source.</param>
    /// <param name="ownsSource">Whether to dispose the byte source when done.</param>
    public TimeSeriesReader(IAtbtByteSource byteSource, bool ownsSource = false)
    {
        _view = new AtbtDataView(byteSource, ownsSource);
        _ownsView = true;
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="TimeSeriesReader"/> class.
    /// </summary>
    /// <param name="view">An existing data view.</param>
    /// <param name="ownsView">If true, the reader will dispose the view when disposed.</param>
    public TimeSeriesReader(AtbtDataView view, bool ownsView = false)
    {
        _view = view ?? throw new ArgumentNullException(nameof(view));
        _ownsView = ownsView;
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="TimeSeriesReader"/> class for in-memory payloads.
    /// </summary>
    /// <param name="memory">ATBT payload buffer.</param>
    public TimeSeriesReader(ReadOnlyMemory<byte> memory)
        : this(new PinnedMemoryByteSource(memory), ownsSource: true)
    {
    }

    /// <summary>
    /// Gets the total number of observations.
    /// </summary>
    public long ObservationCount => _view.ObservationCount;

    /// <summary>
    /// Gets the underlying view.
    /// </summary>
    public AtbtDataView View => _view;

    /// <summary>
    /// Gets whether the file has revisions.
    /// </summary>
    public bool HasRevisions => _view.HasRevisions;

    /// <summary>
    /// Gets the number of revision groups in the file.
    /// </summary>
    public int RevisionGroupCount => _view.RevisionGroupCount;

    /// <summary>
    /// Gets the last N observations - O(1).
    /// </summary>
    /// <param name="count">Number of observations to retrieve.</param>
    /// <param name="destination">Destination span.</param>
    /// <returns>Number of observations written.</returns>
    [SkipLocalsInit]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public int GetLast(int count, Span<ValueEntry> destination)
    {
        var totalCount = (int)_view.ObservationCount;
        if (count > totalCount)
        {
            count = totalCount;
        }

        if (count > destination.Length)
        {
            count = destination.Length;
        }

        if (count <= 0)
        {
            return 0;
        }

        var startIndex = totalCount - count;
        var values = _view.GetValuesSpan();
        values.Slice(startIndex, count).CopyTo(destination);
        return count;
    }

    /// <summary>
    /// Gets the last N observations with pooled array.
    /// </summary>
    /// <param name="count">Number of observations to retrieve.</param>
    /// <returns>Array of value entries (caller should not retain reference).</returns>
    public ValueEntry[] GetLastPooled(int count)
    {
        var totalCount = (int)_view.ObservationCount;
        if (count > totalCount)
        {
            count = totalCount;
        }

        if (count <= 0)
        {
            return [];
        }

        // Directly copy to result array - no need for intermediate pooled buffer
        var result = new ValueEntry[count];
        GetLast(count, result.AsSpan());
        return result;
    }

    /// <summary>
    /// Enumerates last N values without allocation (callback pattern).
    /// </summary>
    /// <param name="count">Number of observations.</param>
    /// <param name="callback">Callback for each observation.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void ForEachLast(int count, Action<DateTime, decimal> callback)
    {
        ArgumentNullException.ThrowIfNull(callback);

        var totalCount = (int)_view.ObservationCount;
        if (count > totalCount)
        {
            count = totalCount;
        }

        var startIndex = totalCount - count;
        for (var i = startIndex; i < totalCount; i++)
        {
            ref readonly var entry = ref _view.GetValueAt(i);
            callback(entry.Date, entry.Value);
        }
    }

    /// <summary>
    /// Gets the latest single observation - O(1).
    /// </summary>
    /// <returns>Latest observation or null if empty.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public (DateTime Date, decimal Value)? GetLatest()
    {
        var count = (int)_view.ObservationCount;
        if (count == 0)
        {
            return null;
        }

        ref readonly var entry = ref _view.GetValueAt(count - 1);
        return (entry.Date, entry.Value);
    }

    /// <summary>
    /// Gets the first observation - O(1).
    /// </summary>
    /// <returns>First observation or null if empty.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public (DateTime Date, decimal Value)? GetFirst()
    {
        var count = (int)_view.ObservationCount;
        if (count == 0)
        {
            return null;
        }

        ref readonly var entry = ref _view.GetValueAt(0);
        return (entry.Date, entry.Value);
    }

    /// <summary>
    /// Gets observation at specific index - O(1).
    /// </summary>
    /// <param name="index">Zero-based index.</param>
    /// <returns>Observation at index.</returns>
    /// <exception cref="ArgumentOutOfRangeException">Index out of range.</exception>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public (DateTime Date, decimal Value) GetAt(int index)
    {
        var count = (int)_view.ObservationCount;
        if (index < 0 || index >= count)
        {
            throw new ArgumentOutOfRangeException(nameof(index), index, $"Index must be between 0 and {count - 1}.");
        }

        ref readonly var entry = ref _view.GetValueAt(index);
        return (entry.Date, entry.Value);
    }

    /// <summary>
    /// Binary search for date range - O(log n).
    /// </summary>
    /// <param name="startDate">Start date (inclusive).</param>
    /// <param name="endDate">End date (inclusive).</param>
    /// <param name="destination">Destination span.</param>
    /// <param name="written">Number of entries written.</param>
    [SkipLocalsInit]
    public void GetRange(
        DateTime startDate,
        DateTime endDate,
        Span<ValueEntry> destination,
        out int written)
    {
        var index = _view.GetIndexSpan();
        var startTicks = startDate.Ticks;
        var endTicks = endDate.Ticks;

        var startIdx = BinarySearchLowerBound(index, startTicks);
        var endIdx = BinarySearchUpperBound(index, endTicks);

        written = Math.Min(endIdx - startIdx + 1, destination.Length);
        if (written <= 0)
        {
            written = 0;
            return;
        }

        var values = _view.GetValuesSpan();
        values.Slice(startIdx, written).CopyTo(destination);
    }

    /// <summary>
    /// Gets all observations in date range.
    /// </summary>
    /// <param name="startDate">Start date (inclusive).</param>
    /// <param name="endDate">End date (inclusive).</param>
    /// <returns>Array of value entries.</returns>
    [SkipLocalsInit]
    public ValueEntry[] GetRange(DateTime startDate, DateTime endDate)
    {
        var index = _view.GetIndexSpan();
        var startTicks = startDate.Ticks;
        var endTicks = endDate.Ticks;

        var startIdx = BinarySearchLowerBound(index, startTicks);
        var endIdx = BinarySearchUpperBound(index, endTicks);

        var count = endIdx - startIdx + 1;
        if (count <= 0)
        {
            return [];
        }

        var result = new ValueEntry[count];
        var values = _view.GetValuesSpan();
        values.Slice(startIdx, count).CopyTo(result);
        return result;
    }

    /// <summary>
    /// Finds the index of observation at or after specified date - O(log n).
    /// </summary>
    /// <param name="date">Target date.</param>
    /// <returns>Index or -1 if not found.</returns>
    public int FindIndex(DateTime date)
    {
        var index = _view.GetIndexSpan();
        var idx = BinarySearchLowerBound(index, date.Ticks);
        return idx < index.Length ? idx : -1;
    }

    /// <summary>
    /// Gets a zero-allocation enumerator over all values.
    /// </summary>
    /// <returns>A ref struct enumerator.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public ValueEnumerator EnumerateValues() => new(_view.GetValuesSpan());

    /// <summary>
    /// Gets a zero-allocation enumerator over a range of values.
    /// </summary>
    /// <param name="startIndex">Start index (inclusive).</param>
    /// <param name="count">Number of entries to enumerate.</param>
    /// <returns>A ref struct enumerator.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public ValueEnumerator EnumerateValues(int startIndex, int count)
    {
        var values = _view.GetValuesSpan();
        return new(values.Slice(startIndex, count));
    }

    /// <summary>
    /// Gets a zero-allocation enumerator over the last N values.
    /// </summary>
    /// <param name="count">Number of values to enumerate.</param>
    /// <returns>A ref struct enumerator.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public ValueEnumerator EnumerateLastValues(int count)
    {
        var values = _view.GetValuesSpan();
        var totalCount = values.Length;
        if (count > totalCount)
        {
            count = totalCount;
        }

        var startIndex = totalCount - count;
        return new(values.Slice(startIndex, count));
    }

    /// <summary>
    /// Gets all revisions for a specific observation date.
    /// </summary>
    /// <param name="observationDate">The observation date.</param>
    /// <returns>Array of revision entries, or empty if none found.</returns>
    public RevisionEntry[] GetRevisions(DateTime observationDate) => _view.GetRevisions(observationDate);

    /// <summary>
    /// Gets all revision groups with their dates.
    /// </summary>
    /// <returns>Dictionary mapping observation dates to their revisions.</returns>
#pragma warning disable MA0016 // Prefer using collection abstraction instead of implementation
    public Dictionary<DateTime, RevisionEntry[]> GetAllRevisions() => _view.GetAllRevisions();
#pragma warning restore MA0016 // Prefer using collection abstraction instead of implementation

    /// <inheritdoc />
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;

        if (_ownsView)
        {
            _view?.Dispose();
        }
    }

    [SkipLocalsInit]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int BinarySearchLowerBound(ReadOnlySpan<IndexEntry> span, long ticks)
    {
        nint lo = 0, hi = span.Length;
        while (lo < hi)
        {
            var mid = lo + ((hi - lo) >> 1);
            if (span[(int)mid].DateTicks < ticks)
            {
                lo = mid + 1;
            }
            else
            {
                hi = mid;
            }
        }

        return (int)lo;
    }

    [SkipLocalsInit]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int BinarySearchUpperBound(ReadOnlySpan<IndexEntry> span, long ticks)
    {
        nint lo = 0, hi = span.Length - 1;
        while (lo < hi)
        {
            var mid = lo + ((hi - lo + 1) >> 1);
            if (span[(int)mid].DateTicks <= ticks)
            {
                lo = mid;
            }
            else
            {
                hi = mid - 1;
            }
        }

        return (int)lo;
    }

    /// <summary>
    /// Zero-allocation enumerator for ValueEntry spans.
    /// </summary>
    [StructLayout(LayoutKind.Auto)]
    public ref struct ValueEnumerator
    {
        private readonly ReadOnlySpan<ValueEntry> _span;
        private int _index;

        /// <summary>
        /// Initializes a new instance of the <see cref="ValueEnumerator"/> struct.
        /// </summary>
        /// <param name="span">The span to enumerate.</param>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal ValueEnumerator(ReadOnlySpan<ValueEntry> span)
        {
            _span = span;
            _index = -1;
        }

        /// <summary>
        /// Gets the current element.
        /// </summary>
        public ref readonly ValueEntry Current
        {
            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            get => ref _span[_index];
        }

        /// <summary>
        /// Advances the enumerator to the next element.
        /// </summary>
        /// <returns>True if there are more elements; false otherwise.</returns>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public bool MoveNext()
        {
            var index = _index + 1;
            if (index < _span.Length)
            {
                _index = index;
                return true;
            }

            return false;
        }

        /// <summary>
        /// Returns this enumerator (enables foreach).
        /// </summary>
        /// <returns>This enumerator.</returns>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public ValueEnumerator GetEnumerator() => this;
    }
}
