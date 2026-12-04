using System.Text.Json;
using BenchmarkDotNet.Attributes;
using BenchmarkDotNet.Columns;
using BenchmarkDotNet.Configs;
using BenchmarkDotNet.Diagnosers;
using BenchmarkDotNet.Engines;
using BenchmarkDotNet.Exporters.Json;
using BenchmarkDotNet.Jobs;
using BenchmarkDotNet.Loggers;
using BenchmarkDotNet.Reports;
using BenchmarkDotNet.Running;
using Marten;

namespace MartenHarness;

/// <summary>
/// Each benchmark times one whole grain operation. Setup restores the same database state
/// before every iteration, outside the measured region, so operation n of every iteration
/// and every launch sees the same stream.
/// </summary>
public static class Bench
{
    /// <summary>Streams a read-then-write benchmark seeds; no iteration may run more operations than this.</summary>
    public const int MaxOpsPerIteration = 32;

    // Allocated bytes per operation come from one extra iteration per launch, so the spread
    // across launches is what the compare script judges. Five launches meet the proof standard.
    public static IConfig Config(bool quick, string artifacts)
    {
        var job = Job.Default
            .WithLaunchCount(quick ? 2 : 5)
            .WithWarmupCount(quick ? 1 : 3)
            .WithIterationCount(quick ? 3 : 8)
            .WithInvocationCount(quick ? 8 : MaxOpsPerIteration)
            .WithUnrollFactor(1)
            .WithGcServer(true)
            .WithEnvironmentVariables(Versions.Current.Expectation()
                .Select(e => new EnvironmentVariable(e.Name, e.Value)).ToArray());
        // The child processes are rebuilt by BenchmarkDotNet; give them the same Marten.
        if (Versions.Current.MartenSource is { } source)
            job = job.WithArguments([new MsBuildArgument($"/p:MartenSource={source}")]);

        return ManualConfig.CreateEmpty()
            .AddJob(job)
            .AddDiagnoser(MemoryDiagnoser.Default)
            .AddExporter(JsonExporter.Full)
            .AddLogger(ConsoleLogger.Default)
            .AddColumnProvider(DefaultColumnProviders.Instance)
            .WithArtifactsPath(artifacts);
    }

    public static string Name(BenchmarkCase c) =>
        $"{c.Descriptor.Type.Name}.{c.Descriptor.WorkloadMethod.Name}" +
        $"({string.Join(",", c.Parameters.Items.Select(p => $"{p.Name}={p.Value}"))})";

    /// <summary>Writes allocated bytes per operation for each launch. BenchmarkDotNet's own report keeps one number per benchmark.</summary>
    public static async Task WriteLaunchesAsync(string path, IEnumerable<Summary> summaries)
    {
        var benchmarks = summaries.SelectMany(s => s.Reports).Select(report => new
        {
            Name = Name(report.BenchmarkCase),
            report.Success,
            // The child reports its GC line over BenchmarkDotNet's pipe, not stdout. A launch that
            // failed reported none; it is left out, and Success says so.
            Launches = report.ExecuteResults.Where(run => run.PrefixedLines.Any(IsGcLine)).Select(run =>
            {
                var gc = GcStats.Parse(run.PrefixedLines.Single(IsGcLine));
                var times = run.Measurements
                    .Where(m => m.IterationMode == IterationMode.Workload && m.IterationStage == IterationStage.Result)
                    .Select(m => m.Nanoseconds / m.Operations).Order().ToArray();
                return new
                {
                    AllocatedBytesPerOp = gc.GetBytesAllocatedPerOperation(report.BenchmarkCase),
                    gc.TotalOperations,
                    Gen0 = gc.Gen0Collections,
                    Gen1 = gc.Gen1Collections,
                    Gen2 = gc.Gen2Collections,
                    MedianNs = times.Length == 0 ? 0 : times[times.Length / 2],
                };
            }).ToArray(),
        }).ToArray();
        await File.WriteAllTextAsync(path, JsonSerializer.Serialize(new { Versions = Versions.Current, Benchmarks = benchmarks }, Cli.Json));
    }

    static bool IsGcLine(string line) => line.StartsWith("// GC: ");

    internal static DocumentStore Setup(string schema)
    {
        Versions.Verify();
        Console.WriteLine($"// marten {Versions.Current.Marten}, npgsql {Versions.Current.Npgsql}");
        return Db.FreshStoreAsync(Db.Connection, schema).GetAwaiter().GetResult();
    }

    internal static void Check(long actual, long expected, string what)
    {
        if (actual != expected) throw new InvalidOperationException($"{what}: {actual}, expected {expected}");
    }
}

/// <summary>Append K events to an existing stream with an expected version.</summary>
public class AppendBench
{
    const string Schema = "mf_bench_append";
    static readonly Guid Stream = Data.StreamId(0);
    DocumentStore store = null!;
    object[] events = [];
    long version;

