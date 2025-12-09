using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace AdaskoTheBeAsT.TimeSeries.Serialization;

/// <summary>
/// Read-only ATBT view backed by an <see cref="IAtbtByteSource"/>.
/// </summary>
public unsafe class AtbtDataView : IDisposable
{
    private readonly IAtbtByteSource _source;
    private readonly byte* _basePointer;
    private readonly long _length;

    private readonly AtbtHeader* _header;
    private readonly long _footerOffset;

    private readonly bool _ownsSource;
    private bool _disposed;

    /// <summary>
    /// Initializes a new instance of the <see cref="AtbtDataView"/> class.
    /// </summary>
    /// <param name="source">Underlying byte source.</param>
    /// <param name="ownsSource">Whether this instance disposes the source.</param>
    /// <exception cref="InvalidDataException">Invalid file format.</exception>
    public AtbtDataView(IAtbtByteSource source, bool ownsSource = false)
    {
        _source = source ?? throw new ArgumentNullException(nameof(source));
        _ownsSource = ownsSource;

        _length = source.Length;

        if (_length < AtbtConstants.HeaderSize + AtbtConstants.FooterSize)
        {
            throw new InvalidDataException("Data is too small to be a valid ATBT payload.");
        }

        var ptr = source.AcquirePointer();
        _basePointer = ptr;

        _header = (AtbtHeader*)_basePointer;
        if (!_header->IsValid())
        {
            Dispose();
            throw new InvalidDataException("Invalid ATBT file format. Magic number or version mismatch.");
        }

        _footerOffset = _header->FooterOffset;
    }

    /// <summary>
    /// Gets the payload size in bytes.
    /// </summary>
    public long Length => _length;

    /// <summary>
    /// Gets the header.
    /// </summary>
    public ref readonly AtbtHeader Header => ref *_header;

    /// <summary>
    /// Gets the observation count - O(1).
    /// </summary>
    public long ObservationCount
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get
        {
            var footer = (AtbtFooter*)(_basePointer + _footerOffset);
            return footer->ObservationCount;
        }
    }

    /// <summary>
    /// Gets the footer.
    /// </summary>
    public ref readonly AtbtFooter Footer
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get => ref *(AtbtFooter*)(_basePointer + _footerOffset);
    }

    /// <summary>
    /// Gets whether the file has revisions.
    /// </summary>
    public bool HasRevisions => _header->Flags.HasFlag(AtbtFeatures.HasRevisions) && _header->RevisionsOffset > 0;

    /// <summary>
    /// Gets the number of revision groups in the file.
    /// </summary>
    public int RevisionGroupCount
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get
        {
            if (!HasRevisions)
            {
                return 0;
            }

            var revisionsPtr = _basePointer + _header->RevisionsOffset;
            return *(int*)revisionsPtr;
        }
    }

    /// <summary>
    /// Gets a direct span to the index section.
    /// </summary>
    /// <returns>Read-only span of index entries.</returns>
    [SkipLocalsInit]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public ReadOnlySpan<IndexEntry> GetIndexSpan()
    {
        var indexPtr = _basePointer + _header->IndexOffset;
        var count = *(int*)indexPtr;
        return new ReadOnlySpan<IndexEntry>(indexPtr + 4, count);
    }

    /// <summary>
    /// Gets a direct span to the values section.
    /// </summary>
    /// <returns>Read-only span of value entries.</returns>
    [SkipLocalsInit]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public ReadOnlySpan<ValueEntry> GetValuesSpan()
    {
        var count = (int)ObservationCount;
        var valuesPtr = _basePointer + _header->ValuesOffset;
        return new ReadOnlySpan<ValueEntry>(valuesPtr, count);
    }

    /// <summary>
    /// Gets value at specific index - O(1).
    /// </summary>
    /// <param name="index">Zero-based index.</param>
    /// <returns>Reference to value entry.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public ref readonly ValueEntry GetValueAt(int index)
    {
        var ptr = _basePointer + _header->ValuesOffset + (index * AtbtConstants.ValueEntrySize);
        return ref Unsafe.AsRef<ValueEntry>(ptr);
    }

    /// <summary>
    /// Gets index entry at specific position - O(1).
    /// </summary>
    /// <param name="index">Zero-based index.</param>
    /// <returns>Reference to index entry.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public ref readonly IndexEntry GetIndexAt(int index)
    {
        var ptr = _basePointer + _header->IndexOffset + 4 + (index * AtbtConstants.IndexEntrySize);
        return ref Unsafe.AsRef<IndexEntry>(ptr);
    }

    /// <summary>
    /// Gets raw pointer to a specific offset.
    /// </summary>
    /// <param name="offset">Byte offset from start of file.</param>
    /// <returns>Pointer to the location.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public byte* GetPointer(long offset) => _basePointer + offset;

    /// <summary>
    /// Gets all revisions for a specific observation date.
    /// </summary>
    /// <param name="observationDate">The observation date.</param>
    /// <returns>Array of revision entries, or empty if none found.</returns>
    [SkipLocalsInit]
    public RevisionEntry[] GetRevisions(DateTime observationDate)
    {
        if (!HasRevisions)
        {
            return [];
        }

        var targetTicks = observationDate.Ticks;
        var revisionsPtr = _basePointer + _header->RevisionsOffset;
        var groupCount = *(int*)revisionsPtr;
        var ptr = revisionsPtr + 4;

        for (var i = 0; i < groupCount; i++)
        {
            var dateTicks = *(long*)ptr;
            var revisionCount = *(ushort*)(ptr + 8);
            ptr += 10;

            if (dateTicks == targetTicks)
            {
                var revisions = new RevisionEntry[revisionCount];
                for (var j = 0; j < revisionCount; j++)
                {
                    revisions[j] = MemoryMarshal.Read<RevisionEntry>(new ReadOnlySpan<byte>(ptr, AtbtConstants.RevisionEntrySize));
                    ptr += AtbtConstants.RevisionEntrySize;
                }

                return revisions;
            }

            ptr += revisionCount * AtbtConstants.RevisionEntrySize;
        }

        return [];
    }

    /// <summary>
    /// Gets all revision groups with their dates.
    /// </summary>
    /// <returns>Dictionary mapping observation dates to their revisions.</returns>
    [SkipLocalsInit]
