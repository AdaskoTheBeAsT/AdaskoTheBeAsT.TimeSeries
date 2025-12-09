using System;

namespace AdaskoTheBeAsT.TimeSeries.Serialization;

/// <summary>
/// Provides raw byte access to an ATBT payload.
/// Implementations must return a stable pointer for the lifetime between acquire and release.
/// </summary>
public unsafe interface IAtbtByteSource : IDisposable
{
    /// <summary>
    /// Gets the length in bytes.
    /// </summary>
    long Length { get; }

    /// <summary>
    /// Acquires a stable pointer to the underlying data.
    /// Caller must subsequently call <see cref="ReleasePointer"/>.
    /// </summary>
    /// <returns>Pointer to the first byte.</returns>
    unsafe byte* AcquirePointer();

    /// <summary>
    /// Releases a previously acquired pointer.
    /// </summary>
    void ReleasePointer();
}
