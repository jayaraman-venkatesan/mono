using System.Reflection;
using System.Runtime.InteropServices;

namespace MartenHarness;

/// <summary>The code a run measured, read from the loaded assemblies rather than from the build.</summary>
public sealed record Versions(string Marten, string Npgsql, string Runtime, string? MartenSource)
{
    public static Versions Current { get; } = new(
        Informational(typeof(global::Marten.DocumentStore).Assembly),
        Informational(typeof(global::Npgsql.NpgsqlConnection).Assembly),
        RuntimeInformation.FrameworkDescription,
        typeof(Versions).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
            .FirstOrDefault(a => a.Key == "MartenSource")?.Value is { Length: > 0 } source ? source : null);

    const string ExpectMarten = "MF_EXPECT_MARTEN";
    const string ExpectNpgsql = "MF_EXPECT_NPGSQL";

    /// <summary>Environment that makes a child process check it loaded the same Marten and Npgsql as this one.</summary>
    public IEnumerable<(string Name, string Value)> Expectation() => [(ExpectMarten, Marten), (ExpectNpgsql, Npgsql)];

    /// <summary>Throws when the expectation set by a parent process does not match this process.</summary>
    public static void Verify()
    {
        Check(ExpectMarten, Current.Marten);
        Check(ExpectNpgsql, Current.Npgsql);

        static void Check(string name, string actual)
        {
            var expected = Environment.GetEnvironmentVariable(name);
            if (expected is not null && expected != actual)
                throw new InvalidOperationException($"{name}: expected {expected}, loaded {actual}");
        }
    }

    static string Informational(Assembly assembly) =>
        assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
        ?? assembly.GetName().Version?.ToString()
        ?? "unknown";
}
