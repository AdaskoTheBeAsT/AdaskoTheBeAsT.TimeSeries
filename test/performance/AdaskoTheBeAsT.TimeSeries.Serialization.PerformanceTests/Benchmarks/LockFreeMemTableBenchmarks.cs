namespace AdaskoTheBeAsT.TimeSeries.Serialization.PerformanceTests;

/// <summary>Experimental immutable-root workloads, not proof of compound-operation correctness.</summary>
public class LockFreeMemTableBenchmarks : MemTableBenchmarkBase
{
    protected override IBenchmarkMemTable CreateTable() => new ImmutableBenchmarkTable();
}
