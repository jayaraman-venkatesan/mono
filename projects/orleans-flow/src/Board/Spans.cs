using System.Globalization;

namespace Flow.Board;

enum SpanKind
{
    Unspecified,
    Internal,
    Server,
    Client,
    Producer,
    Consumer,
}

sealed record StoredSpan(
    string TraceId,
    string SpanId,
    string ParentSpanId,
    string Name,
    string ServiceName,
    SpanKind Kind,
    DateTimeOffset Start,
    TimeSpan Duration,
    IReadOnlyDictionary<string, string> Attributes);

sealed class SpanList
{
    public const int Limit = 4096;

    readonly Lock _gate = new();
    readonly List<StoredSpan> _spans = new();

    public void Add(IReadOnlyList<StoredSpan> incoming)
    {
        lock (_gate)
        {
            _spans.AddRange(incoming);
            var extra = _spans.Count - Limit;
            if (extra > 0)
                _spans.RemoveRange(0, extra);
        }
    }

    public IReadOnlyList<StoredSpan> Snapshot()
    {
        lock (_gate)
            return _spans.ToArray();
    }
}

sealed class TraceLists
{
    readonly Lock _gate = new();
    readonly SpanList _hot = new();
    readonly SpanList _saga = new();

    public void Add(IReadOnlyList<StoredSpan> incoming)
    {
        var sagaIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var span in incoming)
        {
            if (span.Kind == SpanKind.Server)
                sagaIds.Add(span.TraceId);
        }

        var hot = new List<StoredSpan>();
        var saga = new List<StoredSpan>();
        foreach (var span in incoming)
        {
            if (sagaIds.Contains(span.TraceId))
                saga.Add(span);
            else
                hot.Add(span);
        }

        lock (_gate)
        {
            if (hot.Count > 0)
                _hot.Add(hot);
            if (saga.Count > 0)
                _saga.Add(saga);
        }
    }

    public (IReadOnlyList<StoredSpan> Hot, IReadOnlyList<StoredSpan> Saga) Snapshot()
    {
        lock (_gate)
            return (_hot.Snapshot(), _saga.Snapshot());
    }
}

sealed record SlowMethodCard(string Name, double P95Milliseconds);

static class SlowMethod
{
    public const string MethodAttribute = "rpc.method";
    public const int MinimumSpans = 3;
    public const double ThresholdMilliseconds = 400;
    public const double NextMethodFactor = 3;

    public static SlowMethodCard? Detect(IReadOnlyList<StoredSpan> spans)
    {
        var groups = new Dictionary<string, List<double>>(StringComparer.Ordinal);
        foreach (var span in spans)
        {
            if (!span.Attributes.TryGetValue(MethodAttribute, out var method) || method.Length == 0)
                continue;
            if (!groups.TryGetValue(method, out var samples))
            {
                samples = new List<double>();
                groups.Add(method, samples);
            }

            samples.Add(span.Duration.TotalMilliseconds);
        }

        MethodRank? top = null;
        MethodRank? next = null;
        foreach (var (name, samples) in groups)
        {
            var rank = new MethodRank(name, samples.Count, SpanStats.Round1(SpanStats.Percentile(samples, 0.95)));
            if (top is null || rank.P95 > top.P95)
            {
                next = top;
                top = rank;
            }
            else if (next is null || rank.P95 > next.P95)
            {
                next = rank;
            }
        }

        if (top is null || top.Count < MinimumSpans || top.P95 <= ThresholdMilliseconds)
            return null;
        if (next is not null && top.P95 < next.P95 * NextMethodFactor)
            return null;
        return new SlowMethodCard(top.Name, top.P95);
    }

    sealed record MethodRank(string Name, int Count, double P95);
}

static class SpanStats
{
    public static double Percentile(List<double> samples, double p)
    {
        var ordered = samples.ToArray();
        Array.Sort(ordered);
        var index = (int)Math.Ceiling(p * ordered.Length) - 1;
        if (index < 0)
            index = 0;
        return ordered[index];
    }

    public static double Median(List<double> samples)
    {
        var ordered = samples.ToArray();
        Array.Sort(ordered);
        var mid = ordered.Length / 2;
        if (ordered.Length % 2 == 1)
            return ordered[mid];
        return (ordered[mid - 1] + ordered[mid]) / 2;
    }

    public static double Round1(double value) =>
        double.Parse(value.ToString("0.0", CultureInfo.InvariantCulture), CultureInfo.InvariantCulture);
}
