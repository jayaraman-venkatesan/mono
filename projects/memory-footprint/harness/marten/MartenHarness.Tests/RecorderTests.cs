namespace MartenHarness.Tests;

public sealed class RecorderTests(Database db)
{
    [Fact]
    public async Task Two_runs_of_the_corpus_record_identical_bytes()
    {
        var first = await Recorder.RecordAsync(db.Connection, Corpus.Build(Workload.W));
        var second = await Recorder.RecordAsync(db.Connection, Corpus.Build(Workload.W));

        Assert.Contains("mt_quick_append_events", first);
        Assert.Contains(Data.StreamId(0).ToString(), first);
        Assert.Equal(first, second);
    }

    [Fact]
    public async Task Changing_one_event_body_changes_one_line()
    {
        var corpus = Corpus.Build(Workload.W);
        var altered = Corpus.Build(Workload.W);
        var index = altered.FindIndex(s => s is AppendStep);
        var append = (AppendStep)altered[index];
        var events = (object[])append.Events.Clone();
        var body = (GrainEvent)events[0];
        events[0] = body with { Data = (body.Data[0] == 'A' ? "B" : "A") + body.Data[1..] };
        altered[index] = append with { Events = events };

        var original = Lines(await Recorder.RecordAsync(db.Connection, corpus));
        var changed = Lines(await Recorder.RecordAsync(db.Connection, altered));

        Assert.Equal(original.Length, changed.Length);
        var differing = original.Zip(changed).Where(pair => pair.First != pair.Second).ToList();
        var line = Assert.Single(differing);
        Assert.Matches(@"^  \$\d+ jsonb\[\] ", line.First);
    }

    static string[] Lines(string text) => text.Split('\n');
}
