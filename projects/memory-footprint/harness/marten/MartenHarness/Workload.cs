namespace MartenHarness;

/// <summary>
/// The workload parameters. <see cref="W"/> is model W from notes/marten.md, which is an
/// assumption until the owner's numbers replace it. W names no concurrency, so 8 (one
/// worker per core on the M3) is this harness's assumption.
/// </summary>
public sealed record Workload(
    int EventsPerCommand,
    int EventBodyBytes,
    int StreamLength,
    int DocumentBytes,
    int Concurrency,
    int Seed)
{
    public static Workload W { get; } = new(
        EventsPerCommand: 2,
        EventBodyBytes: 500,
        StreamLength: 100,
        DocumentBytes: 2048,
        Concurrency: 8,
        Seed: 20261201);
}

public sealed record GrainEvent(int Index, string Data);

/// <summary>A live aggregate, folded from <see cref="GrainEvent"/>s.</summary>
public sealed class GrainState
{
    public Guid Id { get; set; }
    public long Version { get; set; }
    public int Count { get; set; }

    public void Apply(GrainEvent e) => Count++;
}

public sealed class GrainDocument
{
    public Guid Id { get; set; }
    public string Data { get; set; } = "";
}

/// <summary>Deterministic ids and payloads: the same seed and index give the same bytes in every run.</summary>
public static class Data
{
    // JSON around the payload text, so a body of n bytes serializes to about n bytes.
    const int EventOverhead = 21;
    const int DocumentOverhead = 56;
    const string Alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789-_";

    public static Guid StreamId(int index) => new($"5eed0000-0000-4000-8000-{index:x12}");

    public static Guid DocumentId(int index) => new($"d0c00000-0000-4000-8000-{index:x12}");

    /// <summary>Events <paramref name="first"/> to first + count - 1 of stream <paramref name="stream"/>.</summary>
    public static object[] Events(int seed, int stream, int first, int count, int bodyBytes)
    {
        var events = new object[count];
        for (var i = 0; i < count; i++)
        {
            var index = first + i;
            events[i] = new GrainEvent(index, Text(seed, stream * 1_000_003 + index, bodyBytes - EventOverhead));
        }
        return events;
    }

    public static GrainDocument Document(int seed, int index, int bytes) =>
        new() { Id = DocumentId(index), Data = Text(seed, -1 - index, bytes - DocumentOverhead) };

    static string Text(int seed, int salt, int length)
    {
        var random = new Random(unchecked(seed * 31 + salt));
        return string.Create(Math.Max(length, 1), random, static (chars, rng) =>
        {
            for (var i = 0; i < chars.Length; i++) chars[i] = Alphabet[rng.Next(Alphabet.Length)];
        });
    }
}
