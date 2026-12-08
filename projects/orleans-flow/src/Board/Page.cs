using System.Globalization;
using System.Net;
using System.Text.Json;

namespace Flow.Board;

sealed record BoardView(string? Method, double? P95Milliseconds);

static class Page
{
    static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public static BoardView From(IReadOnlyList<StoredSpan> spans)
    {
        var card = SlowMethod.Detect(spans);
        return card is null ? new BoardView(null, null) : new BoardView(card.Name, card.P95Milliseconds);
    }

    public static string Html(BoardView view)
    {
        var method = WebUtility.HtmlEncode(view.Method ?? "");
        var p95 = view.P95Milliseconds?.ToString("0.0", CultureInfo.InvariantCulture) ?? "";
        return "<!DOCTYPE html><html><head><title>Orleans flow</title></head><body><h1>River</h1><p id=\"method\">"
            + method
            + "</p><p id=\"p95\">"
            + p95
            + "</p></body></html>";
    }

    public static string Json(BoardView view) => JsonSerializer.Serialize(view, JsonOptions);
}
