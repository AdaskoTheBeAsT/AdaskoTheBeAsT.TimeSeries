using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Threading;

namespace AdaskoTheBeAsT.TimeSeries.Serialization;

/// <summary>
/// Read-only ATBT view backed by an <see cref="IAtbtByteSource"/>.
/// </summary>
#pragma warning disable S6640 // Zero-copy ATBT view accesses memory-mapped header, index, values, and revisions via raw pointers.
public unsafe class AtbtDataView : IDisposable
{
    private readonly IAtbtByteSource _source;
    private readonly byte* _basePointer;
    private readonly long _length;

    private readonly AtbtHeader* _header;
    private readonly long _footerOffset;

    private readonly bool _ownsSource;
    private RevisionIndexCache? _revisionIndex;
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

        try
        {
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
                throw new InvalidDataException("Invalid ATBT file format. Magic number or version mismatch.");
            }

            _footerOffset = _header->FooterOffset;
            ValidateLayout();
        }
        catch
        {
            Dispose();
            throw;
        }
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
        var indexOffset = _header->IndexOffset;
        var indexPtr = _basePointer + indexOffset;
        var count = *(int*)indexPtr;
        if (count < 0 || ((long)count * AtbtConstants.IndexEntrySize) > _length - (indexOffset + 4))
        {
            throw new InvalidDataException("ATBT index count exceeds payload bounds.");
        }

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
        var observationCount = ObservationCount;
        var valuesOffset = _header->ValuesOffset;
        if (observationCount < 0
            || observationCount > int.MaxValue
            || (observationCount * AtbtConstants.ValueEntrySize) > _length - valuesOffset)
        {
            throw new InvalidDataException("ATBT observation count exceeds payload bounds.");
        }

        var valuesPtr = _basePointer + valuesOffset;
        return new ReadOnlySpan<ValueEntry>(valuesPtr, (int)observationCount);
    }

    /// <summary>
    /// Gets value at specific index - O(1).
    /// </summary>
    /// <param name="index">Zero-based index.</param>
    /// <returns>Reference to value entry.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public ref readonly ValueEntry GetValueAt(int index)
    {
        var ptr = _basePointer + _header->ValuesOffset + ((nint)index * AtbtConstants.ValueEntrySize);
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
        var ptr = _basePointer + _header->IndexOffset + 4 + ((nint)index * AtbtConstants.IndexEntrySize);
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
    /// Uses a lazily built sorted index for O(log G) lookups.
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

        var cache = Volatile.Read(ref _revisionIndex) ?? GetOrBuildRevisionIndex();
        var entries = cache.Entries;
        if (entries.Length == 0)
        {
            return [];
        }

        var targetTicks = observationDate.Ticks;
        if (cache.IsSorted)
        {
            var lo = 0;
            var hi = entries.Length - 1;
            while (lo <= hi)
            {
                var mid = lo + ((hi - lo) >> 1);
                var midTicks = entries[mid].DateTicks;
                if (midTicks == targetTicks)
                {
                    var group = entries[mid];
                    return new ReadOnlySpan<RevisionEntry>(_basePointer + group.EntriesOffset, group.Count).ToArray();
                }

                if (midTicks < targetTicks)
                {
                    lo = mid + 1;
                }
                else
                {
                    hi = mid - 1;
                }
            }

            return [];
        }

        for (var i = 0; i < entries.Length; i++)
        {
            if (entries[i].DateTicks == targetTicks)
            {
                var group = entries[i];
                return new ReadOnlySpan<RevisionEntry>(_basePointer + group.EntriesOffset, group.Count).ToArray();
            }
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
        if (!HasRevisions)
        {
            return [];
        }

        var cache = Volatile.Read(ref _revisionIndex) ?? GetOrBuildRevisionIndex();
        var entries = cache.Entries;
        var result = new Dictionary<DateTime, RevisionEntry[]>(entries.Length);
        for (var i = 0; i < entries.Length; i++)
        {
            var group = entries[i];
            result[new DateTime(group.DateTicks, DateTimeKind.Utc)] =
                new ReadOnlySpan<RevisionEntry>(_basePointer + group.EntriesOffset, group.Count).ToArray();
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

    internal Dictionary<long, RevisionEntry[]> GetAllRevisionsByTicks()
    {
        if (!HasRevisions)
        {
            return [];
        }

        var cache = Volatile.Read(ref _revisionIndex) ?? GetOrBuildRevisionIndex();
        var entries = cache.Entries;
        var result = new Dictionary<long, RevisionEntry[]>(entries.Length);
        for (var i = 0; i < entries.Length; i++)
        {
            var group = entries[i];
            result[group.DateTicks] =
                new ReadOnlySpan<RevisionEntry>(_basePointer + group.EntriesOffset, group.Count).ToArray();
        }

        return result;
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

    private RevisionIndexCache GetOrBuildRevisionIndex()
    {
        var revisionsPtr = _basePointer + _header->RevisionsOffset;
        var endPtr = _basePointer + _length;
        var groupCount = *(int*)revisionsPtr;
        if (groupCount < 0)
        {
            throw new InvalidDataException("Invalid ATBT revision group count.");
        }

        var entries = groupCount == 0
            ? []
            : new RevisionGroupIndexEntry[groupCount];

        var ptr = revisionsPtr + 4;
        var isSorted = true;
        var previousTicks = long.MinValue;

        for (var i = 0; i < groupCount; i++)
        {
            if (endPtr - ptr < AtbtConstants.ValueEntryWithRevisionBaseSize)
            {
                throw new InvalidDataException("ATBT revision group header exceeds payload bounds.");
            }

            var dateTicks = *(long*)ptr;
            var revisionCount = *(ushort*)(ptr + 8);
            ptr += AtbtConstants.ValueEntryWithRevisionBaseSize;

            var groupBytes = (long)revisionCount * AtbtConstants.RevisionEntrySize;
            if (groupBytes > endPtr - ptr)
            {
                throw new InvalidDataException("ATBT revision group entries exceed payload bounds.");
            }

            if (i > 0 && dateTicks < previousTicks)
            {
                isSorted = false;
            }

            previousTicks = dateTicks;
            entries[i] = new RevisionGroupIndexEntry(dateTicks, ptr - _basePointer, revisionCount);
            ptr += groupBytes;
        }

        var built = new RevisionIndexCache(entries, isSorted);
        var existing = Interlocked.CompareExchange(ref _revisionIndex, built, null);
        return existing ?? built;
    }

    private void ValidateLayout()
    {
        var observationCount = ValidateFooterAndHeader();
        ValidateIndexSection();
        ValidateValuesSection(observationCount);

        if (HasRevisions)
        {
            ValidateRevisionsSection();
        }
    }

    private long ValidateFooterAndHeader()
    {
        if (_footerOffset < AtbtConstants.HeaderSize || _footerOffset > _length - AtbtConstants.FooterSize)
        {
            throw new InvalidDataException("ATBT footer offset is outside payload bounds.");
        }

        var footer = (AtbtFooter*)(_basePointer + _footerOffset);
        if (!footer->IsValid())
        {
            throw new InvalidDataException("Invalid ATBT footer magic.");
        }

        var observationCount = footer->ObservationCount;
        if (observationCount < 0 || observationCount > int.MaxValue)
        {
            throw new InvalidDataException("Invalid ATBT observation count.");
        }

        if (_header->IndexEntrySize != AtbtConstants.IndexEntrySize
            || _header->ValueEntrySize != AtbtConstants.ValueEntrySize)
        {
            throw new InvalidDataException("Unsupported ATBT entry sizes.");
        }

        return observationCount;
    }

    private void ValidateIndexSection()
    {
        var indexOffset = _header->IndexOffset;
        if (indexOffset < AtbtConstants.HeaderSize || indexOffset > _length - sizeof(int))
        {
            throw new InvalidDataException("ATBT index offset is outside payload bounds.");
        }

        var indexCount = *(int*)(_basePointer + indexOffset);
        if (indexCount < 0 || ((long)indexCount * AtbtConstants.IndexEntrySize) > _length - (indexOffset + sizeof(int)))
        {
            throw new InvalidDataException("ATBT index section exceeds payload bounds.");
        }
    }

    private void ValidateValuesSection(long observationCount)
    {
        var valuesOffset = _header->ValuesOffset;
        if (valuesOffset < AtbtConstants.HeaderSize
            || valuesOffset > _length
            || (observationCount * AtbtConstants.ValueEntrySize) > _length - valuesOffset)
        {
            throw new InvalidDataException("ATBT values section exceeds payload bounds.");
        }
    }

    private void ValidateRevisionsSection()
    {
        var revisionsOffset = _header->RevisionsOffset;
        if (revisionsOffset < AtbtConstants.HeaderSize || revisionsOffset > _length - sizeof(int))
        {
            throw new InvalidDataException("ATBT revisions offset is outside payload bounds.");
        }

        var groupCount = *(int*)(_basePointer + revisionsOffset);
        if (groupCount < 0)
        {
            throw new InvalidDataException("Invalid ATBT revision group count.");
        }
    }

    [StructLayout(LayoutKind.Auto)]
    private readonly struct RevisionGroupIndexEntry(long dateTicks, long entriesOffset, ushort count)
    {
        public readonly long DateTicks = dateTicks;
        public readonly long EntriesOffset = entriesOffset;
        public readonly ushort Count = count;
    }

    private sealed class RevisionIndexCache(RevisionGroupIndexEntry[] entries, bool isSorted)
    {
        public RevisionGroupIndexEntry[] Entries { get; } = entries;

        public bool IsSorted { get; } = isSorted;
    }
}
