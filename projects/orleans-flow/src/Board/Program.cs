using System.IO.Compression;
using System.Text.Json;
using Flow.Board;
using Google.Protobuf;
using OpenTelemetry.Proto.Collector.Trace.V1;

if (args.Length is < 1 or > 2 || !Uri.TryCreate(args[0], UriKind.Absolute, out var listen))
{
    Console.Error.WriteLine("usage: Board <listen-url> [nats-monitor-url]");
    return 2;
}

Uri? monitor = null;
if (args.Length == 2 && !Uri.TryCreate(args[1], UriKind.Absolute, out monitor))
{
    Console.Error.WriteLine("usage: Board <listen-url> [nats-monitor-url]");
    return 2;
}

var builder = WebApplication.CreateBuilder();
builder.Logging.SetMinimumLevel(LogLevel.Warning);
builder.WebHost.UseUrls(listen.AbsoluteUri);
builder.Services.AddSingleton<TraceLists>();
var app = builder.Build();
var http = new HttpClient { Timeout = TimeSpan.FromSeconds(2) };

app.MapGet("/", async (TraceLists traces, CancellationToken cancel) =>
    Results.Content(Page.Html(await Load(traces, cancel)), "text/html; charset=utf-8"));
app.MapGet("/board", async (TraceLists traces, CancellationToken cancel) =>
    Results.Content(Page.Json(await Load(traces, cancel)), "application/json; charset=utf-8"));
app.MapPost("/v1/traces", async (HttpRequest request, TraceLists traces) =>
{
    await using var body = ReadBody(request);
    using var buffer = new MemoryStream();
    await body.CopyToAsync(buffer, request.HttpContext.RequestAborted);
    ExportTraceServiceRequest parsed;
    try
    {
        parsed = ExportTraceServiceRequest.Parser.ParseFrom(buffer.ToArray());
    }
    catch (InvalidProtocolBufferException)
    {
        return Results.BadRequest();
    }

    traces.Add(Otlp.Read(parsed));
    return Results.Bytes(new ExportTraceServiceResponse().ToByteArray(), "application/x-protobuf");
});

app.Run();
return 0;

async Task<BoardView> Load(TraceLists traces, CancellationToken cancel)
{
    var (hot, saga) = traces.Snapshot();
    return Page.From(hot, saga, await ReadConsumers(cancel));
}

async Task<IReadOnlyList<ConsumerPending>> ReadConsumers(CancellationToken cancel)
{
    if (monitor is null)
        return [];
    try
    {
        var root = monitor.AbsoluteUri.TrimEnd('/');
        return MonitorJson.Read(await http.GetStringAsync(root + "/jsz?streams=1&consumers=1", cancel));
    }
    catch (Exception error) when (error is HttpRequestException or JsonException or TaskCanceledException)
    {
        if (cancel.IsCancellationRequested)
            throw;
        return [];
    }
}

static Stream ReadBody(HttpRequest request)
{
    foreach (var encoding in request.Headers.ContentEncoding)
    {
        if (encoding is not null && encoding.Contains("gzip", StringComparison.OrdinalIgnoreCase))
            return new GZipStream(request.Body, CompressionMode.Decompress, leaveOpen: true);
    }

    return request.Body;
}
