using System.Globalization;
using System.Net;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace FlowTests;

internal sealed record StageBody(
    [property: JsonPropertyName("method")] string? Method,
    [property: JsonPropertyName("offsetMilliseconds")] double OffsetMilliseconds,
    [property: JsonPropertyName("p95Milliseconds")] double P95Milliseconds);

internal sealed record RiverBody(
    [property: JsonPropertyName("method")] string? Method,
    [property: JsonPropertyName("p95Milliseconds")] double? P95Milliseconds,
    [property: JsonPropertyName("stages")] StageBody[]? Stages,
    [property: JsonPropertyName("missing")] string? Missing);

internal sealed record SaturationBody(
    [property: JsonPropertyName("key")] string? Key,
    [property: JsonPropertyName("p95Milliseconds")] double? P95Milliseconds,
    [property: JsonPropertyName("consumer")] string? Consumer,
    [property: JsonPropertyName("pending")] long? Pending);

internal sealed record EdgeBody(
    [property: JsonPropertyName("from")] string? From,
    [property: JsonPropertyName("to")] string? To);

internal sealed record BoardBody(
    [property: JsonPropertyName("method")] string? Method,
    [property: JsonPropertyName("p95Milliseconds")] double? P95Milliseconds,
    [property: JsonPropertyName("stages")] StageBody[]? Stages,
    [property: JsonPropertyName("missing")] string? Missing,
    [property: JsonPropertyName("saturation")] SaturationBody? Saturation,
    [property: JsonPropertyName("map")] EdgeBody[]? Map,
    [property: JsonPropertyName("lag")] int? Lag);

internal static class RiverPage
{
    public static void AssertAgree(string html, string json)
    {
        using var doc = JsonDocument.Parse(json);
        Assert.Equal(
            ["method", "p95Milliseconds", "stages", "missing", "saturation", "map", "lag"],
            doc.RootElement.EnumerateObject().Select(property => property.Name).ToArray());
        AssertSaturationNames(doc.RootElement.GetProperty("saturation"));
        foreach (var stage in doc.RootElement.GetProperty("stages").EnumerateArray())
        {
            Assert.Equal(
                ["method", "offsetMilliseconds", "p95Milliseconds"],
                stage.EnumerateObject().Select(property => property.Name).ToArray());
        }

        var river = JsonSerializer.Deserialize<RiverBody>(json);
        Assert.NotNull(river);
        Assert.NotNull(river.Stages);
        Assert.Equal(
            ["stages", "method", "p95", "missing", "hot-key", "hot-p95", "consumer", "pending", "lag", "service-map"],
            BoardHomeTest.HtmlIds(html));
        var rows = Rows(html);
        Assert.Equal(river.Stages.Length, rows.Length);
        for (var index = 0; index < rows.Length; index++)
        {
            var stage = river.Stages[index];
            var row = rows[index];
            Assert.Equal(stage.Method, row.Method);
            Assert.Equal(stage.P95Milliseconds.ToString("0.0", CultureInfo.InvariantCulture), row.P95);
            var max = river.Stages.Max(item => item.P95Milliseconds);
            var width = max <= 0 ? 0 : (int)Math.Round(stage.P95Milliseconds / max * 100);
            Assert.Equal(width, row.Width);
            Assert.Equal(river.Method is not null && stage.Method == river.Method, row.Slow);
        }

        Assert.Equal(river.Method ?? "", Text(html, "method"));
        Assert.Equal(river.P95Milliseconds?.ToString("0.0", CultureInfo.InvariantCulture) ?? "", Text(html, "p95"));
        Assert.Equal(river.Missing ?? "", Text(html, "missing"));

        var board = JsonSerializer.Deserialize<BoardBody>(json);
        Assert.NotNull(board);
        Assert.NotNull(board.Saturation);
        Assert.NotNull(board.Map);
        Assert.Equal(board.Saturation.Key ?? "", Text(html, "hot-key"));
        Assert.Equal(
            board.Saturation.P95Milliseconds?.ToString("0.0", CultureInfo.InvariantCulture) ?? "",
            Text(html, "hot-p95"));
        Assert.Equal(board.Saturation.Consumer ?? "", Text(html, "consumer"));
        Assert.Equal(board.Saturation.Pending?.ToString(CultureInfo.InvariantCulture) ?? "", Text(html, "pending"));
        Assert.Equal(board.Lag?.ToString(CultureInfo.InvariantCulture) ?? "", Text(html, "lag"));
        var map = Section(html, "service-map");
        var edges = 0;
        var cursor = 0;
        while ((cursor = map.IndexOf("class=\"edge\"", cursor, StringComparison.Ordinal)) >= 0)
        {
            edges++;
            cursor++;
        }

        Assert.Equal(board.Map.Length, edges);
        foreach (var edge in board.Map)
        {
            Assert.Contains($"data-from=\"{edge.From}\"", map, StringComparison.Ordinal);
            Assert.Contains($"data-to=\"{edge.To}\"", map, StringComparison.Ordinal);
        }
    }

