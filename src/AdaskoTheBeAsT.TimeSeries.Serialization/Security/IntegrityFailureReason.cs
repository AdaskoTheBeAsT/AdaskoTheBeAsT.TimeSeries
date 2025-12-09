namespace AdaskoTheBeAsT.TimeSeries.Serialization;

/// <summary>
/// Reasons for integrity verification failures.
/// </summary>
public enum IntegrityFailureReason
{
    None = 0,
    ChecksumMismatch = 1,
    TagMismatch = 2,
    MissingTag = 3,
}
