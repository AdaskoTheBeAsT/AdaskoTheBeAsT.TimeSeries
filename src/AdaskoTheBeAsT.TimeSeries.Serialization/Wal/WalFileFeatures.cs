using System;

namespace AdaskoTheBeAsT.TimeSeries.Serialization;

/// <summary>
/// Features persisted in WAL file headers.
/// </summary>
[Flags]
public enum WalFileFeatures : ushort
{
    None = 0,
    ChecksumEnabled = 1,
    HasIntegrityTrailer = 2,
    UsesHmac = 4,
}
