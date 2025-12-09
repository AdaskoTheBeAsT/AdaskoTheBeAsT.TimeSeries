using System;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace AdaskoTheBeAsT.TimeSeries.Serialization.Search;

/// <summary>
/// High-performance search operations for time series data.
/// Uses O(log n) binary search for optimal performance across all dataset sizes.
/// </summary>
public static class SearchOperations
{
    /// <summary>
    /// Find first observation >= target date using binary search.
    /// O(log n) complexity provides consistent performance regardless of dataset size.
    /// </summary>
    /// <param name="entries">Index entries to search (must be sorted by DateTicks).</param>
    /// <param name="targetTicks">Target date ticks.</param>
    /// <returns>Index of first matching entry, or entries.Length if not found.</returns>
    [SkipLocalsInit]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int FindFirstDateGreaterOrEqual(
        ReadOnlySpan<IndexEntry> entries,
        long targetTicks)
    {
        return BinarySearch(entries, targetTicks);
    }

    /// <summary>
    /// Find first observation with date >= target using branchless binary search.
    /// Uses conditional moves to reduce branch mispredictions.
    /// </summary>
    /// <param name="entries">Index entries (must be sorted by DateTicks).</param>
    /// <param name="targetTicks">Target date ticks.</param>
    /// <returns>Index of first matching entry, or entries.Length if not found.</returns>
    [SkipLocalsInit]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int BinarySearch(ReadOnlySpan<IndexEntry> entries, long targetTicks)
    {
        nint len = entries.Length;
        if (len == 0)
        {
            return 0;
        }

        ref IndexEntry baseRef = ref MemoryMarshal.GetReference(entries);
        nint lo = 0;

        while (len > 1)
        {
            nint half = len >> 1;
            nint mid = lo + half;

            // Branchless conditional move: JIT compiles to cmov instruction
            lo = Unsafe.Add(ref baseRef, mid).DateTicks < targetTicks ? mid : lo;
            len -= half;
        }

        // Final adjustment: if element at lo is still < target, advance by 1
        lo += Unsafe.Add(ref baseRef, lo).DateTicks < targetTicks ? 1 : 0;

        return (int)lo;
    }
}
