using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Google.Protobuf;
using OpenTelemetry.Proto.Collector.Trace.V1;
using OpenTelemetry.Proto.Common.V1;
using OpenTelemetry.Proto.Trace.V1;
using OtelSpan = OpenTelemetry.Proto.Trace.V1.Span;

namespace FlowTests;

public sealed class SaturationRulesTest
{
    const string Hot = "sku-44";
    const string ColdA = "sku-1";
    const string ColdB = "sku-2";

    [Fact(Timeout = 180_000)]
    public async Task Client_key_past_both_bars_is_named_at_one_decimal()
    {
        var cancel = TestContext.Current.CancellationToken;
        var (body, html, json) = await Post(Keys(4, 4, 20, 80, OtelSpan.Types.SpanKind.Client), cancel);
        Assert.Equal(Hot, body.Saturation?.Key);
        Assert.Equal(80, body.Saturation?.P95Milliseconds);
        Assert.Equal(Hot, RiverPage.Text(html, "hot-key"));
        Assert.Equal("80.0", RiverPage.Text(html, "hot-p95"));
        AssertAgree(body, html, json);
    }

    [Fact(Timeout = 180_000)]
    public async Task Hot_key_at_twice_the_other_median_p95_is_named()
    {
        var cancel = TestContext.Current.CancellationToken;
        var posted = new Posted();
        posted.Keys(ColdA, 4, 8.0, OtelSpan.Types.SpanKind.Client);
        posted.Keys(ColdB, 4, 8.5, OtelSpan.Types.SpanKind.Client);
        posted.Keys(Hot, 20, 16.5, OtelSpan.Types.SpanKind.Client);
        var (body, html, _) = await Post(posted.Request, cancel);
        Assert.Equal(Hot, body.Saturation?.Key);
        Assert.Equal(16.5, body.Saturation?.P95Milliseconds);
        Assert.Equal("16.5", RiverPage.Text(html, "hot-p95"));

        var under = new Posted();
        under.Keys(ColdA, 4, 8.0, OtelSpan.Types.SpanKind.Client);
        under.Keys(ColdB, 4, 8.5, OtelSpan.Types.SpanKind.Client);
        under.Keys(Hot, 20, 16.4, OtelSpan.Types.SpanKind.Client);
        Assert.Null((await Post(under.Request, cancel)).Body.Saturation?.Key);
    }

    [Fact(Timeout = 180_000)]
    public async Task Hot_key_stays_hidden_until_the_count_and_client_p95_bars()
    {
        var cancel = TestContext.Current.CancellationToken;
        Assert.Null((await Post(Keys(4, 4, 19, 200, OtelSpan.Types.SpanKind.Client), cancel)).Body.Saturation?.Key);
        Assert.Null((await Post(Keys(1, 1, 9, 200, OtelSpan.Types.SpanKind.Client), cancel)).Body.Saturation?.Key);
        Assert.Null((await Post(Keys(2, 2, 12, 79.4, OtelSpan.Types.SpanKind.Client), cancel)).Body.Saturation?.Key);
        Assert.Null((await Post(Keys(4, 4, 20, 80, OtelSpan.Types.SpanKind.Server), cancel)).Body.Saturation?.Key);
    }

    [Fact(Timeout = 180_000)]
    public async Task Map_draws_services_and_leaves_off_the_key_the_method_and_the_consumer()
    {
        var cancel = TestContext.Current.CancellationToken;
        using var monitor = new MonitorStub(Consumers(("backed-up", 90), ("idle", 10)));
        var posted = new Posted();
        posted.Keys(ColdA, 4, 40, OtelSpan.Types.SpanKind.Client);
        posted.Keys(ColdB, 4, 40, OtelSpan.Types.SpanKind.Client);
        posted.Keys(Hot, 20, 80, OtelSpan.Types.SpanKind.Client);
        posted.Add(OtelSpan.Types.SpanKind.Internal, 5, ("rpc.method", "pay"));
        posted.Add(OtelSpan.Types.SpanKind.Client, 5, ("flow.service", "gateway"), ("peer.service", "inventory"), ("flow.key", Hot));
        posted.Add(OtelSpan.Types.SpanKind.Client, 5, ("flow.service", "checkout"), ("peer.service", "orders"), ("rpc.method", "pay"));

        var (body, html, json) = await Post(posted.Request, cancel, monitor.Url);
        Assert.Equal(Hot, body.Saturation?.Key);
        Assert.Equal("backed-up", body.Saturation?.Consumer);
        Assert.Equal(90, body.Saturation?.Pending);
        Assert.Equal("backed-up", RiverPage.Text(html, "consumer"));
        Assert.Equal("90", RiverPage.Text(html, "pending"));
        Assert.Equal(
            "checkout,orders;gateway,inventory",
            string.Join(";", (body.Map ?? []).Select(edge => $"{edge.From},{edge.To}")));
        var map = RiverPage.Section(html, "service-map");
        Assert.Contains("gateway", map, StringComparison.Ordinal);
        Assert.Contains("inventory", map, StringComparison.Ordinal);
        Assert.Contains("checkout", map, StringComparison.Ordinal);
        Assert.Contains("orders", map, StringComparison.Ordinal);
        Assert.DoesNotContain(Hot, map, StringComparison.Ordinal);
        Assert.DoesNotContain("pay", map, StringComparison.Ordinal);
        Assert.DoesNotContain("backed-up", map, StringComparison.Ordinal);
        AssertAgree(body, html, json);
    }

