using System.Text.Json;
using Marten;
using NATS.Client.Core;
using NATS.Client.JetStream;
using NATS.Client.JetStream.Models;

namespace ReplayCheck.Silo;

public sealed record ProofSettings(string NatsUrl);

public sealed class ProofGate
{
    public int Code { get; set; } = 1;
}

public sealed class ProofWorker
{
    static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
    };

    static readonly JsonSerializerOptions WireJson = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    };

    static readonly AckOpts AckOnce = new() { DoubleAck = true };

    readonly IGrainFactory _grains;
    readonly IDocumentStore _store;
    readonly ProofSettings _settings;
    readonly ProofGate _gate;

    public ProofWorker(IGrainFactory grains, IDocumentStore store, ProofSettings settings, ProofGate gate)
    {
        _grains = grains;
        _store = store;
        _settings = settings;
        _gate = gate;
    }

    public async Task Execute(CancellationToken cancel)
    {
        try
        {
            var report = await Run(cancel);
            Console.Out.WriteLine(JsonSerializer.Serialize(report, Json));
            _gate.Code = 0;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Console.Error.WriteLine(ex);
            _gate.Code = 1;
        }
    }

    async Task<Report> Run(CancellationToken cancel)
    {
        await LedgerStore.Ensure(_store, cancel);
        await using var connection = new NatsConnection(new NatsOpts
        {
            Url = _settings.NatsUrl,
            ConnectTimeout = TimeSpan.FromSeconds(5),
        });
        await connection.ConnectAsync();
        var version = connection.ServerInfo?.Version ?? throw new InvalidOperationException("JetStream server sent no version");
        if (version != "2.15.3")
            throw new InvalidOperationException($"JetStream server {version} is not 2.15.3");
        var jetstream = new NatsJSContext(connection);
        var token = Guid.NewGuid().ToString("N")[..12];
        var redelivery = await Redelivery(jetstream, token, cancel);
        var late = await Late(jetstream, token, cancel);
        var rebuild = await Rebuild(jetstream, token, cancel);
        var merge = await Merge(jetstream, token, cancel);
        return new Report(
            version,
            redelivery.Before,
            redelivery.Row.Captured,
            redelivery.Row.Refunded,
            redelivery.Row.Net,
            redelivery.Attempts,
            late.Row.Captured,
            late.Row.Refunded,
            late.Row.Net,
            late.Ids,
            late.Attempts,
            rebuild.Whole.Captured,
            rebuild.Whole.Refunded,
            rebuild.Whole.Net,
            rebuild.Versions,
            rebuild.Guard.Captured,
            rebuild.Guard.Refunded,
            rebuild.Guard.Net,
            rebuild.Guard.Version,
            rebuild.RebuildApplied,
            redelivery.GrainCaptured,
            redelivery.GrainRefunded,
            redelivery.GrainNet,
            redelivery.GrainEvents,
            redelivery.GrainNets,
            merge.Arrival.Captured,
            merge.Arrival.Due,
            merge.Arrival.State,
            merge.Ordered.Captured,
            merge.Ordered.Due,
            merge.Ordered.State,
            merge.Order,
            "rd" + token,
            "lt" + token,
            "rb" + token,
            "ledger");
    }

    async Task<RedeliveryResult> Redelivery(NatsJSContext jetstream, string token, CancellationToken cancel)
    {
        var subject = "rd." + token;
        await Consumer(jetstream, "rd" + token, subject, "ledger", cancel);
        foreach (var e in LedgerMath.Stream)
            await Publish(jetstream, subject, e, cancel);
        var consumer = await jetstream.GetConsumerAsync("rd" + token, "ledger", cancel);
        var row = Ledger.Empty;
        var seen = new HashSet<string>();
        int? before = null;
        var attempts = new List<int>();
        var grainNets = new List<int>();
        FoldResult? last = null;
        var skipped = false;
        var grain = _grains.GetGrain<ILedgerGrain>("order-7");
        var deliveries = 0;
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(15);
        while (deliveries < LedgerMath.Stream.Length + 1)
        {
            if (DateTime.UtcNow > deadline)
                throw new TimeoutException("JetStream did not redeliver the unacked capture");
            INatsJSMsg<byte[]>? message = null;
            await foreach (var item in consumer.FetchNoWaitAsync<byte[]>(new NatsJSFetchOpts { MaxMsgs = 1 }, cancellationToken: cancel))
                message = item;
            if (message is null)
            {
                await Task.Delay(TimeSpan.FromMilliseconds(50), cancel);
                continue;
            }
            deliveries++;
            var delivery = ParseLedger(message);
            if (delivery.Event.Id == LedgerMath.Captured.Id)
                attempts.Add(delivery.Attempt);
            if (seen.Contains(delivery.Event.Id) && before is null)
                before = row.Net;
            row = LedgerMath.Add(row, delivery.Event);
            seen.Add(delivery.Event.Id);
            last = await grain.Wake().WaitAsync(TimeSpan.FromSeconds(10), cancel);
            grainNets.Add(last.Net);
            if (delivery.Event.Id == LedgerMath.Captured.Id && delivery.Attempt == 1 && !skipped)
            {
                skipped = true;
                continue;
            }
            await Ack(message, cancel);
        }
        if (before is null || last is null || attempts.Count != 2)
            throw new InvalidOperationException("durable consumer did not redeliver the unacked capture");
        return new RedeliveryResult(before.Value, row, attempts, last.Captured, last.Refunded, last.Net, last.Events, grainNets);
    }

    async Task<LateResult> Late(NatsJSContext jetstream, string token, CancellationToken cancel)
    {
        var subject = "lt." + token;
        var consumer = await Consumer(jetstream, "lt" + token, subject, "late", cancel);
        var row = Ledger.Empty;
        var ids = new List<string>();
        var attempts = new List<int>();
        foreach (var e in new[] { LedgerMath.Refunded, LedgerMath.Authorized, LedgerMath.Captured })
        {
            await Publish(jetstream, subject, e, cancel);
            var message = await Next(consumer, cancel);
            var delivery = ParseLedger(message);
            ids.Add(delivery.Event.Id);
            attempts.Add(delivery.Attempt);
            row = LedgerMath.ApplyIfNewer(row, delivery.Event);
            await Ack(message, cancel);
        }
        return new LateResult(row, ids, attempts);
    }

    async Task<RebuildResult> Rebuild(NatsJSContext jetstream, string token, CancellationToken cancel)
    {
        var subject = "rb." + token;
        var stream = "rb" + token;
        await Consumer(jetstream, stream, subject, "live", cancel);
        foreach (var e in LedgerMath.Stream)
            await Publish(jetstream, subject, e, cancel);
        var whole = Ledger.Empty;
        var guard = Ledger.Empty;
        var versions = new List<int>();
        var live = await jetstream.GetConsumerAsync(stream, "live", cancel);
        for (var i = 0; i < LedgerMath.Stream.Length; i++)
        {
            var message = await Next(live, cancel);
            var delivery = ParseLedger(message);
            whole = LedgerMath.Image(delivery.Event);
            versions.Add(whole.Version);
            guard = LedgerMath.ApplyIfNewer(guard, delivery.Event);
            await Ack(message, cancel);
        }
        var applied = 0;
        var rebuild = await Consumer(jetstream, stream, subject, "rebuild", cancel);
        for (var i = 0; i < LedgerMath.Stream.Length; i++)
        {
            var message = await Next(rebuild, cancel);
            var delivery = ParseLedger(message);
            var next = LedgerMath.ApplyIfNewer(guard, delivery.Event);
            if (next != guard)
                applied++;
            guard = next;
            whole = LedgerMath.Image(delivery.Event);
            versions.Add(whole.Version);
            await Ack(message, cancel);
        }
        return new RebuildResult(whole, versions, guard, applied);
    }

    async Task<MergeResult> Merge(NatsJSContext jetstream, string token, CancellationToken cancel)
    {
        var orders = "ord." + token;
        var payments = "pay." + token;
        var orderConsumer = await Consumer(jetstream, "or" + token, orders, "orders", cancel);
        var paymentConsumer = await Consumer(jetstream, "pa" + token, payments, "payments", cancel);
        await Publish(jetstream, payments, LedgerMath.Payment, cancel);
        var payment = await TakeMerge(paymentConsumer, cancel);
        await Publish(jetstream, orders, LedgerMath.Placed, cancel);
        await Publish(jetstream, orders, LedgerMath.Accepted, cancel);
        var placed = await TakeMerge(orderConsumer, cancel);
        var accepted = await TakeMerge(orderConsumer, cancel);
        var received = new[] { payment, placed, accepted };
        var arrival = OrderRow.Empty;
        foreach (var e in received)
            arrival = LedgerMath.Apply(arrival, e);
        var ordered = LedgerMath.ApplyInVersionOrder(received);
        return new MergeResult(arrival, ordered, received.Select(e => e.Id).ToArray());
    }

    static async Task<INatsJSConsumer> Consumer(NatsJSContext jetstream, string stream, string subject, string durable, CancellationToken cancel)
    {
        await jetstream.CreateOrUpdateStreamAsync(new StreamConfig(stream, [subject])
        {
            Storage = StreamConfigStorage.Memory,
        }, cancel);
        await jetstream.CreateOrUpdateConsumerAsync(stream, new ConsumerConfig(durable)
        {
            AckPolicy = ConsumerConfigAckPolicy.Explicit,
            AckWait = TimeSpan.FromSeconds(1),
            MaxDeliver = 2,
            FilterSubject = subject,
            DeliverPolicy = ConsumerConfigDeliverPolicy.All,
        }, cancel);
        return await jetstream.GetConsumerAsync(stream, durable, cancel);
    }

    static async Task Publish(NatsJSContext jetstream, string subject, LedgerEvent e, CancellationToken cancel)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(new Wire(e.Id, e.Version, e.Kind.ToString(), e.Amount), WireJson);
        var ack = await jetstream.PublishAsync(subject, bytes, cancellationToken: cancel);
        if (ack.Seq == 0)
            throw new InvalidOperationException($"JetStream did not store {subject}");
    }

    static async Task Publish(NatsJSContext jetstream, string subject, MergeEvent e, CancellationToken cancel)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(new Wire(e.Id, e.Version, e.Kind.ToString(), e.Amount), WireJson);
        var ack = await jetstream.PublishAsync(subject, bytes, cancellationToken: cancel);
        if (ack.Seq == 0)
            throw new InvalidOperationException($"JetStream did not store {subject}");
    }

    static async Task<INatsJSMsg<byte[]>> Next(INatsJSConsumer consumer, CancellationToken cancel)
    {
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(15);
        while (DateTime.UtcNow < deadline)
        {
            cancel.ThrowIfCancellationRequested();
            INatsJSMsg<byte[]>? found = null;
            await foreach (var message in consumer.FetchNoWaitAsync<byte[]>(new NatsJSFetchOpts { MaxMsgs = 1 }, cancellationToken: cancel))
                found = message;
            if (found is not null)
                return found;
            await Task.Delay(TimeSpan.FromMilliseconds(50), cancel);
        }
        throw new TimeoutException("JetStream did not deliver the next message");
    }

    static async Task<MergeEvent> TakeMerge(INatsJSConsumer consumer, CancellationToken cancel)
    {
        var message = await Next(consumer, cancel);
        var wire = Read(message);
        if (!Enum.TryParse<MergeKind>(wire.Kind, out var kind))
            throw new InvalidOperationException($"delivery kind {wire.Kind} is not a merge event");
        await Ack(message, cancel);
        return new MergeEvent(wire.Id, wire.Version, kind, wire.Amount);
    }

    static Delivery ParseLedger(INatsJSMsg<byte[]> message)
    {
        var wire = Read(message);
        if (!Enum.TryParse<LedgerKind>(wire.Kind, out var kind))
            throw new InvalidOperationException($"delivery kind {wire.Kind} is not a ledger event");
        var attempt = message.Metadata?.NumDelivered ?? throw new InvalidOperationException("delivery has no metadata");
        if (attempt is 0 or > int.MaxValue)
            throw new InvalidOperationException($"delivery attempt {attempt} is not usable");
        return new Delivery(new LedgerEvent(wire.Id, wire.Version, kind, wire.Amount), (int)attempt);
    }

    static Wire Read(INatsJSMsg<byte[]> message)
    {
        if (message.Data is not { Length: > 0 } data)
            throw new InvalidOperationException("delivery has no payload");
        return JsonSerializer.Deserialize<Wire>(data, WireJson) ?? throw new InvalidOperationException("delivery payload is empty");
    }

    static async Task Ack(INatsJSMsg<byte[]> message, CancellationToken cancel)
    {
        await message.AckAsync(AckOnce, cancel);
        try
        {
            await message.AckAsync(AckOnce, cancel);
        }
        catch (Exception ex) when (ex.Message.Contains("already", StringComparison.OrdinalIgnoreCase))
        {
        }
    }

    sealed record Wire(string Id, int Version, string Kind, int Amount);

    readonly record struct Delivery(LedgerEvent Event, int Attempt);

    sealed record RedeliveryResult(
        int Before,
        Ledger Row,
        IReadOnlyList<int> Attempts,
        int GrainCaptured,
        int GrainRefunded,
        int GrainNet,
        int GrainEvents,
        IReadOnlyList<int> GrainNets);

    sealed record LateResult(Ledger Row, IReadOnlyList<string> Ids, IReadOnlyList<int> Attempts);

    sealed record RebuildResult(Ledger Whole, IReadOnlyList<int> Versions, Ledger Guard, int RebuildApplied);

    sealed record MergeResult(OrderRow Arrival, OrderRow Ordered, IReadOnlyList<string> Order);

    sealed record Report(
        string Server,
        int UnguardedBefore,
        int UnguardedCaptured,
        int UnguardedRefunded,
        int UnguardedNet,
        IReadOnlyList<int> E2Attempts,
        int WatermarkCaptured,
        int WatermarkRefunded,
        int WatermarkNet,
        IReadOnlyList<string> LateIds,
        IReadOnlyList<int> LateAttempts,
        int WholeCaptured,
        int WholeRefunded,
        int WholeNet,
        IReadOnlyList<int> WholeVersions,
        int GuardCaptured,
        int GuardRefunded,
        int GuardNet,
        int GuardVersion,
        int GuardRebuildApplied,
        int GrainCaptured,
        int GrainRefunded,
        int GrainNet,
        int GrainEvents,
        IReadOnlyList<int> GrainNets,
        int ArrivalCaptured,
        int ArrivalDue,
        string ArrivalState,
        int MergeCaptured,
        int MergeDue,
        string MergeState,
        IReadOnlyList<string> ReceiveOrder,
        string RedeliveryStream,
        string LateStream,
        string RebuildStream,
        string RedeliveryConsumer);
}
