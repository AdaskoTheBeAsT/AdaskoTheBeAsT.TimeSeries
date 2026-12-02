using BenchmarkDotNet.Columns;
using BenchmarkDotNet.Configs;
using BenchmarkDotNet.Diagnosers;
using BenchmarkDotNet.Exporters;
using BenchmarkDotNet.Exporters.Csv;
using BenchmarkDotNet.Exporters.Json;
using BenchmarkDotNet.Jobs;
using BenchmarkDotNet.Loggers;
using Perfolizer.Horology;

namespace AdaskoTheBeAsT.TimeSeries.Serialization.PerformanceTests;

/// <summary>Reproducible warmed baseline, distinct from the cold-start smoke job.</summary>
public sealed class BaselineBenchmarkConfig : ManualConfig
{
    public BaselineBenchmarkConfig()
    {
        AddJob(Job.Default
            // Single-invocation mutation batches otherwise cross tiered-JIT phases
            // at different dataset sizes, even with a fixed warmup count.
            .WithEnvironmentVariable("DOTNET_TieredCompilation", "0")
            .WithLaunchCount(1)
            .WithWarmupCount(5)
            .WithIterationCount(15)
            .WithMinIterationTime(TimeInterval.FromMilliseconds(100))
            .WithId("Baseline"));
        AddDiagnoser(MemoryDiagnoser.Default);
        AddColumnProvider(DefaultColumnProviders.Instance);
        AddLogger(ConsoleLogger.Default);
        AddExporter(MarkdownExporter.GitHub, CsvExporter.Default, JsonExporter.Full);
    }
}
