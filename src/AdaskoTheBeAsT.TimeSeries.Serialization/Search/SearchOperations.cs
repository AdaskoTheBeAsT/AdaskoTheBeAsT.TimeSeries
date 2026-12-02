using System;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace AdaskoTheBeAsT.TimeSeries.Serialization.Search;

/// <summary>
/// High-performance search operations for time series data.
/// Uses O(log n) branchless binary search, interpolation-guided search, and exponential range bounds.
/// </summary>
public static class SearchOperations
{
    private const int InterpolationThreshold = 64;
    private const int InitialGallopStep = 8;
    private const int MaxInterpolationGallopSteps = 4;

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
        return InterpolationBinarySearch(entries, targetTicks);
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
        var len = (nint)entries.Length;
        if (len == 0)
        {
            return 0;
        }

        ref var baseRef = ref MemoryMarshal.GetReference(entries);
        nint lo = 0;

        while (len > 1)
        {
            var half = len >> 1;
            var mid = lo + half;

            // Branchless conditional move: JIT compiles to cmov instruction
            lo = Unsafe.Add(ref baseRef, mid).DateTicks < targetTicks ? mid : lo;
            len -= half;
        }

        // Final adjustment: if element at lo is still < target, advance by 1
        lo += Unsafe.Add(ref baseRef, lo).DateTicks < targetTicks ? 1 : 0;

        return (int)lo;
    }

    /// <summary>
    /// Finds the first observation with DateTicks >= targetTicks using linear interpolation
    /// to predict the probe position, followed by a bounded exponential bracket and branchless
    /// binary search fallback for skewed distributions.
    /// </summary>
    /// <param name="entries">Sorted index entries.</param>
    /// <param name="targetTicks">Target date ticks.</param>
    /// <returns>Index of first matching entry, or entries.Length if all entries are smaller.</returns>
    [SkipLocalsInit]
    public static int InterpolationBinarySearch(ReadOnlySpan<IndexEntry> entries, long targetTicks)
    {
        var len = entries.Length;
        if (len < InterpolationThreshold)
        {
            return BinarySearch(entries, targetTicks);
        }

        ref var baseRef = ref MemoryMarshal.GetReference(entries);
        var first = baseRef.DateTicks;
        if (targetTicks <= first)
        {
            return 0;
        }

        var last = Unsafe.Add(ref baseRef, len - 1).DateTicks;
        if (targetTicks > last)
        {
            return len;
        }

        var spanTicks = last - first;
        if (spanTicks <= 0)
        {
            return BinarySearch(entries, targetTicks);
        }

        var guess = (int)(((Int128)(targetTicks - first) * (len - 1)) / spanTicks);
        if (guess < 0)
        {
            guess = 0;
        }
        else if (guess >= len)
        {
            guess = len - 1;
        }

        return Unsafe.Add(ref baseRef, guess).DateTicks < targetTicks
            ? GallopForward(entries, ref baseRef, guess + 1, targetTicks)
            : GallopBackward(entries, ref baseRef, guess + 1, targetTicks);
    }

    /// <summary>
    /// Finds the last observation with DateTicks &lt;= endTicks using exponential (galloping) search
    /// starting at <paramref name="startIndex"/>, followed by branchless binary search inside the bracket.
    /// </summary>
    /// <param name="entries">Sorted index entries.</param>
    /// <param name="startIndex">Known lower bound index (0 &lt;= startIndex &lt; entries.Length).</param>
    /// <param name="endTicks">Inclusive upper date ticks.</param>
    /// <returns>Inclusive upper bound index, or startIndex - 1 if entries[startIndex].DateTicks &gt; endTicks.</returns>
    [SkipLocalsInit]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int ExponentialUpperBound(ReadOnlySpan<IndexEntry> entries, int startIndex, long endTicks)
    {
        var len = entries.Length;
        if (startIndex >= len)
        {
            return startIndex - 1;
        }

        ref var baseRef = ref MemoryMarshal.GetReference(entries);
        if (Unsafe.Add(ref baseRef, startIndex).DateTicks > endTicks)
        {
            return startIndex - 1;
        }

        if (endTicks == long.MaxValue || Unsafe.Add(ref baseRef, len - 1).DateTicks <= endTicks)
        {
            return len - 1;
        }

        var lo = startIndex;
        var step = 1;
        while (lo + step < len && Unsafe.Add(ref baseRef, lo + step).DateTicks <= endTicks)
        {
            lo += step;
            step <<= 1;
        }

        var hi = lo + step;
        if (hi > len)
        {
            hi = len;
        }

        return lo + BinarySearch(entries.Slice(lo, hi - lo), endTicks + 1) - 1;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int GallopForward(
        ReadOnlySpan<IndexEntry> entries,
        ref IndexEntry baseRef,
        int lo,
        long targetTicks)
    {
        var len = entries.Length;
        var step = InitialGallopStep;
        for (var attempt = 0; attempt < MaxInterpolationGallopSteps; attempt++)
        {
            var hi = lo + step;
            if (hi >= len)
            {
                return lo + BinarySearch(entries[lo..], targetTicks);
            }

            if (Unsafe.Add(ref baseRef, hi - 1).DateTicks >= targetTicks)
            {
                return lo + BinarySearch(entries.Slice(lo, hi - lo), targetTicks);
            }

            lo = hi;
            step <<= 1;
        }

        return lo + BinarySearch(entries[lo..], targetTicks);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int GallopBackward(
        ReadOnlySpan<IndexEntry> entries,
        ref IndexEntry baseRef,
        int hi,
        long targetTicks)
    {
        var step = InitialGallopStep;
        for (var attempt = 0; attempt < MaxInterpolationGallopSteps; attempt++)
        {
            var lo = hi - 1 - step;
            if (lo <= 0)
            {
                return BinarySearch(entries[..hi], targetTicks);
            }

            if (Unsafe.Add(ref baseRef, lo).DateTicks < targetTicks)
            {
                return lo + 1 + BinarySearch(entries.Slice(lo + 1, hi - lo - 1), targetTicks);
            }

            hi = lo + 1;
            step <<= 1;
        }

        return BinarySearch(entries[..hi], targetTicks);
    }
}
