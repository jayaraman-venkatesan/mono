using System.Globalization;
using Google.Protobuf;
using OpenTelemetry.Proto.Collector.Trace.V1;
using OpenTelemetry.Proto.Common.V1;
using OpenTelemetry.Proto.Resource.V1;
using OpenTelemetry.Proto.Trace.V1;
using OtelSpan = OpenTelemetry.Proto.Trace.V1.Span;

namespace Flow.Board;

static class Otlp
{
    public static List<StoredSpan> Read(ExportTraceServiceRequest request)
    {
        var spans = new List<StoredSpan>();
        foreach (var resourceSpans in request.ResourceSpans)
        {
            var service = ServiceName(resourceSpans.Resource);
            foreach (var scope in resourceSpans.ScopeSpans)
            {
                foreach (var span in scope.Spans)
                    spans.Add(ReadSpan(span, service));
            }
        }

        return spans;
    }

    static StoredSpan ReadSpan(OtelSpan span, string service)
    {
        var start = FromUnixNano(span.StartTimeUnixNano);
        var end = FromUnixNano(span.EndTimeUnixNano);
        var duration = end - start;
        if (duration < TimeSpan.Zero)
            duration = TimeSpan.Zero;
        return new StoredSpan(
            Hex(span.TraceId),
            Hex(span.SpanId),
            Hex(span.ParentSpanId),
            span.Name,
            service,
            Kind((int)span.Kind),
            start,
            duration,
            Attributes(span.Attributes));
    }

    static string ServiceName(Resource? resource)
    {
        if (resource is null)
            return "";
        foreach (var attribute in resource.Attributes)
        {
            if (attribute.Key == "service.name")
                return Text(attribute.Value);
        }

        return "";
    }

    static Dictionary<string, string> Attributes(IEnumerable<KeyValue> pairs)
    {
        var attributes = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var pair in pairs)
        {
            if (!attributes.ContainsKey(pair.Key))
                attributes.Add(pair.Key, Text(pair.Value));
        }

        return attributes;
    }

    static string Text(AnyValue value) => value.ValueCase switch
    {
        AnyValue.ValueOneofCase.None => "",
        AnyValue.ValueOneofCase.StringValue => value.StringValue,
        AnyValue.ValueOneofCase.BoolValue => value.BoolValue ? "true" : "false",
        AnyValue.ValueOneofCase.IntValue => value.IntValue.ToString(CultureInfo.InvariantCulture),
        AnyValue.ValueOneofCase.DoubleValue => value.DoubleValue.ToString("G17", CultureInfo.InvariantCulture),
        AnyValue.ValueOneofCase.ArrayValue => "",
        AnyValue.ValueOneofCase.KvlistValue => "",
        AnyValue.ValueOneofCase.BytesValue => Hex(value.BytesValue),
        AnyValue.ValueOneofCase.StringValueStrindex => "",
        _ => throw new InvalidOperationException($"unexpected attribute value {value.ValueCase}"),
    };

    static SpanKind Kind(int value) => value switch
    {
        1 => SpanKind.Internal,
        2 => SpanKind.Server,
        3 => SpanKind.Client,
        4 => SpanKind.Producer,
        5 => SpanKind.Consumer,
        _ => SpanKind.Unspecified,
    };

    static DateTimeOffset FromUnixNano(ulong nanos) =>
        DateTimeOffset.UnixEpoch.AddTicks(checked((long)(nanos / 100)));

    static string Hex(ByteString bytes) => Convert.ToHexString(bytes.ToByteArray()).ToLowerInvariant();
}
