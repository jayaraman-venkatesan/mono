using Marten;

namespace MartenHarness;

/// <summary>
/// Each operation as an Orleans grain runs it: open a lightweight session, act, save, dispose.
/// The benchmarks, the soak and the recorder all call these, so they measure the same code.
/// </summary>
public static class Ops
{
    public static async Task StartStreamAsync(IDocumentStore store, Guid stream, object[] events)
    {
        await using var session = store.LightweightSession();
        session.Events.StartStream<GrainState>(stream, events);
        await session.SaveChangesAsync();
    }

    /// <summary>Appends to an existing stream; Marten rejects the save unless the stream ends at <paramref name="expectedVersion"/>.</summary>
    public static async Task AppendAsync(IDocumentStore store, Guid stream, long expectedVersion, object[] events)
    {
        await using var session = store.LightweightSession();
        session.Events.Append(stream, expectedVersion, events);
        await session.SaveChangesAsync();
    }

    /// <summary>Folds the stream live, appends, saves. Returns how many events were folded.</summary>
    public static async Task<int> FetchForWritingAndAppendAsync(IDocumentStore store, Guid stream, object[] events)
    {
        await using var session = store.LightweightSession();
        var writable = await session.Events.FetchForWriting<GrainState>(stream);
        var folded = writable.Aggregate?.Count ?? 0;
        writable.AppendMany(events);
        await session.SaveChangesAsync();
        return folded;
    }

    /// <summary>Returns how many events were folded.</summary>
    public static async Task<int> AggregateAsync(IDocumentStore store, Guid stream)
    {
        await using var session = store.LightweightSession();
        var state = await session.Events.AggregateStreamAsync<GrainState>(stream);
        return state?.Count ?? 0;
    }

    public static async Task UpsertAsync(IDocumentStore store, GrainDocument document)
    {
        await using var session = store.LightweightSession();
        session.Store(document);
        await session.SaveChangesAsync();
    }

    /// <summary>
    /// The soak's grain command under model W: append to an existing stream at an expected
    /// version and write the stream's projected document, in one save. The document stands
    /// in for W's async projection writes, which this harness does not run.
    /// </summary>
    public static async Task CommandAsync(IDocumentStore store, Guid stream, long expectedVersion, object[] events, GrainDocument document)
    {
        await using var session = store.LightweightSession();
        session.Events.Append(stream, expectedVersion, events);
        session.Store(document);
        await session.SaveChangesAsync();
    }
}
