using System.Text.Encodings.Web;
using System.Text.Json;
using BenchmarkDotNet.Running;

namespace MartenHarness;

public static class Cli
{
    const string Usage = """
        usage:
          MartenHarness bench  --out DIR [--quick] [BenchmarkDotNet args, such as --filter *Append*]
          MartenHarness soak   --out FILE [--duration SECONDS]
          MartenHarness record --out FILE
          MartenHarness versions
        """;

    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    public static async Task<int> RunAsync(string[] args)
    {
        var command = args.FirstOrDefault();
        var rest = args.Skip(1).ToList();
        switch (command)
        {
            case "bench":
            {
                var quick = rest.Remove("--quick");
                var output = Required(rest, "--out");
                Directory.CreateDirectory(output);
                if (!rest.Contains("--filter")) rest.AddRange(["--filter", "*"]);
                var summaries = BenchmarkSwitcher.FromAssembly(typeof(Bench).Assembly)
                    .Run([.. rest], Bench.Config(quick, Path.Combine(output, "bench"))).ToList();
                await Bench.WriteLaunchesAsync(Path.Combine(output, "bench-launches.json"), summaries);
                return summaries.Count > 0 && summaries.All(s => !s.HasCriticalValidationErrors && s.Reports.All(r => r.Success)) ? 0 : 1;
            }
            case "soak":
                await Soak.RunAsync(Db.Connection, Workload.W,
                    TimeSpan.FromSeconds(double.Parse(Take(rest, "--duration") ?? "60")), Required(rest, "--out"));
                return 0;
            case "record":
            {
                var output = Required(rest, "--out");
                var text = await Recorder.RecordAsync(Db.Connection, Corpus.Build(Workload.W));
                await File.WriteAllTextAsync(output, text);
                var summary = new
                {
                    Versions = Versions.Current,
                    Lines = text.Count(c => c == '\n'),
                    Sha256 = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(text))),
                };
                await File.WriteAllTextAsync(Path.ChangeExtension(output, ".json"), JsonSerializer.Serialize(summary, Json));
                return 0;
            }
            case "versions":
                Console.WriteLine(JsonSerializer.Serialize(Versions.Current, Json));
                return 0;
            default:
                Console.Error.WriteLine(Usage);
                return 2;
        }
    }

    static string? Take(List<string> args, string name)
    {
        var i = args.IndexOf(name);
        if (i < 0) return null;
        if (i + 1 >= args.Count) throw new ArgumentException($"{name} needs a value");
        var value = args[i + 1];
        args.RemoveRange(i, 2);
        return value;
    }

    static string Required(List<string> args, string name) =>
        Take(args, name) ?? throw new ArgumentException($"{name} is required");
}
