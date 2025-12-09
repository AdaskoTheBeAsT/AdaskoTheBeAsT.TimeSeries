using System;

namespace AdaskoTheBeAsT.TimeSeries.Serialization;

public sealed class WalOptions
{
    /// <summary>
    /// Default WAL options (fsync every write, checksums on, no HMAC).
    /// </summary>
    public static WalOptions Default { get; } = new()
    {
        Durability = DurabilityOptions.Default,
        Integrity = WalIntegrityOptions.Default.Clone(),
    };

    /// <summary>
    /// Durability settings for WAL writes.
    /// </summary>
    public DurabilityOptions Durability { get; set; } = DurabilityOptions.Default;

    /// <summary>
    /// Integrity settings for WAL entries.
    /// </summary>
    public WalIntegrityOptions Integrity { get; set; } = WalIntegrityOptions.Default;

    internal WalOptions Clone() => new()
    {
        Durability = new DurabilityOptions
        {
            FlushPolicy = Durability.FlushPolicy,
            FlushInterval = Durability.FlushInterval,
            EnableFsync = Durability.EnableFsync,
            UseWriteThrough = Durability.UseWriteThrough,
        },
        Integrity = Integrity.Clone(),
    };
}
