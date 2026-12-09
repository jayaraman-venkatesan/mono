using System.Text.Json;

namespace Flow.Board;

sealed record ConsumerPending(string Name, long Pending);

sealed record SaturationView(string? Key, double? P95Milliseconds, string? Consumer, long? Pending);

sealed record EdgeView(string From, string To);

static class HotKey
{
    public const string KeyAttribute = "flow.key";
    const int CountFloor = 10;
    const double CountFactor = 5;
    const double P95Factor = 2;

    public static HotKeyCard? Detect(IReadOnlyList<StoredSpan> spans)
    {
        var groups = new Dictionary<string, List<double>>(StringComparer.Ordinal);
        foreach (var span in spans)
        {
            if (span.Kind != SpanKind.Client)
                continue;
            if (!span.Attributes.TryGetValue(KeyAttribute, out var key) || key.Length == 0)
                continue;
            if (!groups.TryGetValue(key, out var samples))
            {
                samples = [];
                groups.Add(key, samples);
            }

            samples.Add(span.Duration.TotalMilliseconds);
        }

        if (groups.Count < 2)
            return null;

        var ranks = new List<Rank>(groups.Count);
        var counts = new List<double>(groups.Count);
        foreach (var (name, samples) in groups)
        {
            ranks.Add(new Rank(name, samples.Count, SpanStats.Round1(SpanStats.Percentile(samples, 0.95))));
            counts.Add(samples.Count);
        }

        var bar = Math.Max(CountFloor, CountFactor * SpanStats.Median(counts));
        Rank? best = null;
        foreach (var rank in ranks)
        {
            if (rank.Count < bar)
                continue;
            var others = new List<double>(ranks.Count - 1);
            foreach (var other in ranks)
            {
                if (!string.Equals(other.Name, rank.Name, StringComparison.Ordinal))
                    others.Add(other.P95);
            }

            if (others.Count == 0 || rank.P95 < SpanStats.Round1(SpanStats.Median(others)) * P95Factor)
                continue;
            if (best is null || rank.P95 > best.P95 || (rank.P95 == best.P95 && string.CompareOrdinal(rank.Name, best.Name) < 0))
                best = rank;
        }

        return best is null ? null : new HotKeyCard(best.Name, best.P95);
    }

    sealed record Rank(string Name, int Count, double P95);
}

sealed record HotKeyCard(string Name, double P95Milliseconds);

static class PendingConsumer
{
    const long PendingFloor = 30;
    const long PendingFactor = 3;

    public static ConsumerPending? Detect(IReadOnlyList<ConsumerPending> consumers)
    {
        if (consumers.Count < 2)
            return null;
        var ordered = consumers.ToArray();
        Array.Sort(ordered, static (left, right) =>
        {
            var byPending = right.Pending.CompareTo(left.Pending);
            return byPending != 0 ? byPending : string.CompareOrdinal(left.Name, right.Name);
        });
        var top = ordered[0];
        if (top.Pending < PendingFloor || top.Pending < PendingFactor * ordered[1].Pending)
            return null;
        return top;
    }
}

static class ServiceMap
{
    public const string ServiceAttribute = "flow.service";
    public const string PeerAttribute = "peer.service";

    public static List<EdgeView> Read(IReadOnlyList<StoredSpan> spans)
    {
        var service = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var span in spans)
        {
            if (span.Attributes.TryGetValue(ServiceAttribute, out var name) && name.Length > 0)
                service[span.SpanId] = name;
        }

        var edges = new HashSet<(string From, string To)>();
        foreach (var span in spans)
        {
            if (!service.TryGetValue(span.SpanId, out var from))
                continue;
            if (span.Attributes.TryGetValue(PeerAttribute, out var peer) && peer.Length > 0 && !string.Equals(from, peer, StringComparison.Ordinal))
                edges.Add((from, peer));
            if (service.TryGetValue(span.ParentSpanId, out var parent) && !string.Equals(parent, from, StringComparison.Ordinal))
                edges.Add((parent, from));
        }

        var list = new List<EdgeView>(edges.Count);
        foreach (var (from, to) in edges)
            list.Add(new EdgeView(from, to));
        list.Sort(static (left, right) =>
        {
            var byFrom = string.CompareOrdinal(left.From, right.From);
            return byFrom != 0 ? byFrom : string.CompareOrdinal(left.To, right.To);
        });
        return list;
    }
}

static class MonitorJson
{
    public static List<ConsumerPending> Read(string json)
    {
        using var document = JsonDocument.Parse(json);
        var found = new List<ConsumerPending>();
        Walk(document.RootElement, found);
        return found;
    }

    static void Walk(JsonElement node, List<ConsumerPending> found)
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
                            found.Add(new ConsumerPending(name, ReadLong(item)));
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

    static long ReadLong(JsonElement item)
    {
        if (!item.TryGetProperty("num_pending", out var value))
            return 0;
        if (value.TryGetInt64(out var whole))
            return whole;
        if (value.TryGetDouble(out var number))
            return (long)number;
        return 0;
    }
}
