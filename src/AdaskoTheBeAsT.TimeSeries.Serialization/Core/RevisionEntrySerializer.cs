using System;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace AdaskoTheBeAsT.TimeSeries.Serialization;

/// <summary>
/// Helper methods for reading/writing RevisionEntry to raw memory.
/// </summary>
#pragma warning disable S6640 // Zero-copy binary serialization exposes and uses raw pointer access.
public static class RevisionEntrySerializer
{
    /// <summary>
    /// Writes a revision entry to raw memory.
    /// </summary>
    /// <param name="ptr">Pointer to write location.</param>
    /// <param name="entry">The revision entry to write.</param>
    /// <returns>Number of bytes written.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static unsafe int Write(byte* ptr, in RevisionEntry entry)
    {
        if (BitConverter.IsLittleEndian)
        {
            Unsafe.WriteUnaligned(ptr, entry);
            return AtbtConstants.RevisionEntrySize;
        }

        *(long*)ptr = entry.ReleaseDateTicks;
        *(long*)(ptr + 8) = entry.RevisionDateTicks;
        *(ptr + 16) = entry.HasEmbargoDate;
        *(long*)(ptr + 17) = entry.EmbargoDateTicks;
        *(ushort*)(ptr + 25) = (ushort)entry.Flags;
        *(decimal*)(ptr + 27) = entry.Value;
        return AtbtConstants.RevisionEntrySize;
    }

    /// <summary>
    /// Writes a revision entry to a span.
    /// </summary>
    /// <param name="destination">Span to write into.</param>
    /// <param name="entry">Revision to write.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int Write(Span<byte> destination, in RevisionEntry entry)
    {
        if (destination.Length < AtbtConstants.RevisionEntrySize)
        {
            throw new ArgumentException(
                $"Destination span must be at least {AtbtConstants.RevisionEntrySize} bytes.",
                nameof(destination));
        }

        if (BitConverter.IsLittleEndian)
        {
            Unsafe.WriteUnaligned(ref MemoryMarshal.GetReference(destination), entry);
            return AtbtConstants.RevisionEntrySize;
        }

        unsafe
        {
            fixed (byte* ptr = destination)
            {
                return Write(ptr, in entry);
            }
        }
    }

    /// <summary>
    /// Reads a revision entry from raw memory.
    /// </summary>
    /// <param name="ptr">Pointer to read location.</param>
    /// <returns>The revision entry.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static unsafe RevisionEntry Read(byte* ptr)
    {
        if (BitConverter.IsLittleEndian)
        {
            return Unsafe.ReadUnaligned<RevisionEntry>(ptr);
        }

        return new RevisionEntry(
            releaseDate: new DateTime(*(long*)ptr, DateTimeKind.Utc),
            revisionDate: new DateTime(*(long*)(ptr + 8), DateTimeKind.Utc),
            embargoDate: *(ptr + 16) == 1 ? new DateTime(*(long*)(ptr + 17), DateTimeKind.Utc) : null,
            flags: (RevisionKinds)(*(ushort*)(ptr + 25)),
            value: *(decimal*)(ptr + 27));
    }

    /// <summary>
    /// Reads a revision entry from a span.
    /// </summary>
    /// <param name="source">Span containing a serialized revision.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static RevisionEntry Read(ReadOnlySpan<byte> source)
    {
        if (source.Length < AtbtConstants.RevisionEntrySize)
        {
            throw new ArgumentException(
                $"Source span must be at least {AtbtConstants.RevisionEntrySize} bytes.",
                nameof(source));
        }

        if (BitConverter.IsLittleEndian)
        {
            return Unsafe.ReadUnaligned<RevisionEntry>(ref MemoryMarshal.GetReference(source));
        }

        unsafe
        {
            fixed (byte* ptr = source)
            {
                return Read(ptr);
            }
        }
    }
}
