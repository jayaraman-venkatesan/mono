using System.Net.Http.Headers;
using System.Text.Json;
using Google.Protobuf;
using OpenTelemetry.Proto.Collector.Trace.V1;
using OpenTelemetry.Proto.Common.V1;
using OpenTelemetry.Proto.Trace.V1;
using OtelSpan = OpenTelemetry.Proto.Trace.V1.Span;

[assembly: CollectionBehavior(DisableTestParallelization = true)]

namespace FlowTests;

public sealed class RiverRulesTest
{
    const string ReadMethod = "Flow.Cluster.IOrderGrain/Version";

    [Fact(Timeout = 180_000)]
    public async Task Stages_follow_the_median_offset_and_the_bar_is_the_p95()
    {
        var cancel = TestContext.Current.CancellationToken;
        var origin = DateTimeOffset.UtcNow.AddMinutes(-5);
        var traces = new PostedTraces();
        var trace = traces.TraceId(1);
        traces.Add(trace, [], "checkout", OtelSpan.Types.SpanKind.Server, origin, TimeSpan.FromMilliseconds(200), null);
        AddCopies(traces, trace, origin, "slow", [0, 0, 0], 900);
        AddCopies(traces, trace, origin, "wide", [0, 12, 12], 10);
        AddCopies(traces, trace, origin, "tight", [10, 10, 10], 10);

        var river = await Post(traces.Request, cancel);
        Assert.Equal("slow", river.Method);
        Assert.Equal(900, river.P95Milliseconds);
        Assert.Null(river.Missing);
        Assert.NotNull(river.Stages);
        Assert.Equal("slow,tight,wide", string.Join(",", river.Stages.Select(stage => stage.Method)));
        Assert.Equal(0, river.Stages[0].OffsetMilliseconds);
        Assert.Equal(10, river.Stages[1].OffsetMilliseconds);
        Assert.Equal(12, river.Stages[2].OffsetMilliseconds);
        Assert.Equal(900, river.Stages[0].P95Milliseconds);
        Assert.Equal(10, river.Stages[1].P95Milliseconds);
        Assert.Equal(10, river.Stages[2].P95Milliseconds);
    }

    [Fact(Timeout = 180_000)]
    public async Task Shown_p95_of_400_is_not_slow_and_the_top_method_needs_three_spans()
    {
        var cancel = TestContext.Current.CancellationToken;
        var edge = await Post(Durations("edge", 3, 400.04), cancel);
        Assert.Null(edge.Method);
        Assert.Null(edge.P95Milliseconds);
        Assert.NotNull(edge.Stages);
        Assert.Equal("edge", Assert.Single(edge.Stages).Method);
        Assert.Equal(400, edge.Stages[0].P95Milliseconds);

        var hidden = new PostedTraces();
        var trace = hidden.TraceId(1);
        AddCopies(hidden, trace, DateTimeOffset.UtcNow.AddMinutes(-5), "once", [0], 2000);
        AddCopies(hidden, trace, DateTimeOffset.UtcNow.AddMinutes(-5), "often", [1, 1, 1], 600);
        Assert.Null((await Post(hidden.Request, cancel)).Method);

        var close = new PostedTraces();
        var other = close.TraceId(1);
        AddCopies(close, other, DateTimeOffset.UtcNow.AddMinutes(-5), "tall", [0, 0, 0], 500);
        AddCopies(close, other, DateTimeOffset.UtcNow.AddMinutes(-5), "short", [1, 1, 1], 200);
        Assert.Null((await Post(close.Request, cancel)).Method);
    }

    [Fact(Timeout = 180_000)]
    public async Task Missing_step_names_the_method_present_on_some_settled_traces()
    {
        var cancel = TestContext.Current.CancellationToken;
        var settled = DateTimeOffset.UtcNow.AddSeconds(-30);
        var river = await Post(Checkouts(4, 2, settled), cancel);
        Assert.Equal("pay", river.Missing);
        Assert.NotNull(river.Stages);
        Assert.Equal("reserve,pay,ship," + ReadMethod, string.Join(",", river.Stages.Select(stage => stage.Method)));
        Assert.Equal(new[] { 30d, 60d, 90d, 120d }, river.Stages.Select(stage => stage.OffsetMilliseconds).ToArray());
        Assert.NotEqual(ReadMethod, river.Missing);
        Assert.DoesNotContain(river.Stages, stage => stage.Method == "read");

        Assert.Null((await Post(Checkouts(3, 2, settled), cancel)).Missing);
        Assert.Null((await Post(Checkouts(4, 2, DateTimeOffset.UtcNow.AddHours(1)), cancel)).Missing);
        Assert.Equal("pay", (await Post(Checkouts(20, 3, settled), cancel)).Missing);
        Assert.Equal("pay", (await Post(Checkouts(20, 17, settled), cancel)).Missing);
        Assert.Null((await Post(Checkouts(20, 2, settled), cancel)).Missing);
        Assert.Null((await Post(Checkouts(20, 18, settled), cancel)).Missing);
    }

