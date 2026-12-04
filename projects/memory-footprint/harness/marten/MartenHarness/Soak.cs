using System.Diagnostics;
using System.Runtime;
using System.Runtime.InteropServices;
using System.Text.Json;
using Marten;

namespace MartenHarness;

/// <summary>
/// Counters cover the measured window only, after a fixed warm-up, so one-time costs such as
/// Marten's runtime code generation stay out of them. The heap and LOH sizes are read after a
/// forced compacting full collection with the store still alive, as a running host holds it.
/// </summary>
public sealed record SoakResult(
    Versions Versions,
    Workload Workload,
    bool ServerGc,
    int WarmupCommandsPerWorker,
    double DurationSeconds,
    long Commands,
    long TotalAllocatedBytes,
    long AllocatedBytesPerCommand,
    int Gen0Collections,
    int Gen1Collections,
    int Gen2Collections,
    long HeapSizeAfterFullGcBytes,
    long LohSizeAfterFullGcBytes,
    long PeakWorkingSetBytes,
    long ProcessPeakWorkingSetBytes);

public static class Soak
{
    const string Schema = "mf_soak";
    const int WarmupCommandsPerWorker = 50;
    const int LargeObjectHeap = 3;

    /// <summary>Each worker is one grain: it owns one stream and runs commands back to back.</summary>
    public static async Task RunAsync(string connection, Workload w, TimeSpan duration, string output)
    {
        using var store = await Db.FreshStoreAsync(connection, Schema);
        var workers = new Worker[w.Concurrency];
        for (var i = 0; i < workers.Length; i++)
        {
            var stream = Data.StreamId(i);
            await Ops.StartStreamAsync(store, stream, Data.Events(w.Seed, i, 0, w.StreamLength, w.EventBodyBytes));
            var document = Data.Document(w.Seed, i, w.DocumentBytes);
            document.Id = stream;
            workers[i] = new Worker(store, stream, w.StreamLength,
                Data.Events(w.Seed, i, w.StreamLength, w.EventsPerCommand, w.EventBodyBytes), document);
        }

        await Task.WhenAll(workers.Select(worker => Task.Run(() => worker.RunAsync(() => worker.Commands < WarmupCommandsPerWorker))));
        foreach (var worker in workers) worker.Commands = 0;

        var gen0 = GC.CollectionCount(0);
        var gen1 = GC.CollectionCount(1);
        var gen2 = GC.CollectionCount(2);
        var allocated = GC.GetTotalAllocatedBytes(precise: true);
        var clock = Stopwatch.StartNew();

        using var sampling = new CancellationTokenSource();
        var peak = SamplePeakWorkingSetAsync(sampling.Token);
        await Task.WhenAll(workers.Select(worker => Task.Run(() => worker.RunAsync(() => clock.Elapsed < duration))));
        var elapsed = clock.Elapsed;
        var allocatedBytes = GC.GetTotalAllocatedBytes(precise: true) - allocated;
        var collections = (GC.CollectionCount(0) - gen0, GC.CollectionCount(1) - gen1, GC.CollectionCount(2) - gen2);
        await sampling.CancelAsync();
        var peakWorkingSet = await peak;

        GC.Collect(2, GCCollectionMode.Forced, blocking: true, compacting: true);
        GC.WaitForPendingFinalizers();
        GC.Collect(2, GCCollectionMode.Forced, blocking: true, compacting: true);
        var heap = GC.GetGCMemoryInfo(GCKind.FullBlocking);
        GC.KeepAlive(store);

        var commands = workers.Sum(worker => worker.Commands);
        var result = new SoakResult(
            Versions.Current, w, GCSettings.IsServerGC, WarmupCommandsPerWorker,
            elapsed.TotalSeconds, commands, allocatedBytes, allocatedBytes / Math.Max(commands, 1),
            collections.Item1, collections.Item2, collections.Item3,
            heap.HeapSizeBytes, heap.GenerationInfo[LargeObjectHeap].SizeAfterBytes,
            peakWorkingSet, ProcessPeakWorkingSet());
        await File.WriteAllTextAsync(output, JsonSerializer.Serialize(result, Cli.Json));
    }

    sealed class Worker(IDocumentStore store, Guid stream, long version, object[] events, GrainDocument document)
    {
        public long Commands;

        public async Task RunAsync(Func<bool> keepGoing)
        {
            while (keepGoing())
            {
                version += events.Length;
                await Ops.CommandAsync(store, stream, version, events, document);
                Commands++;
            }
        }
    }

    /// <summary>The largest working set seen during the window, sampled every 50 ms.</summary>
    static async Task<long> SamplePeakWorkingSetAsync(CancellationToken stop)
    {
        var peak = Environment.WorkingSet;
        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(50));
        try
        {
            while (await timer.WaitForNextTickAsync(stop)) peak = Math.Max(peak, Environment.WorkingSet);
        }
        catch (OperationCanceledException)
        {
        }
        return Math.Max(peak, Environment.WorkingSet);
    }

    /// <summary>The OS's peak resident set for the whole process, startup included. macOS reports 0 through Process.PeakWorkingSet64.</summary>
    static long ProcessPeakWorkingSet()
    {
        if (OperatingSystem.IsWindows()) return Process.GetCurrentProcess().PeakWorkingSet64;
        var usage = new long[18]; // struct rusage: two 16-byte timevals, then ru_maxrss
        if (getrusage(0, usage) != 0) return 0;
        return OperatingSystem.IsMacOS() ? usage[4] : usage[4] * 1024; // macOS reports bytes, Linux kilobytes
    }

    [DllImport("libc", SetLastError = true)]
    static extern int getrusage(int who, long[] usage);
}
