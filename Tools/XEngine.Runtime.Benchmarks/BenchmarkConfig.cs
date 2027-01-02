using BenchmarkDotNet.Columns;
using BenchmarkDotNet.Configs;
using BenchmarkDotNet.Diagnosers;
using BenchmarkDotNet.Exporters;
using BenchmarkDotNet.Exporters.Json;
using BenchmarkDotNet.Jobs;
using BenchmarkDotNet.Loggers;
using BenchmarkDotNet.Toolchains.InProcess.Emit;

namespace XEngine.Runtime.Benchmarks;

internal sealed class BenchmarkConfig : ManualConfig
{
    public static readonly IConfig Instance = new BenchmarkConfig();

    private BenchmarkConfig()
    {
        var job = Job.Default
            .WithWarmupCount(3)
            .WithIterationCount(8)
            .WithEnvironmentVariable("DOTNET_TieredCompilation", "1")
            .WithEnvironmentVariable("DOTNET_TieredPGO", "1")
            .WithId(".NET 11 TieredPGO");
        // BenchmarkDotNet 0.15.8 cannot validate the .NET 11 SDK moniker.
        // Allow an explicit in-process run without also scheduling a default
        // out-of-process job. Keep the regular isolated runner unchanged.
        if (Environment.GetEnvironmentVariable("XENGINE_BENCH_IN_PROCESS") == "1")
            job = job.WithToolchain(InProcessEmitToolchain.Instance).WithId(".NET 11 InProcess");
        AddJob(job);

        AddDiagnoser(MemoryDiagnoser.Default);
        AddExporter(MarkdownExporter.GitHub);
        AddExporter(JsonExporter.Full);
        AddColumnProvider(DefaultColumnProviders.Instance);
        AddColumn(RankColumn.Arabic);
        AddLogger(ConsoleLogger.Default);
        WithOption(ConfigOptions.JoinSummary, true);
    }
}
