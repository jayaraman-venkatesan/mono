namespace MartenHarness;

/// <summary>One operation of the recorder corpus. Each step runs in its own session.</summary>
public abstract record Step;

public sealed record StartStreamStep(Guid Stream, object[] Events) : Step;

/// <summary><paramref name="ExpectedVersion"/> is the stream's version after the append, as Marten defines it.</summary>
public sealed record AppendStep(Guid Stream, long ExpectedVersion, object[] Events) : Step;

public sealed record FetchForWritingStep(Guid Stream, int ExpectedFolded, object[] Events) : Step;

public sealed record AggregateStep(Guid Stream, int ExpectedFolded) : Step;

public sealed record UpsertStep(GrainDocument Document) : Step;

public sealed record CommandStep(Guid Stream, long ExpectedVersion, object[] Events, GrainDocument Document) : Step;

/// <summary>A fixed corpus covering every benchmarked path and the soak command.</summary>
public static class Corpus
{
    public static List<Step> Build(Workload w)
    {
        var steps = new List<Step>();
        var stream = 0;

        foreach (var k in (int[])[1, 3, 10])
        foreach (var bytes in (int[])[256, 4096, 102400])
        {
            var id = Data.StreamId(stream);
            steps.Add(new StartStreamStep(id, Data.Events(w.Seed, stream, 0, 1, bytes)));
            steps.Add(new AppendStep(id, 1 + k, Data.Events(w.Seed, stream, 1, k, bytes)));
            stream++;
        }

        foreach (var n in (int[])[10, 100, 1000])
        {
            var id = Data.StreamId(stream);
            var k = w.EventsPerCommand;
            steps.Add(new StartStreamStep(id, Data.Events(w.Seed, stream, 0, n, w.EventBodyBytes)));
            steps.Add(new AggregateStep(id, n));
            steps.Add(new FetchForWritingStep(id, n, Data.Events(w.Seed, stream, n, k, w.EventBodyBytes)));
            steps.Add(new AggregateStep(id, n + k));
            stream++;
        }

        var document = 0;
        foreach (var bytes in (int[])[2048, 102400])
        {
            var doc = Data.Document(w.Seed, document++, bytes);
            steps.Add(new UpsertStep(doc)); // insert
            steps.Add(new UpsertStep(doc)); // update
        }

        var commandStream = Data.StreamId(stream);
        var commandDoc = Data.Document(w.Seed, document, w.DocumentBytes);
        commandDoc.Id = commandStream;
        steps.Add(new StartStreamStep(commandStream, Data.Events(w.Seed, stream, 0, w.StreamLength, w.EventBodyBytes)));
        steps.Add(new CommandStep(commandStream, w.StreamLength + w.EventsPerCommand,
            Data.Events(w.Seed, stream, w.StreamLength, w.EventsPerCommand, w.EventBodyBytes), commandDoc));

        return steps;
    }
}
