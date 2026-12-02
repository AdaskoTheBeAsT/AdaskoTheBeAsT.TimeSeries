using System.Linq;
using BenchmarkDotNet.Configs;
using BenchmarkDotNet.Running;

namespace AdaskoTheBeAsT.TimeSeries.Serialization.PerformanceTests;

public static class Program
{
    public static int Main(string[] args)
    {
        // Use: dotnet run -c Release -- --filter * --quick  for quick benchmarks (~1 min)
        // Use: dotnet run -c Release -- --filter *          for full benchmarks (~40 min)
        IConfig config;

        var argList = args.ToList();
        if (argList.Remove("--crash-worker"))
        {
            CrashValidation.RunWorker(argList.ToArray());
            return 0;
        }

        if (argList.Remove("--validate-crashes"))
        {
            CrashValidation.Run();
            return 0;
        }

        if (argList.Remove("--validate-baseline"))
        {
            BaselineValidation.Run();
            return 0;
        }

        var baseline = argList.Remove("--baseline");
        if (argList.Remove("--quick"))
        {
            config = new QuickBenchmarkConfig();
        }
        else if (baseline)
        {
            config = new BaselineBenchmarkConfig();
        }
        else
        {
            config = new DefaultBenchmarkConfig();
        }

        var listing = argList.Contains("--list") || argList.Contains("--help");
        var summaries = BenchmarkSwitcher.FromAssembly(typeof(Program).Assembly).Run(argList.ToArray(), config).ToArray();
        return (!listing && summaries.Length == 0) || summaries.Any(s => s.HasCriticalValidationErrors
            || s.Reports.Any(r => !r.Success)) ? 1 : 0;
    }
}
