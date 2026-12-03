using System.Reflection;
using System.Text.Json;

namespace MartenHarness.Tests;

public sealed class SoakTests(Database db)
{
    [Fact]
    public async Task Soak_writes_every_field()
    {
        _ = db;
        var path = Path.Combine(Path.GetTempPath(), $"mf-soak-{Guid.NewGuid():N}.json");
        try
        {
            Assert.Equal(0, await Cli.RunAsync(["soak", "--duration", "3", "--out", path]));

            using var json = JsonDocument.Parse(await File.ReadAllTextAsync(path, TestContext.Current.CancellationToken));
            var root = json.RootElement;
            // The versions of the assemblies this process loaded, so the test also holds for a fork build.
            Assert.Equal(Informational(typeof(Marten.DocumentStore)), root.GetProperty("versions").GetProperty("marten").GetString());
            Assert.Equal(Informational(typeof(Npgsql.NpgsqlConnection)), root.GetProperty("versions").GetProperty("npgsql").GetString());
            Assert.Equal(Workload.W.Concurrency, root.GetProperty("workload").GetProperty("concurrency").GetInt32());
            foreach (var name in (string[])["durationSeconds", "commands", "totalAllocatedBytes", "allocatedBytesPerCommand",
                         "gen0Collections", "heapSizeAfterFullGcBytes", "peakWorkingSetBytes", "processPeakWorkingSetBytes"])
                Assert.True(root.GetProperty(name).GetDouble() > 0, $"{name} is not positive");
            // A three-second window may see no gen1 or gen2 collection, and a heap may hold no large object.
            foreach (var name in (string[])["gen1Collections", "gen2Collections", "lohSizeAfterFullGcBytes"])
                Assert.True(root.GetProperty(name).GetDouble() >= 0, $"{name} is negative");
        }
        finally
        {
            File.Delete(path);
        }
    }

    static string? Informational(Type type) =>
        type.Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
}
