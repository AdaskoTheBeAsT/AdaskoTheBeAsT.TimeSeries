using System.Runtime.InteropServices;

namespace AdaskoTheBeAsT.TimeSeries.Serialization;

/// <summary>
/// Result of an integrity verification step.
/// </summary>
[StructLayout(LayoutKind.Auto)]
public readonly struct IntegrityCheckResult
{
    public IntegrityCheckResult(bool success, IntegrityFailureReason reason)
    {
        Success = success;
        Reason = reason;
    }

    public bool Success { get; }

    public IntegrityFailureReason Reason { get; }

    public static IntegrityCheckResult Ok() => new(true, IntegrityFailureReason.None);

    public static IntegrityCheckResult Failed(IntegrityFailureReason reason) => new(false, reason);
}