    [Fact(Timeout = 180_000)]
    public async Task Consumer_below_either_bar_stays_off_the_card()
    {
        var cancel = TestContext.Current.CancellationToken;
        var spans = Keys(4, 4, 20, 80, OtelSpan.Types.SpanKind.Client);
        using var close = new MonitorStub(Consumers(("backed-up", 90), ("idle", 40)));
        var near = await Post(spans, cancel, close.Url);
        Assert.Equal(Hot, near.Body.Saturation?.Key);
        Assert.Null(near.Body.Saturation?.Consumer);

        using var small = new MonitorStub(Consumers(("backed-up", 20), ("idle", 5)));
        Assert.Null((await Post(spans, cancel, small.Url)).Body.Saturation?.Consumer);

        using var empty = new MonitorStub("""{"account_details":[{"stream_detail":[{"name":"S","consumer_detail":[]}]}]}""");
        Assert.Null((await Post(spans, cancel, empty.Url)).Body.Saturation?.Consumer);
    }

    static ExportTraceServiceRequest Keys(int coldA, int coldB, int hot, double hotMs, OtelSpan.Types.SpanKind kind)
    {
        var posted = new Posted();
        posted.Keys(ColdA, coldA, 40, kind);
        posted.Keys(ColdB, coldB, 40, kind);
        posted.Keys(Hot, hot, hotMs, kind);
        return posted.Request;
    }

    static string Consumers(params (string Name, long Pending)[] rows)
    {
        var body = string.Join(
            ",",
            rows.Select(row =>
                $"{{\"name\":\"{row.Name}\",\"num_pending\":{row.Pending.ToString(CultureInfo.InvariantCulture)}}}"));
        return "{\"account_details\":[{\"stream_detail\":[{\"name\":\"S\",\"consumer_detail\":[" + body + "]}]}]}";
    }

    static void AssertAgree(BoardBody body, string html, string json)
    {
        using var doc = JsonDocument.Parse(json);
        Assert.Equal(
            ["method", "p95Milliseconds", "stages", "missing", "saturation", "map"],
            doc.RootElement.EnumerateObject().Select(property => property.Name).ToArray());
        var saturation = doc.RootElement.GetProperty("saturation");
        Assert.Equal(
            ["key", "p95Milliseconds", "consumer", "pending"],
            saturation.EnumerateObject().Select(property => property.Name).ToArray());
        Assert.NotNull(body.Map);
        var edges = doc.RootElement.GetProperty("map").EnumerateArray().ToArray();
        Assert.Equal(body.Map.Length, edges.Length);
        for (var index = 0; index < edges.Length; index++)
        {
            Assert.Equal(["from", "to"], edges[index].EnumerateObject().Select(property => property.Name).ToArray());
            Assert.Equal(body.Map[index].From, edges[index].GetProperty("from").GetString());
            Assert.Equal(body.Map[index].To, edges[index].GetProperty("to").GetString());
            Assert.Contains($"data-from=\"{body.Map[index].From}\"", html, StringComparison.Ordinal);
            Assert.Contains($"data-to=\"{body.Map[index].To}\"", html, StringComparison.Ordinal);
        }

        Assert.Equal(body.Saturation?.Key ?? "", RiverPage.Text(html, "hot-key"));
        Assert.Equal(
            body.Saturation?.P95Milliseconds?.ToString("0.0", CultureInfo.InvariantCulture) ?? "",
            RiverPage.Text(html, "hot-p95"));
        Assert.Equal(body.Saturation?.Consumer ?? "", RiverPage.Text(html, "consumer"));
        Assert.Equal(body.Saturation?.Pending?.ToString(CultureInfo.InvariantCulture) ?? "", RiverPage.Text(html, "pending"));
    }

