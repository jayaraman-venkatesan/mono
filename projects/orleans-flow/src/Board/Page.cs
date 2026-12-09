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
    string? Missing);

static class Page
{
    static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public static BoardView From(IReadOnlyList<StoredSpan> spans) => River.Read(spans, DateTimeOffset.UtcNow);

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

        return "<!DOCTYPE html><html><head><title>Orleans flow</title><style>"
            + "body{font:16px/1.4 sans-serif;margin:2rem;color:#1c1917;background:#fafaf9}"
            + "h1{font-size:1.5rem;margin:0 0 1rem}"
            + "ol{list-style:none;padding:0;margin:0 0 1.5rem}"
            + ".stage{display:grid;grid-template-columns:minmax(12rem,28rem) 1fr 5rem;gap:.75rem;align-items:center;margin:.4rem 0}"
            + ".name{overflow:hidden;text-overflow:ellipsis;white-space:nowrap}"
            + ".bar{display:block;height:1.15rem;background:#1d4ed8}"
            + ".stage.slow .bar{background:#c2410c}"
            + ".p95{text-align:right;font-variant-numeric:tabular-nums}"
            + ".chip{display:inline-block;background:#fde68a;border-radius:999px;padding:.15rem .7rem}"
            + "</style></head><body><h1>River</h1><ol id=\"stages\">"
            + stages
            + "</ol><p id=\"method\">"
            + WebUtility.HtmlEncode(view.Method ?? "")
            + "</p><p id=\"p95\">"
            + (view.P95Milliseconds?.ToString("0.0", CultureInfo.InvariantCulture) ?? "")
            + "</p><p id=\"missing\"><span class=\"chip\">"
            + WebUtility.HtmlEncode(view.Missing ?? "")
            + "</span></p></body></html>";
    }

    public static string Json(BoardView view) => JsonSerializer.Serialize(view, JsonOptions);
}
