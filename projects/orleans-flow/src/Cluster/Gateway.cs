using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;

namespace Flow.Cluster;

sealed record SiloView(string Address, IReadOnlyList<string> Domains);

sealed record ConsumerView(string Name, long Pending);

sealed record ClusterStatus(
    IReadOnlyList<SiloView> Silos,
    string? HotKey,
    int HotCalls,
    IReadOnlyList<ConsumerView> Consumers,
    IReadOnlyList<string> CheckoutSteps,
    string? SkippedStep,
    int JournalVersion);

static class SiloStartup
{
    public static async Task Join(IServiceProvider services)
    {
        var local = services.GetRequiredService<ILocalSiloDetails>();
        var roster = services.GetRequiredService<IGrainFactory>().GetGrain<IRosterGrain>("roster");
        await roster.Join(local.SiloAddress.ToParsableString(), Domains.Names());
    }
}

static class GatewayWork
{
    public static async Task<ClusterStatus> Run(IServiceProvider services)
    {
        var config = services.GetRequiredService<ClusterConfig>();
        var grains = services.GetRequiredService<IGrainFactory>();
        var management = grains.GetGrain<IManagementGrain>(0);
        var roster = grains.GetGrain<IRosterGrain>("roster");
        var silos = await WaitForSilos(management, roster);

        if (config.Injections.SlowProjection)
        {
            var projections = new Task[5];
            for (var index = 0; index < projections.Length; index++)
                projections[index] = grains.GetGrain<IProjectionGrain>(index.ToString(CultureInfo.InvariantCulture)).Project();
            await Task.WhenAll(projections);
        }

        string? hotKey = null;
        var hotCalls = 0;
        if (config.Injections.HotGrain)
        {
            var plan = new (string Key, int Times)[] { ("a", 1), ("b", 1), ("c", 8) };
            foreach (var (key, times) in plan)
            {
                var count = 0;
                for (var call = 0; call < times; call++)
                    count = await grains.GetGrain<IHotGrain>(key).Touch();
                if (count > hotCalls)
                {
                    hotCalls = count;
                    hotKey = key;
                }
            }
        }

        ConsumerSnapshot[] snapshots = [];
        if (config.Injections.Backlog)
        {
            await grains.GetGrain<IInboxGrain>("inbox").Touch();
            snapshots = await Backlog.Open(config.NatsUrl);
        }
        var consumers = new ConsumerView[snapshots.Length];
        for (var index = 0; index < snapshots.Length; index++)
            consumers[index] = new ConsumerView(snapshots[index].Name, snapshots[index].Pending);

        await grains.GetGrain<IOrderGrain>("order-1").Version();
        var checkout = await RunCheckouts(grains);
        var order = grains.GetGrain<IOrderGrain>("order-1");
        await order.Append("opened");
        await order.Append("recorded");
        var version = await order.Version();

        return new ClusterStatus(
            silos,
            hotKey,
            hotCalls,
            consumers,
            checkout.Steps,
            checkout.Skipped,
            version);
    }

    static async Task<CheckoutResult> RunCheckouts(IGrainFactory grains)
    {
        const int traces = 8;
        CheckoutResult? skipped = null;
        for (var index = 0; index < traces; index++)
        {
            var result = await grains.GetGrain<ICheckoutGrain>(index.ToString(CultureInfo.InvariantCulture))
                .Run(index % 2 == 0);
            if (index % 2 == 0)
                skipped = result;
        }

        return skipped ?? throw new InvalidOperationException("checkout traces did not run");
    }

    static async Task<SiloView[]> WaitForSilos(IManagementGrain management, IRosterGrain roster)
    {
        var until = DateTime.UtcNow + TimeSpan.FromSeconds(150);
        SiloView[] silos = [];
        while (DateTime.UtcNow < until)
        {
            var hosts = await management.GetDetailedHosts(true);
            var live = new HashSet<string>(StringComparer.Ordinal);
            foreach (var host in hosts)
                live.Add(host.SiloAddress.ToParsableString());

            var rows = await roster.List();
            var joined = new List<SiloView>();
            foreach (var row in rows)
            {
                if (live.Contains(row.Address))
                    joined.Add(new SiloView(row.Address, row.Domains));
            }

            silos = joined.ToArray();
            if (silos.Length >= 10)
                return silos;
            await Task.Delay(200);
        }

        throw new InvalidOperationException($"joined silos {silos.Length}");
    }
}

sealed class StatusServer : IDisposable
{
    readonly HttpListener _listener = new();
    readonly CancellationTokenSource _stop = new();

    public static StatusServer Start(Uri url, ClusterStatus status)
    {
        var server = new StatusServer();
        server._listener.Prefixes.Add(url.AbsoluteUri.TrimEnd('/') + "/");
        server._listener.Start();
        _ = server.Loop(status);
        return server;
    }

    async Task Loop(ClusterStatus status)
    {
        var json = JsonSerializer.Serialize(status, new JsonSerializerOptions(JsonSerializerDefaults.Web));
        var body = Encoding.UTF8.GetBytes(json);
        while (!_stop.IsCancellationRequested)
        {
            HttpListenerContext context;
            try
            {
                context = await _listener.GetContextAsync().WaitAsync(_stop.Token);
            }
            catch (Exception)
            {
                break;
            }

            if (context.Request.HttpMethod == "GET" && context.Request.Url?.AbsolutePath == "/status")
            {
                context.Response.StatusCode = 200;
                context.Response.ContentType = "application/json; charset=utf-8";
                context.Response.ContentLength64 = body.Length;
                await context.Response.OutputStream.WriteAsync(body);
            }
            else
            {
                context.Response.StatusCode = 404;
            }

            context.Response.Close();
        }
    }

    public void Dispose()
    {
        _stop.Cancel();
        _listener.Close();
    }
}