    internal static void AssertSaturationNames(JsonElement saturation)
    {
        var names = saturation.EnumerateObject().Select(property => property.Name).ToArray();
        Assert.Equal(4, names.Length);
        Assert.Equal("key", names[0]);
        Assert.Equal("p95Milliseconds", names[1]);
        Assert.Equal("consumer", names[2]);
        Assert.Equal("pending", names[3]);
    }

    static StageRow[] Rows(string html)
    {
        var rows = new List<StageRow>();
        var index = 0;
        while ((index = html.IndexOf("<li", index, StringComparison.Ordinal)) >= 0)
        {
            var end = html.IndexOf("</li>", index, StringComparison.Ordinal);
            Assert.True(end > index);
            var item = html[index..end];
            var p95 = Attr(item, "data-p95");
            rows.Add(new StageRow(
                Attr(item, "data-method"),
                p95,
                Width(item),
                item.Contains("class=\"stage slow", StringComparison.Ordinal)));
            index = end + 5;
        }

        return rows.ToArray();
    }

    internal static string Section(string html, string id)
    {
        var marker = $"id=\"{id}\"";
        var start = html.IndexOf(marker, StringComparison.Ordinal);
        Assert.True(start >= 0, id);
        var tagStart = html.LastIndexOf('<', start);
        var tagEnd = html.IndexOfAny([' ', '>'], tagStart + 1);
        var tag = html[(tagStart + 1)..tagEnd];
        var open = html.IndexOf('>', start);
        var close = html.IndexOf("</" + tag + ">", open, StringComparison.Ordinal);
        Assert.True(close > open, id);
        return html[(open + 1)..close];
    }

    internal static string Text(string html, string id)
    {
        var marker = $"id=\"{id}\"";
        var start = html.IndexOf(marker, StringComparison.Ordinal);
        Assert.True(start >= 0, id);
        var open = html.IndexOf('>', start);
        var close = html.IndexOf("</", open, StringComparison.Ordinal);
        var inner = html[(open + 1)..close];
        while (inner.IndexOf('<', StringComparison.Ordinal) is var tag && tag >= 0)
        {
            var tagEnd = inner.IndexOf('>', tag);
            inner = inner.Remove(tag, tagEnd - tag + 1);
        }

        return WebUtility.HtmlDecode(inner.Trim());
    }

    static string Attr(string tag, string name)
    {
        var marker = $"{name}=\"";
        var start = tag.IndexOf(marker, StringComparison.Ordinal);
        Assert.True(start >= 0, name);
        start += marker.Length;
        var end = tag.IndexOf('"', start);
        return WebUtility.HtmlDecode(tag[start..end]);
    }

    static int Width(string tag)
    {
        const string marker = "width:";
        var start = tag.IndexOf(marker, StringComparison.Ordinal);
        Assert.True(start >= 0);
        start += marker.Length;
        var end = tag.IndexOf('%', start);
        return int.Parse(tag[start..end], CultureInfo.InvariantCulture);
    }

    readonly record struct StageRow(string Method, string P95, int Width, bool Slow);
}
