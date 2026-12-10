using System.Diagnostics;
using NATS.Client.Core;
using NATS.Client.JetStream;
using NATS.Client.JetStream.Models;
using OpenTelemetry.Trace;

namespace Flow.Cluster;

public interface IProjectionGrain : IGrainWithStringKey
{
    Task Project();
    Task Apply();
}

public interface IHotGrain : IGrainWithStringKey
{
    Task<int> Touch();
}

public interface IInboxGrain : IGrainWithStringKey
{
    Task Touch();
}

public interface ICheckoutGrain : IGrainWithStringKey
{
    Task<CheckoutResult> Run(bool skipStuckStep);
}

public interface IOrderGrain : IGrainWithStringKey
{
    Task<int> Append(string fact);
    Task<int> Version();
    Task<int> Applied();
    Task<int> HoldApply();
}

public interface IGateGrain : IGrainWithStringKey
{
    Task Open();
    Task<bool> IsOpen();
}

public interface IRosterGrain : IGrainWithStringKey
{
    Task Join(string address, string[] domains);
    Task<RosterEntry[]> List();
}

[GenerateSerializer]
public sealed class RosterEntry
{
    [Id(0)] public string Address { get; set; } = "";
    [Id(1)] public string[] Domains { get; set; } = [];
}

[GenerateSerializer]
public sealed class ConsumerSnapshot
{
    [Id(0)] public string Name { get; set; } = "";
    [Id(1)] public long Pending { get; set; }
}

[GenerateSerializer]
public sealed class CheckoutResult
{
    [Id(0)] public string[] Steps { get; set; } = [];
    [Id(1)] public string? Skipped { get; set; }
}

public sealed class ProjectionGrain : Grain, IProjectionGrain
{
    readonly ClusterConfig _config;
    readonly TracerProvider _traces;

    public ProjectionGrain(ClusterConfig config, TracerProvider traces)
    {
        _config = config;
        _traces = traces;
    }

    public async Task Project()
    {
        if (!_config.Injections.SlowProjection)
            return;

        using (var activity = FlowTrace.Source.StartActivity("Project"))
        {
            activity?.SetTag(FlowTrace.Method, FlowTrace.ProjectionMethod);
            activity?.SetTag(FlowTrace.Service, "catalog");
            await Task.Delay(TimeSpan.FromMilliseconds(1200));
        }

        if (!_traces.ForceFlush(10_000))
            throw new InvalidOperationException("projection trace flush failed");
    }

    public async Task Apply()
    {
        if (!_config.Injections.SlowProjection)
            return;

        using (var activity = FlowTrace.Source.StartActivity("Project"))
        {
            activity?.SetTag(FlowTrace.Method, FlowTrace.ProjectionMethod);
            activity?.SetTag(FlowTrace.Service, "catalog");
            var applied = await GrainFactory.GetGrain<IOrderGrain>("order-1").HoldApply();
            activity?.SetTag(FlowTrace.Applied, applied);
        }

        if (!_traces.ForceFlush(10_000))
            throw new InvalidOperationException("projection trace flush failed");
    }
}

public sealed class HotGrain : Grain, IHotGrain
{
    int _calls;

    public async Task<int> Touch()
    {
        using var activity = FlowTrace.Source.StartActivity("touch");
        activity?.SetTag(FlowTrace.Method, "Flow.Cluster.IHotGrain/Touch");
        activity?.SetTag(FlowTrace.Key, this.GetPrimaryKeyString());
        activity?.SetTag(FlowTrace.Service, "inventory");
        await Task.Delay(TimeSpan.FromMilliseconds(40));
        _calls++;
        return _calls;
    }
}

public sealed class InboxGrain : Grain, IInboxGrain
{
    public Task Touch() => Task.CompletedTask;
}

public static class Backlog
{
    public const string Stream = "ORDERS";
    public const int Messages = 40;

    static readonly (string Name, bool Drain)[] Plans = [("idle-lane", true), ("lagging", false)];