    static void AddCopies(PostedTraces traces, byte[] trace, DateTimeOffset origin, string method, double[] offsets, double durationMs)
    {
        foreach (var offset in offsets)
            traces.Add(trace, [], "work", OtelSpan.Types.SpanKind.Internal, origin.AddMilliseconds(offset), TimeSpan.FromMilliseconds(durationMs), method);
    }

    static ExportTraceServiceRequest Durations(string method, int count, double durationMs)
    {
        var traces = new PostedTraces();
        var trace = traces.TraceId(1);
        var origin = DateTimeOffset.UtcNow.AddMinutes(-5);
        var offsets = new double[count];
        AddCopies(traces, trace, origin, method, offsets, durationMs);
        return traces.Request;
    }

    static ExportTraceServiceRequest Checkouts(int traces, int withPay, DateTimeOffset httpEnd)
    {
        var posted = new PostedTraces();
        for (var index = 0; index < traces; index++)
            posted.Checkout(index, httpEnd, index < withPay);
        return posted.Request;
    }

    static async Task<RiverBody> Post(ExportTraceServiceRequest request, CancellationToken cancel)
    {
        var root = BoardHomeTest.ProjectRoot();
        var project = Path.Combine(root, "src", "Board", "Board.csproj");
        BoardHomeTest.Build(root, project);
        var board = $"http://127.0.0.1:{BoardHomeTest.FreePort()}";
        var child = BoardHomeTest.Start(root, project, true, board);
        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(5) };
            await BoardHomeTest.WaitForBoard(http, board, child, cancel);
            using var content = new ByteArrayContent(request.ToByteArray());
            content.Headers.ContentType = new MediaTypeHeaderValue("application/x-protobuf");
            var posted = await http.PostAsync(new Uri($"{board}/v1/traces"), content, cancel);
            var body = await posted.Content.ReadAsStringAsync(cancel);
            Assert.True(posted.IsSuccessStatusCode, body);
            var json = await http.GetStringAsync(new Uri($"{board}/board"), cancel);
            var html = await http.GetStringAsync(new Uri($"{board}/"), cancel);
            RiverPage.AssertAgree(html, json);
            var river = JsonSerializer.Deserialize<RiverBody>(json);
            Assert.NotNull(river);
            return river;
        }
        finally
        {
            await child.DisposeAsync();
        }
    }

    sealed class PostedTraces
    {
        readonly ExportTraceServiceRequest _request = new();
        readonly ScopeSpans _scope = new();
        int _next = 1;

        public PostedTraces()
        {
            var resource = new ResourceSpans();
            resource.ScopeSpans.Add(_scope);
            _request.ResourceSpans.Add(resource);
        }

        public ExportTraceServiceRequest Request => _request;

        public byte[] TraceId(int id)
        {
            var trace = new byte[16];
            trace[0] = (byte)id;
            trace[1] = (byte)(id >> 8);
            return trace;
        }

        public byte[] Add(byte[] trace, byte[] parent, string name, OtelSpan.Types.SpanKind kind, DateTimeOffset start, TimeSpan duration, string? method)
        {
            var spanId = new byte[8];
            var value = _next++;
            spanId[0] = (byte)value;
            spanId[1] = (byte)(value >> 8);
            var span = new OtelSpan
            {
                TraceId = ByteString.CopyFrom(trace),
                SpanId = ByteString.CopyFrom(spanId),
                ParentSpanId = parent.Length == 0 ? ByteString.Empty : ByteString.CopyFrom(parent),
                Name = name,
                Kind = kind,
                StartTimeUnixNano = UnixNano(start),
                EndTimeUnixNano = UnixNano(start + duration),
            };
            if (method is not null)
            {
                span.Attributes.Add(new KeyValue
                {
                    Key = "rpc.method",
                    Value = new AnyValue { StringValue = method },
                });
            }

            _scope.Spans.Add(span);
            return spanId;
        }

        public void Checkout(int index, DateTimeOffset httpEnd, bool includePay)
        {
            var trace = TraceId(index + 1);
            var httpStart = httpEnd - TimeSpan.FromMilliseconds(300);
            var http = Add(trace, [], "checkout", OtelSpan.Types.SpanKind.Server, httpStart, TimeSpan.FromMilliseconds(300), null);
            var steps = new (string Name, string Method, bool On)[]
            {
                ("step", "reserve", true),
                ("step", "pay", includePay),
                ("step", "ship", true),
                ("read", ReadMethod, true),
            };
            var at = httpStart;
            foreach (var step in steps)
            {
                at += TimeSpan.FromMilliseconds(30);
                if (step.On)
                    Add(trace, http, step.Name, OtelSpan.Types.SpanKind.Internal, at, TimeSpan.FromMilliseconds(5), step.Method);
            }
        }

        static ulong UnixNano(DateTimeOffset time)
        {
            var ticks = time.UtcDateTime.Ticks - DateTime.UnixEpoch.Ticks;
            if (ticks < 0)
                ticks = 0;
            return (ulong)ticks * 100;
        }
    }
}
