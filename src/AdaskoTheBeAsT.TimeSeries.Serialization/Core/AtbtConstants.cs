namespace AdaskoTheBeAsT.TimeSeries.Serialization;

/// <summary>
/// Format constants for ATBT (AdaskoTheBeAsT Time series) version 2.
/// </summary>
public static class AtbtConstants
{
    /// <summary>
    /// Magic number "ATBT" - AdaskoTheBeAsT Time Series.
    /// </summary>
    public const uint Magic = 0x41544254;

    /// <summary>
    /// Footer marker "TBTA" (reversed).
    /// </summary>
    public const uint MagicReversed = 0x54425441;

    /// <summary>
    /// Format version 1.0.
    /// </summary>
    public const ushort FormatVersion = 0x0100;

    /// <summary>
    /// Fixed header size in bytes.
    /// </summary>
    public const int HeaderSize = 64;

    /// <summary>
    /// Fixed footer size in bytes.
    /// </summary>
    public const int FooterSize = 32;

    /// <summary>
    /// Index entry size: DateTicks(8) + ValueOffset(4) = 12 bytes.
    /// </summary>
    public const int IndexEntrySize = 12;

    /// <summary>
    /// Value entry size: DateTicks(8) + Value(16) = 24 bytes.
    /// </summary>
    public const int ValueEntrySize = 24;

    /// <summary>
    /// Base size for value entry with revision: Date(8) + RevCount(2) = 10 bytes.
    /// </summary>
    public const int ValueEntryWithRevisionBaseSize = 10;

    /// <summary>
    /// Revision entry size: ReleaseDate(8) + RevisionDate(8) + EmbargoDate(9) + Flags(2) + Value(16) = 43 bytes.
    /// </summary>
    public const int RevisionEntrySize = 43;

    /// <summary>
    /// File extension for ATBT files.
    /// </summary>
    public const string FileExtension = ".atbt";

    /// <summary>
    /// Default buffer size for file operations.
    /// </summary>
    public const int DefaultBufferSize = 65536;
}
