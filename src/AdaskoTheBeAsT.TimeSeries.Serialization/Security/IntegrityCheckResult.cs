using System.Runtime.InteropServices;

namespace AdaskoTheBeAsT.TimeSeries.Serialization;

/// <summary>
/// Result of an integrity verification step.
/// </summary>
[StructLayout(LayoutKind.Auto)]
public readonly struct IntegrityCheckResult(bool success, IntegrityFailureReason reason)
{
    public bool Success { get; } = success;

    public IntegrityFailureReason Reason { get; } = reason;

    public static IntegrityCheckResult Ok() => new(success: true, IntegrityFailureReason.None);

    public static IntegrityCheckResult Failed(IntegrityFailureReason reason) => new(success: false, reason);
}
