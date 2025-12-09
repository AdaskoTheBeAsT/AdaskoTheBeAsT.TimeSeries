namespace AdaskoTheBeAsT.TimeSeries.Serialization;

/// <summary>
/// Constants for WAL file format.
/// </summary>
public static class WalConstants
{
    /// <summary>
    /// Magic bytes at start of WAL file: "ATBW" (ATBT WAL).
    /// </summary>
    public const uint Magic = 0x57425441; // "ATBW" in little-endian

    /// <summary>
    /// Current WAL format version.
    /// </summary>
    public const ushort FormatVersion = 0x0100;

    /// <summary>
    /// WAL file header size in bytes.
    /// </summary>
    public const int FileHeaderSize = 32;

    /// <summary>
    /// WAL entry header size: SeqNum(8) + Type(1) + ObsIndex(4) + Timestamp(8) + PayloadSize(4) + Checksum(4) = 29.
    /// </summary>
    public const int EntryHeaderSize = 29;

    /// <summary>
    /// Maximum payload size (16MB should be plenty for revisions).
    /// </summary>
    public const int MaxPayloadSize = 16 * 1024 * 1024;

    /// <summary>
    /// Default WAL file extension.
    /// </summary>
    public const string FileExtension = ".wal";

    /// <summary>
    /// Maximum allowed integrity trailer length for WAL entries.
    /// </summary>
    public const int MaxIntegrityTagLength = 64;
}
