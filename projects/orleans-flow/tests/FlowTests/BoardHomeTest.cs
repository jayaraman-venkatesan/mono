using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using DotNet.Testcontainers.Builders;
using Google.Protobuf;
using OpenTelemetry.Proto.Collector.Trace.V1;
using OpenTelemetry.Proto.Common.V1;
using OpenTelemetry.Proto.Trace.V1;
using OtelSpan = OpenTelemetry.Proto.Trace.V1.Span;

namespace FlowTests;

public sealed class BoardHomeTest
{
    [Fact(Timeout = 600_000)]
    public async Task Ten_by_five_cluster_shows_the_injections()
    {
        var cancel = TestContext.Current.CancellationToken;
        Environment.SetEnvironmentVariable("TESTCONTAINERS_RYUK_DISABLED", "true");
        var root = ProjectRoot();
        AssertNoZipkin(root);
        AssertBoardIgnoresInjections(root);
        AssertBoardNamesMethodsFromSpans(root);

        await using var nats = new ContainerBuilder("nats:2.15")
            .WithCommand("-js", "-m", "8222")
            .WithPortBinding(4222, true)
            .WithPortBinding(8222, true)
            .WithWaitStrategy(Wait.ForUnixContainer().UntilHttpRequestIsSucceeded(request =>
                request.ForPort(8222).ForPath("/healthz")))
            .Build();
        await nats.StartAsync(cancel);
        Assert.Contains("nats:2.15", nats.Image.FullName, StringComparison.Ordinal);

        var natsUrl = $"nats://127.0.0.1:{nats.GetMappedPublicPort(4222)}";
        var monitorUrl = $"http://127.0.0.1:{nats.GetMappedPublicPort(8222)}";
        var injections = Path.Combine(Path.GetTempPath(), $"orleans-flow-{Guid.NewGuid():N}.json");
        await File.WriteAllTextAsync(
            injections,
            """{"slowProjection":true,"hotGrain":true,"backlog":true,"stuckSaga":true}""",
            cancel);

        var boardProject = Path.Combine(root, "src", "Board", "Board.csproj");
        var clusterProject = Path.Combine(root, "src", "Cluster", "Cluster.csproj");
        Build(root, boardProject);
        Build(root, clusterProject);

        var board = $"http://127.0.0.1:{FreePort()}";
        var children = new List<Child>();
        try
        {
            var boardProcess = Start(root, boardProject, true, board, monitorUrl);
            children.Add(boardProcess);
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(5) };
            await WaitForBoard(http, board, boardProcess, cancel);

            var primarySilo = FreePort();
            var primaryGateway = FreePort();
            var primary = Start(
                root,
                clusterProject,
                true,
                "silo",
                board,
                injections,
                natsUrl,
                primarySilo.ToString(CultureInfo.InvariantCulture),
                primaryGateway.ToString(CultureInfo.InvariantCulture),
                primarySilo.ToString(CultureInfo.InvariantCulture));
            children.Add(primary);
            await WaitForPort(primarySilo, primary, cancel);

            var joined = new List<(Child Process, int Port)>();
            for (var index = 1; index < 10; index++)
            {
                var siloPort = FreePort();
                var gatewayPort = FreePort();
                var silo = Start(
                    root,
                    clusterProject,
                    true,
                    "silo",
                    board,
                    injections,
                    natsUrl,
                    siloPort.ToString(CultureInfo.InvariantCulture),
                    gatewayPort.ToString(CultureInfo.InvariantCulture),
                    primarySilo.ToString(CultureInfo.InvariantCulture));
                children.Add(silo);
                joined.Add((silo, siloPort));
            }

            foreach (var (process, port) in joined)
                await WaitForPort(port, process, cancel);

            var statusUrl = $"http://127.0.0.1:{FreePort()}";
            var gateway = Start(
                root,
                clusterProject,
                true,
                "gateway",
                board,
                injections,
                natsUrl,
                primaryGateway.ToString(CultureInfo.InvariantCulture),
                statusUrl,
                primarySilo.ToString(CultureInfo.InvariantCulture));
            children.Add(gateway);
            var status = await ReadStatus(http, statusUrl, gateway, cancel);

            Assert.NotNull(status.Silos);
            Assert.Equal(10, status.Silos.Length);
            foreach (var silo in status.Silos)
            {
                Assert.NotNull(silo.Domains);
                Assert.Equal(
                    new[] { "catalog", "checkout", "inventory", "messaging", "orders" },
                    silo.Domains.OrderBy(name => name, StringComparer.Ordinal).ToArray());
            }

            Assert.Equal("maple", status.HotKey);
            Assert.True(status.HotCalls >= 10, $"hot calls were {status.HotCalls}");
            Assert.NotNull(status.Consumers);
            Assert.True(status.Consumers.Length >= 2);
            Assert.True(status.Consumers.Max(item => item.Pending) > status.Consumers.Min(item => item.Pending));
            Assert.False(string.IsNullOrEmpty(status.SkippedStep));
            Assert.NotNull(status.CheckoutSteps);
            Assert.NotEmpty(status.CheckoutSteps);
            Assert.DoesNotContain(status.SkippedStep, status.CheckoutSteps);
            Assert.True(status.JournalVersion > 0);

            var monitor = await http.GetStringAsync($"{monitorUrl}/jsz?streams=1&consumers=1", cancel);
            using var monitorDoc = JsonDocument.Parse(monitor);
            var consumers = CountConsumers(monitorDoc.RootElement);
            Assert.True(consumers > 0, $"monitor URL has no consumers: {monitor}");
            var ranked = MonitorConsumers(monitorDoc.RootElement)
                .OrderByDescending(item => item.Pending)
                .ThenBy(item => item.Name, StringComparer.Ordinal)
                .ToArray();
            Assert.True(ranked.Length >= 2, $"monitor URL has no consumers: {monitor}");
            Assert.Equal("lagging", ranked[0].Name);
            Assert.True(ranked[0].Pending >= 30, $"pending was {ranked[0].Pending}");
            Assert.True(
                ranked[0].Pending >= 3 * ranked[1].Pending,
                $"pending {ranked[0].Pending} vs next {ranked[1].Pending}");

            var (river, html, boardJson) = await ReadRiver(http, board, cancel);
            Assert.NotNull(river.Method);
            Assert.NotNull(river.P95Milliseconds);
            Assert.NotNull(river.Stages);
            Assert.Equal("Flow.Cluster.IShelfGrain/Refresh", river.Method);
            Assert.True(river.P95Milliseconds > 400, $"p95 was {river.P95Milliseconds}");
            Assert.Equal(status.SkippedStep, river.Missing);
            Assert.NotNull(status.CheckoutSteps);
            Assert.True(status.CheckoutSteps.Length >= 2);

            var offsets = river.Stages.Select(stage => stage.OffsetMilliseconds).ToArray();
            var sorted = offsets.ToArray();
            Array.Sort(sorted);
            Assert.Equal(sorted, offsets);

            var first = One(river.Stages, status.CheckoutSteps[0]);
            var last = One(river.Stages, status.CheckoutSteps[^1]);
            var skipped = One(river.Stages, status.SkippedStep!);
            var read = One(river.Stages, "Flow.Cluster.IOrderGrain/Version");
            Assert.True(first.OffsetMilliseconds < skipped.OffsetMilliseconds, $"{first.Method} {first.OffsetMilliseconds} vs {skipped.Method} {skipped.OffsetMilliseconds}");
            Assert.True(skipped.OffsetMilliseconds < last.OffsetMilliseconds, $"{skipped.Method} {skipped.OffsetMilliseconds} vs {last.Method} {last.OffsetMilliseconds}");
            Assert.True(last.OffsetMilliseconds < read.OffsetMilliseconds, $"{last.Method} {last.OffsetMilliseconds} vs {read.Method} {read.OffsetMilliseconds}");
            Assert.NotEqual(read.Method, river.Missing);
            var slow = One(river.Stages, river.Method);
            Assert.Equal(river.P95Milliseconds, slow.P95Milliseconds);
            Assert.Equal(slow.P95Milliseconds, river.Stages.Max(stage => stage.P95Milliseconds));
            Assert.Contains(river.Method, html, StringComparison.Ordinal);
            Assert.Contains(river.P95Milliseconds.Value.ToString("0.0", CultureInfo.InvariantCulture), html, StringComparison.Ordinal);
            Assert.Contains(river.Missing!, html, StringComparison.Ordinal);
            RiverPage.AssertAgree(html, boardJson);

            string page;
            (page, boardJson) = await ReadSaturation(http, board, status.HotKey!, ranked[0].Name, cancel);
            var view = JsonSerializer.Deserialize<BoardBody>(boardJson);
            Assert.NotNull(view);
            Assert.NotNull(view.Saturation);
            Assert.Equal(status.HotKey, view.Saturation.Key);
            Assert.NotNull(view.Saturation.P95Milliseconds);
            Assert.Equal(ranked[0].Name, view.Saturation.Consumer);
            Assert.Equal(ranked[0].Pending, view.Saturation.Pending);
            Assert.Equal(view.Saturation.Key, RiverPage.Text(page, "hot-key"));
            Assert.Equal(
                view.Saturation.P95Milliseconds.Value.ToString("0.0", CultureInfo.InvariantCulture),
                RiverPage.Text(page, "hot-p95"));
            Assert.Equal(view.Saturation.Consumer, RiverPage.Text(page, "consumer"));
            Assert.Equal(ranked[0].Pending.ToString(CultureInfo.InvariantCulture), RiverPage.Text(page, "pending"));
            Assert.Equal(river.Method, view.Method);
            Assert.Equal(river.Missing, view.Missing);
            Assert.NotNull(view.Stages);
            Assert.Contains(view.Stages, stage => stage.Method == river.Method);
            Assert.Contains(view.Stages, stage => stage.Method == river.Missing);
            Assert.Contains(river.Method!, page, StringComparison.Ordinal);
            Assert.Contains(river.Missing!, page, StringComparison.Ordinal);
            Assert.Contains("id=\"stages\"", page, StringComparison.Ordinal);

            Assert.NotNull(view.Map);
            Assert.Contains(view.Map, edge => edge.From == "gateway" && edge.To == "inventory");
            Assert.Contains(view.Map, edge => edge.From == "checkout" && edge.To == "orders");
            Assert.Contains(view.Map, edge => edge.From == "gateway" && edge.To == "catalog");
            Assert.Contains(view.Map, edge => edge.From == "gateway" && edge.To == "messaging");
            Assert.Contains(view.Map, edge => edge.From == "gateway" && edge.To == "checkout");
            var map = RiverPage.Section(page, "service-map");
            foreach (var edge in view.Map)
            {
                Assert.NotEqual(status.HotKey, edge.From);
                Assert.NotEqual(status.HotKey, edge.To);
                Assert.NotEqual(status.SkippedStep, edge.From);
                Assert.NotEqual(status.SkippedStep, edge.To);
                Assert.NotEqual(ranked[0].Name, edge.From);
                Assert.NotEqual(ranked[0].Name, edge.To);
                Assert.Contains($"data-from=\"{edge.From}\"", map, StringComparison.Ordinal);
                Assert.Contains($"data-to=\"{edge.To}\"", map, StringComparison.Ordinal);
            }

            Assert.DoesNotContain($"\"{status.HotKey}\"", map, StringComparison.Ordinal);
            Assert.DoesNotContain(status.SkippedStep!, map, StringComparison.Ordinal);
            Assert.DoesNotContain(ranked[0].Name, map, StringComparison.Ordinal);
            RiverPage.AssertAgree(page, boardJson);

            var statusRaw = await http.GetStringAsync($"{statusUrl}/status", cancel);
            using var statusDoc = JsonDocument.Parse(statusRaw);
            var appliedVersion = 0;
            var hasApplied = statusDoc.RootElement.TryGetProperty("appliedVersion", out var appliedEl)
                && appliedEl.TryGetInt32(out appliedVersion);
            var readWait = statusDoc.RootElement.TryGetProperty("readWaitMilliseconds", out var waitEl)
                && waitEl.TryGetInt32(out var waited)
                ? waited
                : (int?)null;
            var gap = hasApplied ? status.JournalVersion - appliedVersion : (int?)null;
            var readStage = One(river.Stages, "Flow.Cluster.IOrderGrain/Version");
            var (lagPage, lagJson) = await ReadLag(http, board, cancel);
            var card = LagNumber(lagJson);
            Assert.True(
                gap is >= 1 && card == gap,
                $"lag card {(card?.ToString(CultureInfo.InvariantCulture) ?? "empty")} is not journal {status.JournalVersion} minus applied {(hasApplied ? appliedVersion.ToString(CultureInfo.InvariantCulture) : "missing")} (read stage p95 {readStage.P95Milliseconds.ToString("0.0", CultureInfo.InvariantCulture)}, read wait {(readWait?.ToString(CultureInfo.InvariantCulture) ?? "missing")} ms)");
            Assert.Equal(card!.Value.ToString(CultureInfo.InvariantCulture), RiverPage.Text(lagPage, "lag"));
            if (readWait is int waitMs)
                Assert.True(card.Value < waitMs, $"lag {card} used the {waitMs} ms read that waited behind the apply");
            RiverPage.AssertAgree(lagPage, lagJson);
            await File.WriteAllTextAsync("/tmp/orleans-flow-s6-board.html", lagPage, cancel);

            var traced = VersionedTraces();
            await AssertLagCard(traced, 1, cancel);
            await AssertLagCard(StripVersions(traced), null, cancel);
        }
        finally
        {
            foreach (var child in children)
                await child.DisposeAsync();
            if (File.Exists(injections))
                File.Delete(injections);
        }
    }

    static async Task<(string Html, string Json)> ReadLag(HttpClient http, string board, CancellationToken cancel)
    {
        var until = DateTime.UtcNow + TimeSpan.FromSeconds(15);
        string json = "";
        string html = "";
        while (DateTime.UtcNow < until)
        {
            cancel.ThrowIfCancellationRequested();
            json = await http.GetStringAsync($"{board}/board", cancel);
            html = await http.GetStringAsync($"{board}/", cancel);
            if (LagNumber(json) is not null)
                return (html, json);
            await Task.Delay(200, cancel);
        }

        return (html, json);
    }

    static int? LagNumber(string json)
    {
        using var doc = JsonDocument.Parse(json);
        if (!doc.RootElement.TryGetProperty("lag", out var lag) || lag.ValueKind != JsonValueKind.Number)
            return null;
        return lag.GetInt32();
    }

    static async Task AssertLagCard(ExportTraceServiceRequest request, int? expected, CancellationToken cancel)
    {
        var (html, json) = await PostBoard(request, cancel);
        using var doc = JsonDocument.Parse(json);
        Assert.True(doc.RootElement.TryGetProperty("lag", out var lag), json);
        if (expected is int number)
        {
            Assert.Equal(JsonValueKind.Number, lag.ValueKind);
            Assert.Equal(number, lag.GetInt32());
            Assert.Equal(number.ToString(CultureInfo.InvariantCulture), RiverPage.Text(html, "lag"));
            Assert.NotEqual("5000", RiverPage.Text(html, "lag"));
        }
        else
        {
            Assert.Equal(JsonValueKind.Null, lag.ValueKind);
            Assert.Equal("", RiverPage.Text(html, "lag"));
        }

        RiverPage.AssertAgree(html, json);
    }

    static async Task<(string Html, string Json)> PostBoard(ExportTraceServiceRequest request, CancellationToken cancel)
    {
        var root = ProjectRoot();
        var project = Path.Combine(root, "src", "Board", "Board.csproj");
        Build(root, project);
        var board = $"http://127.0.0.1:{FreePort()}";
        var child = Start(root, project, true, board);
        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(5) };
            await WaitForBoard(http, board, child, cancel);
            using var content = new ByteArrayContent(request.ToByteArray());
            content.Headers.ContentType = new MediaTypeHeaderValue("application/x-protobuf");
            var posted = await http.PostAsync(new Uri($"{board}/v1/traces"), content, cancel);
            var body = await posted.Content.ReadAsStringAsync(cancel);
            Assert.True(posted.IsSuccessStatusCode, body);
            var json = await http.GetStringAsync(new Uri($"{board}/board"), cancel);
            var html = await http.GetStringAsync(new Uri($"{board}/"), cancel);
            return (html, json);
        }
        finally
        {
            await child.DisposeAsync();
        }
    }

    static ExportTraceServiceRequest VersionedTraces()
    {
        var request = new ExportTraceServiceRequest();
        var scope = new ScopeSpans();
        var resource = new ResourceSpans();
        resource.ScopeSpans.Add(scope);
        request.ResourceSpans.Add(resource);
        var trace = new byte[16];
        trace[0] = 7;
        var start = DateTimeOffset.UtcNow.AddMinutes(-5);
        scope.Spans.Add(TraceSpan(trace, 1, "command", OtelSpan.Types.SpanKind.Client, start, 5, ("flow.journal", 2)));
        scope.Spans.Add(TraceSpan(trace, 2, "Project", OtelSpan.Types.SpanKind.Internal, start, 1200, ("flow.applied", 1)));
        scope.Spans.Add(TraceSpan(
            trace,
            3,
            "read",
            OtelSpan.Types.SpanKind.Client,
            start.AddMilliseconds(10),
            5000,
            ("rpc.method", "Flow.Cluster.IOrderGrain/Version")));
        return request;
    }

    static ExportTraceServiceRequest StripVersions(ExportTraceServiceRequest source)
    {
        var copy = source.Clone();
        foreach (var resource in copy.ResourceSpans)
        {
            foreach (var scope in resource.ScopeSpans)
            {
                foreach (var span in scope.Spans)
                {
                    for (var index = span.Attributes.Count - 1; index >= 0; index--)
                    {
                        var name = span.Attributes[index].Key;
                        if (name is "flow.journal" or "flow.applied")
                            span.Attributes.RemoveAt(index);
                    }
                }
            }
        }

        return copy;
    }

    static OtelSpan TraceSpan(
        byte[] trace,
        int id,
        string name,
        OtelSpan.Types.SpanKind kind,
        DateTimeOffset start,
        double durationMs,
        params (string Name, object Value)[] attributes)
    {
        var spanId = new byte[8];
        spanId[0] = (byte)id;
        var span = new OtelSpan
        {
            TraceId = ByteString.CopyFrom(trace),
            SpanId = ByteString.CopyFrom(spanId),
            Name = name,
            Kind = kind,
            StartTimeUnixNano = UnixNano(start),
            EndTimeUnixNano = UnixNano(start.AddMilliseconds(durationMs)),
        };
        foreach (var (attribute, value) in attributes)
        {
            var entry = new KeyValue { Key = attribute };
            if (value is int number)
                entry.Value = new AnyValue { IntValue = number };
            else
                entry.Value = new AnyValue { StringValue = (string)value };
            span.Attributes.Add(entry);
        }

        return span;
    }

    static ulong UnixNano(DateTimeOffset time)
    {
        var ticks = time.UtcDateTime.Ticks - DateTime.UnixEpoch.Ticks;
        if (ticks < 0)
            ticks = 0;
        return (ulong)ticks * 100;
    }

    static void AssertBoardIgnoresInjections(string root)
    {
        var boardSrc = Path.Combine(root, "src", "Board");
        foreach (var file in Directory.EnumerateFiles(boardSrc, "*.cs", SearchOption.AllDirectories))
        {
            var text = File.ReadAllText(file);
            Assert.DoesNotContain("slowProjection", text, StringComparison.Ordinal);
            Assert.DoesNotContain("hotGrain", text, StringComparison.Ordinal);
            Assert.DoesNotContain("backlog", text, StringComparison.Ordinal);
            Assert.DoesNotContain("stuckSaga", text, StringComparison.Ordinal);
        }
    }

    internal static void AssertBoardNamesMethodsFromSpans(string root)
    {
        string[] forbidden =
        [
            "ProjectionGrain",
            "HotGrain",
            "InboxGrain",
            "CheckoutGrain",
            "OrderGrain",
            "RosterGrain",
            "ShelfGrain",
            "caught-up",
            "behind",
            "idle-lane",
            "lagging",
            "birch",
            "cedar",
            "maple",
        ];
        var boardSrc = Path.Combine(root, "src", "Board");
        foreach (var file in Directory.EnumerateFiles(boardSrc, "*.cs", SearchOption.AllDirectories))
        {
            var text = File.ReadAllText(file);
            foreach (var name in forbidden)
                Assert.DoesNotContain(name, text, StringComparison.Ordinal);
        }
    }

    static void AssertNoZipkin(string root)
    {
        IEnumerable<string> files = [];
        if (Directory.Exists(root))
        {
            files = Directory.EnumerateFiles(root, "*.csproj", SearchOption.AllDirectories)
                .Concat(Directory.EnumerateFiles(root, "packages.lock.json", SearchOption.AllDirectories));
        }

        foreach (var file in files)
        {
            var text = File.ReadAllText(file);
            Assert.DoesNotContain("zipkin", text, StringComparison.OrdinalIgnoreCase);
        }
    }

    internal static async Task WaitForBoard(HttpClient http, string board, Child process, CancellationToken cancel)
    {
        var until = DateTime.UtcNow + TimeSpan.FromSeconds(60);
        Exception? last = null;
        while (DateTime.UtcNow < until)
        {
            cancel.ThrowIfCancellationRequested();
            if (process.HasExited)
                Assert.Fail($"board exited {process.ExitCode}: {process.Transcript}");
            try
            {
                var response = await http.GetAsync($"{board}/board", cancel);
                if (response.IsSuccessStatusCode)
                    return;
            }
            catch (Exception error) when (error is HttpRequestException or TaskCanceledException && !cancel.IsCancellationRequested)
            {
                last = error;
            }

            await Task.Delay(200, cancel);
        }

        Assert.Fail($"board did not answer GET /board: {last?.Message} {process.Transcript}");
    }

    static async Task<(RiverBody River, string Html, string Json)> ReadRiver(HttpClient http, string board, CancellationToken cancel)
    {
        var until = DateTime.UtcNow + TimeSpan.FromSeconds(30);
        string? json = null;
        string? html = null;
        while (DateTime.UtcNow < until)
        {
            cancel.ThrowIfCancellationRequested();
            json = await http.GetStringAsync($"{board}/board", cancel);
            html = await http.GetStringAsync($"{board}/", cancel);
            var river = JsonSerializer.Deserialize<RiverBody>(json);
            if (river?.Method is { Length: > 0 }
                && river.P95Milliseconds is not null
                && river.Missing is { Length: > 0 }
                && river.Stages is { Length: > 0 })
            {
                RiverPage.AssertAgree(html, json);
                return (river, html, json);
            }

            await Task.Delay(200, cancel);
        }

        Assert.Fail($"GET /board did not show the river: {json}");
        throw new InvalidOperationException();
    }

    static StageBody One(IReadOnlyList<StageBody> stages, string method)
    {
        var found = stages.Where(stage => stage.Method == method).ToArray();
        Assert.Single(found);
        return found[0];
    }

    static async Task WaitForPort(int port, Child process, CancellationToken cancel)
    {
        var until = DateTime.UtcNow + TimeSpan.FromSeconds(90);
        while (DateTime.UtcNow < until)
        {
            cancel.ThrowIfCancellationRequested();
            if (process.HasExited)
                Assert.Fail($"process exited {process.ExitCode}: {process.Transcript}");
            try
            {
                using var tcp = new TcpClient();
                await tcp.ConnectAsync(IPAddress.Loopback, port, cancel);
                return;
            }
            catch (SocketException)
            {
                await Task.Delay(200, cancel);
            }
        }

        Assert.Fail($"port {port} did not open: {process.Transcript}");
    }

    static async Task<StatusBody> ReadStatus(HttpClient http, string statusUrl, Child gateway, CancellationToken cancel)
    {
        var until = DateTime.UtcNow + TimeSpan.FromSeconds(180);
        string? body = null;
        Exception? last = null;
        while (DateTime.UtcNow < until)
        {
            cancel.ThrowIfCancellationRequested();
            if (gateway.HasExited)
                Assert.Fail($"gateway exited {gateway.ExitCode}: {gateway.Transcript}");
            try
            {
                var response = await http.GetAsync($"{statusUrl}/status", cancel);
                body = await response.Content.ReadAsStringAsync(cancel);
                if (response.IsSuccessStatusCode)
                {
                    var status = JsonSerializer.Deserialize<StatusBody>(body);
                    if (status?.Silos is { Length: 10 })
                        return status;
                }
            }
            catch (Exception error) when (error is HttpRequestException or TaskCanceledException && !cancel.IsCancellationRequested)
            {
                last = error;
            }

            await Task.Delay(200, cancel);
        }

        Assert.Fail($"gateway status did not report ten silos: {last?.Message} {body} {gateway.Transcript}");
        throw new InvalidOperationException();
    }

    static async Task<(string Html, string Json)> ReadSaturation(
        HttpClient http,
        string board,
        string hotKey,
        string consumer,
        CancellationToken cancel)
    {
        var until = DateTime.UtcNow + TimeSpan.FromSeconds(30);
        string? json = null;
        while (DateTime.UtcNow < until)
        {
            cancel.ThrowIfCancellationRequested();
            json = await http.GetStringAsync($"{board}/board", cancel);
            var html = await http.GetStringAsync($"{board}/", cancel);
            var view = JsonSerializer.Deserialize<BoardBody>(json);
            if (view?.Saturation?.Key == hotKey
                && view.Saturation.Consumer == consumer
                && view.Map is { Length: > 0 })
                return (html, json);
            await Task.Delay(200, cancel);
        }

        Assert.Fail($"saturation card did not name {hotKey} and {consumer}: {json}");
        throw new InvalidOperationException();
    }

    static (string Name, long Pending)[] MonitorConsumers(JsonElement element)
    {
        var found = new List<(string Name, long Pending)>();
        Walk(element, found);
        return found.ToArray();

        static void Walk(JsonElement node, List<(string Name, long Pending)> found)
        {
            if (node.ValueKind == JsonValueKind.Object)
            {
                foreach (var property in node.EnumerateObject())
                {
                    if (property.NameEquals("consumer_detail") && property.Value.ValueKind == JsonValueKind.Array)
                    {
                        foreach (var item in property.Value.EnumerateArray())
                        {
                            var name = item.TryGetProperty("name", out var named) ? named.GetString() ?? "" : "";
                            if (name.Length > 0)
                                found.Add((name, ReadLong(item, "num_pending")));
                        }
                    }
                    else
                    {
                        Walk(property.Value, found);
                    }
                }
            }
            else if (node.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in node.EnumerateArray())
                    Walk(item, found);
            }
        }
    }

    static long ReadLong(JsonElement item, string name)
    {
        if (!item.TryGetProperty(name, out var value))
            return 0;
        if (value.TryGetInt64(out var whole))
            return whole;
        if (value.TryGetDouble(out var number))
            return (long)number;
        return 0;
    }

    static int CountConsumers(JsonElement element)
    {
        var count = 0;
        if (element.ValueKind == JsonValueKind.Object)
        {
            foreach (var property in element.EnumerateObject())
            {
                if (property.NameEquals("consumer_detail") && property.Value.ValueKind == JsonValueKind.Array)
                    count += property.Value.GetArrayLength();
                else
                    count += CountConsumers(property.Value);
            }
        }
        else if (element.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in element.EnumerateArray())
                count += CountConsumers(item);
        }

        return count;
    }

    internal static string[] HtmlIds(string html)
    {
        const string marker = "id=\"";
        var ids = new List<string>();
        var index = 0;
        while ((index = html.IndexOf(marker, index, StringComparison.Ordinal)) >= 0)
        {
            index += marker.Length;
            var end = html.IndexOf('"', index);
            if (end < 0)
                break;
            ids.Add(html[index..end]);
            index = end + 1;
        }

        return ids.ToArray();
    }

    internal static void Build(string root, string project)
    {
        var start = new ProcessStartInfo
        {
            FileName = "dotnet",
            WorkingDirectory = root,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        start.ArgumentList.Add("build");
        start.ArgumentList.Add(project);
        start.ArgumentList.Add("--configuration");
        start.ArgumentList.Add("Release");
        start.ArgumentList.Add("--nologo");
        start.Environment["DOTNET_CLI_TELEMETRY_OPTOUT"] = "1";
        start.Environment["DOTNET_NOLOGO"] = "1";
        using var process = Process.Start(start) ?? throw new InvalidOperationException("dotnet did not start");
        var output = process.StandardOutput.ReadToEnd() + process.StandardError.ReadToEnd();
        process.WaitForExit();
        Assert.True(process.ExitCode == 0, output);
    }

    internal static Child Start(string root, string project, params string[] arguments) =>
        Start(root, project, false, arguments);

    internal static Child Start(string root, string project, bool noBuild, params string[] arguments)
    {
        var start = new ProcessStartInfo
        {
            FileName = "dotnet",
            WorkingDirectory = root,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        start.ArgumentList.Add("run");
        start.ArgumentList.Add("--project");
        start.ArgumentList.Add(project);
        start.ArgumentList.Add("--configuration");
        start.ArgumentList.Add("Release");
        start.ArgumentList.Add("--no-launch-profile");
        if (noBuild)
            start.ArgumentList.Add("--no-build");
        start.ArgumentList.Add("--");
        foreach (var argument in arguments)
            start.ArgumentList.Add(argument);
        start.Environment["DOTNET_CLI_TELEMETRY_OPTOUT"] = "1";
        start.Environment["DOTNET_NOLOGO"] = "1";
        start.Environment["OTEL_BSP_SCHEDULE_DELAY"] = "500";
        return Child.Start(start);
    }

    internal static string ProjectRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "project.toml")))
                return dir.FullName;
            dir = dir.Parent;
        }

        throw new InvalidOperationException("project.toml was not found from the test output directory");
    }

    internal static int FreePort()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }

    sealed record StatusBody(
        [property: JsonPropertyName("silos")] SiloBody[]? Silos,
        [property: JsonPropertyName("hotKey")] string? HotKey,
        [property: JsonPropertyName("hotCalls")] int HotCalls,
        [property: JsonPropertyName("consumers")] ConsumerBody[]? Consumers,
        [property: JsonPropertyName("checkoutSteps")] string[]? CheckoutSteps,
        [property: JsonPropertyName("skippedStep")] string? SkippedStep,
        [property: JsonPropertyName("journalVersion")] int JournalVersion);

    sealed record SiloBody(
        [property: JsonPropertyName("address")] string? Address,
        [property: JsonPropertyName("domains")] string[]? Domains);

    sealed record ConsumerBody(
        [property: JsonPropertyName("name")] string? Name,
        [property: JsonPropertyName("pending")] long Pending);

    internal sealed class Child : IAsyncDisposable
    {
        readonly Process _process;
        readonly StringBuilder _output = new();

        Child(Process process) => _process = process;

        public string Transcript => _output.ToString();

        public bool HasExited => _process.HasExited;

        public int ExitCode => _process.ExitCode;

        public static Child Start(ProcessStartInfo start)
        {
            var process = new Process { StartInfo = start, EnableRaisingEvents = true };
            var child = new Child(process);
            process.OutputDataReceived += (_, eventArgs) => child.Append(eventArgs.Data);
            process.ErrorDataReceived += (_, eventArgs) => child.Append(eventArgs.Data);
            if (!process.Start())
                throw new InvalidOperationException("dotnet did not start");
            process.BeginOutputReadLine();
            process.BeginErrorReadLine();
            return child;
        }

        public async Task<int> WaitAsync(TimeSpan timeout, CancellationToken cancel)
        {
            using var limit = new CancellationTokenSource(timeout);
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancel, limit.Token);
            try
            {
                await _process.WaitForExitAsync(linked.Token);
            }
            catch (OperationCanceledException) when (!cancel.IsCancellationRequested)
            {
                Kill();
                Assert.Fail($"process did not exit within {timeout.TotalSeconds:0}s: {Transcript}");
            }

            return _process.ExitCode;
        }

        public async ValueTask DisposeAsync()
        {
            Kill();
            if (!_process.HasExited)
                await _process.WaitForExitAsync();
            _process.Dispose();
        }

        void Append(string? line)
        {
            if (line is null)
                return;
            lock (_output)
                _output.AppendLine(line);
        }

        void Kill()
        {
            if (_process.HasExited)
                return;
            _process.Kill(entireProcessTree: true);
        }
    }
}
