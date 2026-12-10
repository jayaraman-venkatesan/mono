using System.Net.Http.Headers;
using System.Text.Json;
using Google.Protobuf;
using OpenTelemetry.Proto.Collector.Trace.V1;
using OpenTelemetry.Proto.Common.V1;
using OpenTelemetry.Proto.Trace.V1;
using OtelSpan = OpenTelemetry.Proto.Trace.V1.Span;

namespace FlowTests;

public sealed class SagaRetentionTest
{
    const string HotSku = "maple";
    const string ColdA = "birch";
    const string ColdB = "cedar";
    const string Missing = "pay";
    const string ReadMethod = "Flow.Cluster.IOrderGrain/Version";
    const int Cap = 4096;

    [Fact(Timeout = 180_000)]
    public async Task Saga_card_keeps_the_missing_step_while_the_hot_key_runs()
    {
        var cancel = TestContext.Current.CancellationToken;
        var root = BoardHomeTest.ProjectRoot();
        BoardHomeTest.AssertBoardNamesMethodsFromSpans(root);

        var project = Path.Combine(root, "src", "Board", "Board.csproj");
        BoardHomeTest.Build(root, project);
        var board = $"http://127.0.0.1:{BoardHomeTest.FreePort()}";
        var child = BoardHomeTest.Start(root, project, true, board);
        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
            await BoardHomeTest.WaitForBoard(http, board, child, cancel);
            await Send(http, board, Checkouts(4, 2, DateTimeOffset.UtcNow.AddSeconds(-30)), cancel);
            await Send(http, board, HotKey(Cap, 4, 4), cancel);

            var until = DateTimeOffset.UtcNow + TimeSpan.FromSeconds(3);
            var samples = 0;
            while (DateTimeOffset.UtcNow < until)
            {
                cancel.ThrowIfCancellationRequested();
                var json = await http.GetStringAsync(new Uri($"{board}/board"), cancel);
                var html = await http.GetStringAsync(new Uri($"{board}/"), cancel);
                RiverPage.AssertAgree(html, json);
                var view = JsonSerializer.Deserialize<BoardBody>(json);
                Assert.NotNull(view);
                Assert.Equal(Missing, view.Missing);
                Assert.Equal(Missing, RiverPage.Text(html, "missing"));
                Assert.Equal(HotSku, view.Saturation?.Key);
                Assert.Equal(HotSku, RiverPage.Text(html, "hot-key"));
                Assert.NotEqual(ReadMethod, view.Missing);
                samples++;
                await Task.Delay(200, cancel);
            }

            Assert.True(samples >= 3, $"assertion window sampled {samples}");
        }
        finally
        {
            await child.DisposeAsync();
        }
    }

    static async Task Send(HttpClient http, string board, ExportTraceServiceRequest request, CancellationToken cancel)
    {
        using var content = new ByteArrayContent(request.ToByteArray());
        content.Headers.ContentType = new MediaTypeHeaderValue("application/x-protobuf");
        var posted = await http.PostAsync(new Uri($"{board}/v1/traces"), content, cancel);
        var body = await posted.Content.ReadAsStringAsync(cancel);
        Assert.True(posted.IsSuccessStatusCode, body);
    }

    static ExportTraceServiceRequest Checkouts(int traces, int withPay, DateTimeOffset httpEnd)
    {
        var posted = new PostedTraces();
        for (var index = 0; index < traces; index++)
            posted.Checkout(index, httpEnd, index < withPay);
        return posted.Request;
    }

    static ExportTraceServiceRequest HotKey(int hot, int coldA, int coldB)
    {
        var posted = new PostedTraces();
        posted.Clients(9, HotSku, hot, 80);
        posted.Clients(9, ColdA, coldA, 20);
        posted.Clients(9, ColdB, coldB, 20);
        return posted.Request;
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

        public void Checkout(int index, DateTimeOffset httpEnd, bool includePay)
        {
            var trace = TraceId(index + 1);
            var httpStart = httpEnd - TimeSpan.FromMilliseconds(300);
            var http = Add(trace, [], "checkout", OtelSpan.Types.SpanKind.Server, httpStart, TimeSpan.FromMilliseconds(300), null, null);
            var steps = new (string Name, string Method, bool On)[]
            {
                ("step", "reserve", true),
                ("step", Missing, includePay),
                ("step", "ship", true),
                ("read", ReadMethod, true),
            };
            var at = httpStart;
            foreach (var step in steps)
            {
                at += TimeSpan.FromMilliseconds(30);
                if (step.On)
                    Add(trace, http, step.Name, OtelSpan.Types.SpanKind.Internal, at, TimeSpan.FromMilliseconds(5), step.Method, null);
            }
        }

        public void Clients(int traceId, string sku, int count, double durationMs)
        {
            var trace = TraceId(traceId);
            var start = DateTimeOffset.UtcNow.AddMinutes(-1);
            for (var index = 0; index < count; index++)
                Add(trace, [], "call", OtelSpan.Types.SpanKind.Client, start, TimeSpan.FromMilliseconds(durationMs), null, sku);
        }

        byte[] Add(
            byte[] trace,
            byte[] parent,
            string name,
            OtelSpan.Types.SpanKind kind,
            DateTimeOffset start,
            TimeSpan duration,
            string? method,
            string? sku)
        {
            var spanId = new byte[8];
            var value = _next++;
            spanId[0] = (byte)value;
            spanId[1] = (byte)(value >> 8);
            spanId[2] = (byte)(value >> 16);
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

            if (sku is not null)
            {
                span.Attributes.Add(new KeyValue
                {
                    Key = "flow.key",
                    Value = new AnyValue { StringValue = sku },
                });
            }

            _scope.Spans.Add(span);
            return spanId;
        }

        static byte[] TraceId(int id)
        {
            var trace = new byte[16];
            trace[0] = (byte)id;
            trace[1] = (byte)(id >> 8);
            return trace;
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
