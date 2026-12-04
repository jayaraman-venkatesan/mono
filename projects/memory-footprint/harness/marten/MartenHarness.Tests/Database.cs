using System.Diagnostics;
using MartenHarness;

[assembly: AssemblyFixture(typeof(MartenHarness.Tests.Database))]
[assembly: CollectionBehavior(DisableTestParallelization = true)]

namespace MartenHarness.Tests;

/// <summary>Starts the harness's PostgreSQL container once for the test run; db.sh start is idempotent.</summary>
public sealed class Database : IAsyncLifetime
{
    public string Connection => Db.Connection;

    public async ValueTask InitializeAsync()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "db.sh"))) dir = dir.Parent;
        if (dir is null) throw new InvalidOperationException("db.sh not found above " + AppContext.BaseDirectory);

        using var process = Process.Start(new ProcessStartInfo("bash", ["db.sh", "start"]) { WorkingDirectory = dir.FullName })!;
        await process.WaitForExitAsync();
        if (process.ExitCode != 0) throw new InvalidOperationException($"db.sh start exited with {process.ExitCode}");
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}