    static async Task<(BoardBody Body, string Html, string Json)> Post(
        ExportTraceServiceRequest request,
        CancellationToken cancel,
        string? monitor = null)
    {
        var root = BoardHomeTest.ProjectRoot();
        var project = Path.Combine(root, "src", "Board", "Board.csproj");
        BoardHomeTest.Build(root, project);
        var board = $"http://127.0.0.1:{BoardHomeTest.FreePort()}";
        var child = monitor is null
            ? BoardHomeTest.Start(root, project, true, board)
            : BoardHomeTest.Start(root, project, true, board, monitor);
        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(5) };
            await BoardHomeTest.WaitForBoard(http, board, child, cancel);
            using var content = new ByteArrayContent(request.ToByteArray());
            content.Headers.ContentType = new MediaTypeHeaderValue("application/x-protobuf");
            var posted = await http.PostAsync(new Uri($"{board}/v1/traces"), content, cancel);
            var postedBody = await posted.Content.ReadAsStringAsync(cancel);
            Assert.True(posted.IsSuccessStatusCode, postedBody);
            var json = await http.GetStringAsync(new Uri($"{board}/board"), cancel);
            var html = await http.GetStringAsync(new Uri($"{board}/"), cancel);
            var body = JsonSerializer.Deserialize<BoardBody>(json);
            Assert.NotNull(body);
            return (body, html, json);
        }
        finally
        {
            await child.DisposeAsync();
        }
    }

    sealed class Posted
    {
        readonly ExportTraceServiceRequest _request = new();
        readonly ScopeSpans _scope = new();
        readonly DateTimeOffset _origin = DateTimeOffset.UnixEpoch.AddMinutes(1);
        int _next = 1;

        public Posted()
        {
            var resource = new ResourceSpans();
            resource.ScopeSpans.Add(_scope);
            _request.ResourceSpans.Add(resource);
        }

        public ExportTraceServiceRequest Request => _request;

        public void Keys(string key, int count, double durationMs, OtelSpan.Types.SpanKind kind)
        {
            for (var index = 0; index < count; index++)
                Add(kind, durationMs, ("flow.key", key));
        }

        public void Add(OtelSpan.Types.SpanKind kind, double durationMs, params (string Key, string Value)[] tags)
        {
            var trace = new byte[16];
            trace[15] = 7;
            var spanId = new byte[8];
            var value = _next++;
            spanId[0] = (byte)value;
            spanId[1] = (byte)(value >> 8);
            var span = new OtelSpan
            {
                TraceId = ByteString.CopyFrom(trace),
                SpanId = ByteString.CopyFrom(spanId),
                Name = "call",
                Kind = kind,
                StartTimeUnixNano = UnixNano(_origin),
                EndTimeUnixNano = UnixNano(_origin + TimeSpan.FromMilliseconds(durationMs)),
            };
            foreach (var (key, tag) in tags)
            {
                span.Attributes.Add(new KeyValue
                {
                    Key = key,
                    Value = new AnyValue { StringValue = tag },
                });
            }

            _scope.Spans.Add(span);
        }

        static ulong UnixNano(DateTimeOffset time)
        {
            var ticks = time.UtcDateTime.Ticks - DateTime.UnixEpoch.Ticks;
            if (ticks < 0)
                ticks = 0;
            return (ulong)ticks * 100;
        }
    }

    sealed class MonitorStub : IDisposable
    {
        readonly HttpListener _listener = new();
        readonly CancellationTokenSource _stop = new();

        public MonitorStub(string json)
        {
            var port = BoardHomeTest.FreePort();
            Url = $"http://127.0.0.1:{port}/";
            _listener.Prefixes.Add(Url);
            _listener.Start();
            var body = Encoding.UTF8.GetBytes(json);
            _ = Task.Run(async () =>
            {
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

                    context.Response.StatusCode = 200;
                    context.Response.ContentType = "application/json";
                    context.Response.ContentLength64 = body.Length;
                    await context.Response.OutputStream.WriteAsync(body);
                    context.Response.Close();
                }
            });
        }

        public string Url { get; }

        public void Dispose()
        {
            _stop.Cancel();
            _listener.Close();
        }
    }
}
