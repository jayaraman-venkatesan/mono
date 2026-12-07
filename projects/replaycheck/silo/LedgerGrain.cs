using JasperFx.Events;
using Marten;

namespace ReplayCheck.Silo;

public sealed record Authorized(string Id, int Amount);

public sealed record Captured(string Id, int Amount);

public sealed record Refunded(string Id, int Amount);

[GenerateSerializer]
public sealed class FoldResult
{
    [Id(0)] public int Captured { get; set; }
    [Id(1)] public int Refunded { get; set; }
    [Id(2)] public int Version { get; set; }
    [Id(3)] public int Events { get; set; }
    [Id(4)] public int Net { get; set; }
}

public interface ILedgerGrain : IGrainWithStringKey
{
    Task<FoldResult> Wake();
}

public sealed class LedgerGrain : Grain, ILedgerGrain
{
    public static readonly Guid StreamId = Guid.Parse("6f0c2a1e-4b7d-4e1a-9c3f-8a2b5d7e1c40");

    readonly IDocumentStore _store;

    public LedgerGrain(IDocumentStore store) => _store = store;

    public async Task<FoldResult> Wake()
    {
        var streamId = Guid.Parse(this.GetPrimaryKeyString());
        await using var session = _store.LightweightSession();
        var stored = await session.Events.FetchStreamAsync(streamId);
        var events = stored.Select(FromStored).ToArray();
        var row = LedgerMath.Fold(events);
        return new FoldResult
        {
            Captured = row.Captured,
            Refunded = row.Refunded,
            Version = row.Version,
            Events = events.Length,
            Net = row.Net,
        };
    }

    public static LedgerEvent FromStored(IEvent stored)
    {
        var version = checked((int)stored.Version);
        return stored.Data switch
        {
            Authorized e => new LedgerEvent(e.Id, version, LedgerKind.Authorized, e.Amount),
            Captured e => new LedgerEvent(e.Id, version, LedgerKind.Captured, e.Amount),
            Refunded e => new LedgerEvent(e.Id, version, LedgerKind.Refunded, e.Amount),
            _ => throw new InvalidOperationException($"Marten event {stored.DotNetTypeName} is not a ledger event"),
        };
    }
}

public static class LedgerStore
{
    public static async Task<IDocumentStore> Open(string connection, CancellationToken cancel)
    {
        var store = DocumentStore.For(options =>
        {
            options.Connection(connection);
            options.DatabaseSchemaName = "p" + Guid.NewGuid().ToString("N");
            options.Events.AddEventType<Authorized>();
            options.Events.AddEventType<Captured>();
            options.Events.AddEventType<Refunded>();
        });
        await store.Storage.ApplyAllConfiguredChangesToDatabaseAsync();
        await Ensure(store, cancel);
        return store;
    }

    public static async Task Ensure(IDocumentStore store, CancellationToken cancel)
    {
        await using var session = store.LightweightSession();
        var existing = await session.Events.FetchStreamAsync(LedgerGrain.StreamId, token: cancel);
        if (existing.Count == LedgerMath.Stream.Length)
            return;
        if (existing.Count != 0)
            throw new InvalidOperationException($"Marten stream has {existing.Count} events");
        session.Events.StartStream(
            LedgerGrain.StreamId,
            new Authorized(LedgerMath.Authorized.Id, LedgerMath.Authorized.Amount),
            new Captured(LedgerMath.Captured.Id, LedgerMath.Captured.Amount),
            new Refunded(LedgerMath.Refunded.Id, LedgerMath.Refunded.Amount));
        await session.SaveChangesAsync(cancel);
    }
}