    [Params(1, 3, 10)] public int K;
    [Params(256, 4096, 102400)] public int BodyBytes;

    [GlobalSetup]
    public void Setup()
    {
        store = Bench.Setup(Schema);
        var seed = Workload.W.Seed;
        Ops.StartStreamAsync(store, Stream, Data.Events(seed, 0, 0, 1, BodyBytes)).GetAwaiter().GetResult();
        events = Data.Events(seed, 0, 1, K, BodyBytes);
    }

    [IterationSetup]
    public void Reset()
    {
        CheckStream();
        Db.ResetStreamsAsync(Db.Connection, Schema, 1).GetAwaiter().GetResult();
        version = 1;
    }

    [Benchmark]
    public Task Append()
    {
        version += K;
        return Ops.AppendAsync(store, Stream, version, events);
    }

    [GlobalCleanup]
    public void Cleanup()
    {
        CheckStream();
        store.Dispose();
    }

    // The previous iteration's appends all landed.
    void CheckStream() => Bench.Check(
        Db.ScalarAsync(Db.Connection, $"select version from {Schema}.mt_streams where id = '{Stream}'").GetAwaiter().GetResult(),
        version == 0 ? 1 : version, "stream version");
}

/// <summary>FetchForWriting on a live aggregate of N events, then append W's events and save.</summary>
public class FetchForWritingBench
{
    const string Schema = "mf_bench_fetch";
    DocumentStore store = null!;
    object[] events = [];
    int op;

    [Params(10, 100, 1000)] public int N;

    [GlobalSetup]
    public void Setup()
    {
        store = Bench.Setup(Schema);
        var w = Workload.W;
        for (var i = 0; i < Bench.MaxOpsPerIteration; i++)
            Ops.StartStreamAsync(store, Data.StreamId(i), Data.Events(w.Seed, i, 0, N, w.EventBodyBytes)).GetAwaiter().GetResult();
        events = Data.Events(w.Seed, Bench.MaxOpsPerIteration, N, w.EventsPerCommand, w.EventBodyBytes);
    }

    [IterationSetup]
    public void Reset()
    {
        CheckStreams();
        Db.ResetStreamsAsync(Db.Connection, Schema, N).GetAwaiter().GetResult();
        op = 0;
    }

    [Benchmark]
    public async Task FetchForWritingAndAppend()
    {
        if (op == Bench.MaxOpsPerIteration) throw new InvalidOperationException("More operations per iteration than seeded streams");
        Bench.Check(await Ops.FetchForWritingAndAppendAsync(store, Data.StreamId(op++), events), N, "events folded");
    }

    [GlobalCleanup]
    public void Cleanup()
    {
        CheckStreams();
        store.Dispose();
    }

    // The previous iteration appended to exactly op streams.
    void CheckStreams() => Bench.Check(
        Db.ScalarAsync(Db.Connection, $"select count(*) from {Schema}.mt_streams where version = {N + events.Length}").GetAwaiter().GetResult(),
        op, "streams appended to");
}

/// <summary>AggregateStreamAsync over a stream of N events.</summary>
public class AggregateBench
{
    const string Schema = "mf_bench_aggregate";
    static readonly Guid Stream = Data.StreamId(0);
    DocumentStore store = null!;

    [Params(10, 100, 1000)] public int N;

    [GlobalSetup]
    public void Setup()
    {
        store = Bench.Setup(Schema);
        var w = Workload.W;
        Ops.StartStreamAsync(store, Stream, Data.Events(w.Seed, 0, 0, N, w.EventBodyBytes)).GetAwaiter().GetResult();
    }

    [Benchmark]
    public async Task Aggregate() => Bench.Check(await Ops.AggregateAsync(store, Stream), N, "events folded");

    [GlobalCleanup]
    public void Cleanup() => store.Dispose();
}

/// <summary>Upsert one existing document of about DocumentBytes.</summary>
public class UpsertBench
{
    const string Schema = "mf_bench_upsert";
    DocumentStore store = null!;
    GrainDocument document = null!;

    [Params(2048, 102400)] public int DocumentBytes;

    [GlobalSetup]
    public void Setup()
    {
        store = Bench.Setup(Schema);
        document = Data.Document(Workload.W.Seed, 0, DocumentBytes);
        Ops.UpsertAsync(store, document).GetAwaiter().GetResult(); // the measured upserts update an existing row
    }

    [Benchmark]
    public Task Upsert() => Ops.UpsertAsync(store, document);

    [GlobalCleanup]
    public void Cleanup()
    {
        Bench.Check(Db.ScalarAsync(Db.Connection, $"select count(*) from {Schema}.mt_doc_graindocument").GetAwaiter().GetResult(), 1, "documents");
        store.Dispose();
    }
}