    public static async Task<ConsumerSnapshot[]> Open(string natsUrl)
    {
        await using var connection = new NatsConnection(new NatsOpts { Url = natsUrl });
        var jetStream = new NatsJSContext(connection);
        await jetStream.CreateStreamAsync(new StreamConfig { Name = Stream, Subjects = ["orders.>"] });
        for (var index = 0; index < Messages; index++)
            await jetStream.PublishAsync($"orders.{index}", new byte[] { 1 });

        foreach (var plan in Plans)
            await jetStream.CreateOrUpdateConsumerAsync(Stream, new ConsumerConfig(plan.Name));

        foreach (var plan in Plans)
        {
            if (!plan.Drain)
                continue;
            var consumer = await jetStream.GetConsumerAsync(Stream, plan.Name);
            await foreach (var message in consumer.FetchAsync<byte[]>(new NatsJSFetchOpts
            {
                MaxMsgs = Messages,
                Expires = TimeSpan.FromSeconds(2),
            }))
            {
                await message.AckAsync();
            }
        }

        var snapshots = new List<ConsumerSnapshot>();
        await foreach (var consumer in jetStream.ListConsumersAsync(Stream))
        {
            await consumer.RefreshAsync();
            var info = consumer.Info;
            snapshots.Add(new ConsumerSnapshot
            {
                Name = info.Name ?? "",
                Pending = checked((long)info.NumPending),
            });
        }

        return snapshots.ToArray();
    }
}

public sealed class CheckoutGrain : Grain, ICheckoutGrain
{
    public static readonly string[] Steps = ["reserve", "pay", "ship"];
    public const int StuckIndex = 1;

    readonly ClusterConfig _config;
    readonly TracerProvider _traces;

    public CheckoutGrain(ClusterConfig config, TracerProvider traces)
    {
        _config = config;
        _traces = traces;
    }

    public async Task<CheckoutResult> Run(bool skipStuckStep)
    {
        var ran = new List<string>();
        string? skipped = null;
        using (var http = FlowTrace.Source.StartActivity("checkout", ActivityKind.Server))
        {
            http?.SetTag(FlowTrace.Service, "checkout");
            await Task.Delay(TimeSpan.FromMilliseconds(30));
            for (var index = 0; index < Steps.Length; index++)
            {
                if (skipStuckStep && _config.Injections.StuckSaga && index == StuckIndex)
                    skipped = Steps[index];
                else
                {
                    using var activity = FlowTrace.Source.StartActivity("step");
                    activity?.SetTag(FlowTrace.Method, Steps[index]);
                    activity?.SetTag(FlowTrace.Step, Steps[index]);
                    ran.Add(Steps[index]);
                }

                await Task.Delay(TimeSpan.FromMilliseconds(30));
            }

            using (var read = FlowTrace.Source.StartActivity("read", ActivityKind.Client))
            {
                read?.SetTag(FlowTrace.Method, FlowTrace.ReadMethod);
                read?.SetTag(FlowTrace.Service, "checkout");
                read?.SetTag(FlowTrace.Peer, "orders");
                await GrainFactory.GetGrain<IOrderGrain>("order-1").Version();
            }
        }

        if (!_traces.ForceFlush(10_000))
            throw new InvalidOperationException("checkout trace flush failed");
        return new CheckoutResult { Steps = ran.ToArray(), Skipped = skipped };
    }
}

public sealed class OrderGrain : Grain, IOrderGrain
{
    readonly List<string> _facts = [];
    int _applied;

    public Task<int> Append(string fact)
    {
        _facts.Add(fact);
        return Task.FromResult(_facts.Count);
    }

    public Task<int> Version() => Task.FromResult(_facts.Count);

    public Task<int> Applied() => Task.FromResult(_applied);

    public async Task<int> HoldApply()
    {
        var behind = Math.Max(0, _facts.Count - 1);
        await GrainFactory.GetGrain<IGateGrain>("apply").Open();
        await Task.Delay(TimeSpan.FromMilliseconds(1200));
        _applied = behind;
        return _applied;
    }
}

public sealed class GateGrain : Grain, IGateGrain
{
    bool _open;

    public Task Open()
    {
        _open = true;
        return Task.CompletedTask;
    }

    public Task<bool> IsOpen() => Task.FromResult(_open);
}

public sealed class RosterGrain : Grain, IRosterGrain
{
    readonly Dictionary<string, string[]> _silos = new(StringComparer.Ordinal);

    public Task Join(string address, string[] domains)
    {
        _silos[address] = domains.ToArray();
        return Task.CompletedTask;
    }

    public Task<RosterEntry[]> List()
    {
        var rows = new RosterEntry[_silos.Count];
        var index = 0;
        foreach (var (address, domains) in _silos)
        {
            rows[index++] = new RosterEntry { Address = address, Domains = domains };
        }

        return Task.FromResult(rows);
    }
}
