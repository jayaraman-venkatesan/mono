namespace Flow.Board;

static class River
{
    const int MinimumTraces = 4;
    const int MinPresencePercent = 15;
    const int MaxPresencePercent = 85;
    static readonly TimeSpan SettledAge = TimeSpan.FromSeconds(3);

    public static BoardView Read(IReadOnlyList<StoredSpan> spans, DateTimeOffset now)
    {
        var slow = SlowMethod.Detect(spans);
        var stages = Stages(spans);
        var missing = Missing(spans, now);
        return slow is null
            ? new BoardView(null, null, stages, missing)
            : new BoardView(slow.Name, slow.P95Milliseconds, stages, missing);
    }

    static List<StageView> Stages(IReadOnlyList<StoredSpan> spans)
    {
        var traceStart = new Dictionary<string, DateTimeOffset>(StringComparer.Ordinal);
        foreach (var span in spans)
        {
            if (!traceStart.TryGetValue(span.TraceId, out var start) || span.Start < start)
                traceStart[span.TraceId] = span.Start;
        }

        var groups = new Dictionary<string, List<StoredSpan>>(StringComparer.Ordinal);
        foreach (var span in spans)
        {
            if (!span.Attributes.TryGetValue(SlowMethod.MethodAttribute, out var method) || method.Length == 0)
                continue;
            if (!groups.TryGetValue(method, out var list))
            {
                list = [];
                groups.Add(method, list);
            }

            list.Add(span);
        }

        var stages = new List<StageView>(groups.Count);
        foreach (var (method, list) in groups)
        {
            var offsets = new List<double>(list.Count);
            var durations = new List<double>(list.Count);
            foreach (var span in list)
            {
                offsets.Add((span.Start - traceStart[span.TraceId]).TotalMilliseconds);
                durations.Add(span.Duration.TotalMilliseconds);
            }

            stages.Add(new StageView(
                method,
                SpanStats.Round1(SpanStats.Median(offsets)),
                SpanStats.Round1(SpanStats.Percentile(durations, 0.95))));
        }

        stages.Sort(static (left, right) =>
        {
            var byOffset = left.OffsetMilliseconds.CompareTo(right.OffsetMilliseconds);
            return byOffset != 0 ? byOffset : string.CompareOrdinal(left.Method, right.Method);
        });
        return stages;
    }

    static string? Missing(IReadOnlyList<StoredSpan> spans, DateTimeOffset now)
    {
        var traces = new Dictionary<string, List<StoredSpan>>(StringComparer.Ordinal);
        foreach (var span in spans)
        {
            if (!traces.TryGetValue(span.TraceId, out var list))
            {
                list = [];
                traces.Add(span.TraceId, list);
            }

            list.Add(span);
        }

        var eligible = new List<HashSet<string>>();
        foreach (var list in traces.Values)
        {
            StoredSpan? http = null;
            foreach (var span in list)
            {
                if (span.Kind != SpanKind.Server)
                    continue;
                if (http is null || span.Start < http.Start)
                    http = span;
            }

            if (http is null || now - (http.Start + http.Duration) <= SettledAge)
                continue;

            var methods = new HashSet<string>(StringComparer.Ordinal);
            foreach (var span in list)
            {
                if (span.Attributes.TryGetValue(SlowMethod.MethodAttribute, out var method) && method.Length > 0)
                    methods.Add(method);
            }

            eligible.Add(methods);
        }

        if (eligible.Count < MinimumTraces)
            return null;

        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var methods in eligible)
        {
            foreach (var method in methods)
                seen.Add(method);
        }

        string? missing = null;
        var lowest = int.MaxValue;
        foreach (var method in seen)
        {
            var count = 0;
            foreach (var methods in eligible)
            {
                if (methods.Contains(method))
                    count++;
            }

            var total = eligible.Count;
            if (count * 100 < MinPresencePercent * total || count * 100 > MaxPresencePercent * total)
                continue;
            if (missing is not null && (count > lowest || (count == lowest && string.CompareOrdinal(method, missing) >= 0)))
                continue;
            missing = method;
            lowest = count;
        }

        return missing;
    }
}
