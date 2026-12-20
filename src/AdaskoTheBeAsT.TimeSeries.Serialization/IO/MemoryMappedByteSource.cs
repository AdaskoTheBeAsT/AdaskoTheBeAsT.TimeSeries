using System;
using System.IO;
using System.IO.MemoryMappedFiles;

namespace AdaskoTheBeAsT.TimeSeries.Serialization;

/// <summary>
/// Byte source backed by a memory-mapped file.
/// </summary>
#pragma warning disable S6640 // Memory-mapped view handle requires unsafe pointer acquisition for zero-copy reads.
public sealed unsafe class MemoryMappedByteSource : IAtbtByteSource
{
    private readonly FileStream _stream;
    private readonly MemoryMappedFile _mmf;
    private readonly MemoryMappedViewAccessor _accessor;
    private unsafe byte* _pointer;
    private bool _pointerAcquired;
    private bool _disposed;

    /// <summary>
    /// Initializes a new instance of the <see cref="MemoryMappedByteSource"/> class.
    /// </summary>
    /// <param name="filePath">Path to the file.</param>
    /// <param name="access">File access.</param>
    public MemoryMappedByteSource(string filePath, FileAccess access = FileAccess.Read)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);

        if (!File.Exists(filePath))
        {
            throw new FileNotFoundException("ATBT file not found.", filePath);
        }

#pragma warning disable SCS0018 // Potential Path Traversal vulnerability was found
        _stream = new FileStream(
            filePath,
            FileMode.Open,
            access,
            FileShare.Read,
            bufferSize: 0,
            FileOptions.RandomAccess);
#pragma warning restore SCS0018 // Potential Path Traversal vulnerability was found

        try
        {
            Length = _stream.Length;
            var mapAccess = access == FileAccess.Read
                ? MemoryMappedFileAccess.Read
                : MemoryMappedFileAccess.ReadWrite;

            _mmf = MemoryMappedFile.CreateFromFile(
                _stream,
                mapName: null,
                capacity: 0,
                mapAccess,
                HandleInheritability.None,
                leaveOpen: false);

            _accessor = _mmf.CreateViewAccessor(0, Length, mapAccess);
        }
        catch
        {
            _accessor?.Dispose();
            _mmf?.Dispose();
            _stream.Dispose();
            throw;
        }
    }

    /// <inheritdoc />
    public long Length { get; }

    /// <inheritdoc />
    public unsafe byte* AcquirePointer()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        if (_pointerAcquired)
        {
            return _pointer;
        }

        byte* ptr = null;
        _accessor.SafeMemoryMappedViewHandle.AcquirePointer(ref ptr);
        _pointer = ptr;
        _pointerAcquired = true;
        return _pointer;
    }

    /// <inheritdoc />
    public void ReleasePointer()
    {
        if (!_pointerAcquired)
        {
            return;
        }

        _accessor.SafeMemoryMappedViewHandle.ReleasePointer();
        _pointerAcquired = false;
        _pointer = null;
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        ReleasePointer();
        _disposed = true;
        _accessor.Dispose();
        _mmf.Dispose();
        _stream.Dispose();
    }
}
