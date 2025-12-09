namespace AdaskoTheBeAsT.TimeSeries.Serialization;

/// <summary>
/// WAL-specific integrity configuration.
/// </summary>
public sealed class WalIntegrityOptions
{
    /// <summary>
    /// Default integrity options (checksums on, no trailer tag).
    /// </summary>
    public static WalIntegrityOptions Default { get; } = new();

    /// <summary>
    /// Gets or sets whether CRC-based checksums are computed and verified.
    /// </summary>
    public bool EnableChecksums { get; set; } = true;

    /// <summary>
    /// Gets or sets the block protector used to emit/verify integrity tags.
    /// </summary>
    public IBlockProtector BlockProtector { get; set; } = NoOpBlockProtector.Instance;

    public WalIntegrityOptions Clone() => new()
    {
        EnableChecksums = EnableChecksums,
        BlockProtector = BlockProtector,
    };
}
