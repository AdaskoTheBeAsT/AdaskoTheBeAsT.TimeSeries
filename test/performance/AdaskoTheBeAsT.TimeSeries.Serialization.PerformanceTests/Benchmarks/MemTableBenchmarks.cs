namespace AdaskoTheBeAsT.TimeSeries.Serialization.PerformanceTests;

/// <summary>Bounded lock-based workloads; shared harness overhead is included.</summary>
public class MemTableBenchmarks : MemTableBenchmarkBase
{
    protected override IBenchmarkMemTable CreateTable() => new LockedBenchmarkTable();
}
