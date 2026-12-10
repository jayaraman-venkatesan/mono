using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;

namespace Flow.Board;

sealed record StageView(string Method, double OffsetMilliseconds, double P95Milliseconds);

sealed record BoardView(
    string? Method,
    double? P95Milliseconds,
    IReadOnlyList<StageView> Stages,
    string? Missing,
    SaturationView? Saturation = null,
    IReadOnlyList<EdgeView>? Map = null,
    int? Lag = null);

static class Page
{
    static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public static BoardView From(
        IReadOnlyList<StoredSpan> hot,
        IReadOnlyList<StoredSpan> saga,
        IReadOnlyList<ConsumerPending> consumers)
    {
        var spans = new List<StoredSpan>(hot.Count + saga.Count);
        spans.AddRange(hot);
        spans.AddRange(saga);
        var named = HotKey.Detect(spans);
        var backed = PendingConsumer.Detect(consumers);
        return River.Read(spans, DateTimeOffset.UtcNow) with
        {
            Saturation = new SaturationView(named?.Name, named?.P95Milliseconds, backed?.Name, backed?.Pending),
            Map = ServiceMap.Read(spans),
            Lag = Lag.Read(spans),
        };
    }

    public static string Html(BoardView view)
    {
        var max = 0d;
        foreach (var stage in view.Stages)
        {
            if (stage.P95Milliseconds > max)
                max = stage.P95Milliseconds;
        }

        var stages = new StringBuilder();
        foreach (var stage in view.Stages)
        {
            var width = max <= 0 ? 0 : (int)Math.Round(stage.P95Milliseconds / max * 100);
            var method = WebUtility.HtmlEncode(stage.Method);
            var p95 = stage.P95Milliseconds.ToString("0.0", CultureInfo.InvariantCulture);
            var slow = stage.Method == view.Method ? " slow" : "";
            stages.Append("<li class=\"stage")
                .Append(slow)
                .Append("\" data-method=\"")
                .Append(method)
                .Append("\" data-p95=\"")
                .Append(p95)
                .Append("\"><span class=\"name\">")
                .Append(method)
                .Append("</span><span class=\"bar\" style=\"width:")
                .Append(width.ToString(CultureInfo.InvariantCulture))
                .Append("%\"></span><span class=\"p95\">")
                .Append(p95)
                .Append("</span></li>");
        }

        var saturation = view.Saturation ?? new SaturationView(null, null, null, null);
        var edges = new StringBuilder();
        foreach (var edge in view.Map ?? [])
        {
            var from = WebUtility.HtmlEncode(edge.From);
            var to = WebUtility.HtmlEncode(edge.To);
            edges.Append("<div class=\"edge\" data-from=\"")
                .Append(from)
                .Append("\" data-to=\"")
                .Append(to)
                .Append("\">")
                .Append(from)
                .Append(" → ")
                .Append(to)
                .Append("</div>");
        }

        return "<!DOCTYPE html><html><head><title>Orleans flow</title><style>"
            + "body{font:16px/1.4 sans-serif;margin:2rem;color:#1c1917;background:#fafaf9}"
            + "h1{font-size:1.5rem;margin:1.5rem 0 .75rem}h1:first-of-type{margin-top:0}"
            + "ol{list-style:none;padding:0;margin:0 0 1.5rem}"
            + ".stage{display:grid;grid-template-columns:minmax(12rem,28rem) 1fr 5rem;gap:.75rem;align-items:center;margin:.4rem 0}"
            + ".name{overflow:hidden;text-overflow:ellipsis;white-space:nowrap}"
            + ".bar{display:block;height:1.15rem;background:#1d4ed8}"
            + ".stage.slow .bar{background:#c2410c}"
            + ".p95{text-align:right;font-variant-numeric:tabular-nums}"
            + ".chip{display:inline-block;background:#fde68a;border-radius:999px;padding:.15rem .7rem}"
            + ".cards{display:flex;gap:1rem;flex-wrap:wrap;margin:0 0 1.5rem}"
            + ".card{background:#fff;border:1px solid #d6d3d1;border-radius:.6rem;padding:.8rem 1rem;min-width:14rem}"
            + ".card span{display:block;color:#57534e;font-size:.8rem;text-transform:uppercase}"
            + ".card p{margin:.15rem 0;font-size:1.35rem;font-weight:600}"
            + "#service-map{display:flex;flex-wrap:wrap;gap:.5rem}"
            + ".edge{background:#e0e7ff;color:#1e1b4b;border-radius:999px;padding:.35rem .8rem}"
            + "</style></head><body><h1>River</h1><ol id=\"stages\">"
            + stages
            + "</ol><p id=\"method\">"
            + WebUtility.HtmlEncode(view.Method ?? "")
            + "</p><p id=\"p95\">"
            + (view.P95Milliseconds?.ToString("0.0", CultureInfo.InvariantCulture) ?? "")
            + "</p><p id=\"missing\"><span class=\"chip\">"
            + WebUtility.HtmlEncode(view.Missing ?? "")
            + "</span></p><h1>Saturation</h1><div class=\"cards\"><div class=\"card\"><span>Hot key</span><p id=\"hot-key\">"
            + WebUtility.HtmlEncode(saturation.Key ?? "")
            + "</p><p id=\"hot-p95\">"
            + (saturation.P95Milliseconds?.ToString("0.0", CultureInfo.InvariantCulture) ?? "")
            + "</p></div><div class=\"card\"><span>Consumer</span><p id=\"consumer\">"
            + WebUtility.HtmlEncode(saturation.Consumer ?? "")
            + "</p><p id=\"pending\">"
            + (saturation.Pending?.ToString(CultureInfo.InvariantCulture) ?? "")
            + "</p></div><div class=\"card\"><span>Lag</span><p id=\"lag\">"
            + (view.Lag?.ToString(CultureInfo.InvariantCulture) ?? "")
            + "</p></div></div><h1>Service map</h1><section id=\"service-map\">"
            + edges
            + "</section></body></html>";
    }

    public static string Json(BoardView view) => JsonSerializer.Serialize(view, JsonOptions);
}
