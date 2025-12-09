using System.Linq;
using BenchmarkDotNet.Configs;
using BenchmarkDotNet.Running;

namespace AdaskoTheBeAsT.TimeSeries.Serialization.PerformanceTests;

public static class Program
{
    public static void Main(string[] args)
    {
        // Use: dotnet run -c Release -- --filter * --quick  for quick benchmarks (~1 min)
        // Use: dotnet run -c Release -- --filter *          for full benchmarks (~40 min)
        IConfig config;

        var argList = args.ToList();
        if (argList.Remove("--quick"))
        {
            config = new QuickBenchmarkConfig();
        }
        else
        {
            config = new DefaultBenchmarkConfig();
        }

        _ = BenchmarkSwitcher.FromAssembly(typeof(Program).Assembly).Run(argList.ToArray(), config);
    }
}
