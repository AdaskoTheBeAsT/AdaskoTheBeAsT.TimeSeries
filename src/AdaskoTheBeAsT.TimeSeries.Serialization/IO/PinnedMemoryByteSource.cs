using System;
using System.Buffers;

namespace AdaskoTheBeAsT.TimeSeries.Serialization;

/// <summary>
/// Byte source that pins an in-memory buffer (e.g., MDBX value) to expose a stable pointer.
/// </summary>
#pragma warning disable S6640 // Pinned memory source exposes raw pointer from MemoryHandle for zero-copy reads.
public sealed unsafe class PinnedMemoryByteSource(ReadOnlyMemory<byte> memory) : IAtbtByteSource
{
    private readonly ReadOnlyMemory<byte> _memory = memory;
    private MemoryHandle _handle;
    private byte* _pointer;
    private bool _pointerAcquired;
    private bool _disposed;

    /// <inheritdoc />
    public long Length { get; } = memory.Length;

    /// <inheritdoc />
    public byte* AcquirePointer()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        if (_pointerAcquired)
        {
            return _pointer;
        }

#pragma warning disable IDISP003 // Handle is only assigned once while acquired
        _handle = _memory.Pin();
#pragma warning restore IDISP003
        _pointer = (byte*)_handle.Pointer;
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

        _handle.Dispose();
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
    }
}
