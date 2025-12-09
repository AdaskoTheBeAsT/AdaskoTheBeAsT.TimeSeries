namespace AdaskoTheBeAsT.TimeSeries.Serialization;

/// <summary>
/// Controls when data is flushed to durable storage.
/// </summary>
public enum FlushPolicy
{
    /// <summary>
    /// Do not flush automatically; rely on OS or explicit flush.
    /// </summary>
    None = 0,

    /// <summary>
    /// Flush on an interval or at caller discretion.
    /// </summary>
    Batch = 1,

    /// <summary>
    /// Flush after every write.
    /// </summary>
    EveryWrite = 2,
}