#pragma warning disable MA0016 // Prefer using collection abstraction instead of implementation
    public Dictionary<DateTime, RevisionEntry[]> GetAllRevisions()
#pragma warning restore MA0016 // Prefer using collection abstraction instead of implementation
    {
        var result = new Dictionary<DateTime, RevisionEntry[]>();

        if (!HasRevisions)
        {
            return result;
        }

        var revisionsPtr = _basePointer + _header->RevisionsOffset;
        var groupCount = *(int*)revisionsPtr;
        var ptr = revisionsPtr + 4;

        for (var i = 0; i < groupCount; i++)
        {
            var dateTicks = *(long*)ptr;
            var revisionCount = *(ushort*)(ptr + 8);
            ptr += 10;

            var revisions = new RevisionEntry[revisionCount];
            for (var j = 0; j < revisionCount; j++)
            {
                revisions[j] = MemoryMarshal.Read<RevisionEntry>(new ReadOnlySpan<byte>(ptr, AtbtConstants.RevisionEntrySize));
                ptr += AtbtConstants.RevisionEntrySize;
            }

            result[new DateTime(dateTicks, DateTimeKind.Utc)] = revisions;
        }

        return result;
    }

    /// <summary>
    /// Releases resources.
    /// </summary>
    public void Dispose()
    {
        Dispose(disposing: true);
        GC.SuppressFinalize(this);
    }

    /// <summary>
    /// Core dispose implementation.
    /// </summary>
    /// <param name="disposing">Whether called from Dispose.</param>
    protected virtual void Dispose(bool disposing)
    {
        if (_disposed)
        {
            return;
        }

        if (disposing)
        {
            if (_basePointer != null)
            {
                _source.ReleasePointer();
            }

#pragma warning disable IDISP007 // Disposing conditionally owned resource
            if (_ownsSource)
            {
                _source.Dispose();
            }
#pragma warning restore IDISP007
        }

        _disposed = true;
    }
}
