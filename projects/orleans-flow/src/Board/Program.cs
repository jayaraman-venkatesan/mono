using System.IO.Compression;
using Flow.Board;
using Google.Protobuf;
using OpenTelemetry.Proto.Collector.Trace.V1;

if (args.Length != 1 || !Uri.TryCreate(args[0], UriKind.Absolute, out var listen))
{
    Console.Error.WriteLine("usage: Board <listen-url>");
    return 2;
}

var builder = WebApplication.CreateBuilder();
builder.Logging.SetMinimumLevel(LogLevel.Warning);
builder.WebHost.UseUrls(listen.AbsoluteUri);
builder.Services.AddSingleton<SpanList>();
var app = builder.Build();

app.MapGet("/", (SpanList spans) => Results.Content(Page.Html(Page.From(spans.Snapshot())), "text/html; charset=utf-8"));
app.MapGet("/board", (SpanList spans) => Results.Content(Page.Json(Page.From(spans.Snapshot())), "application/json; charset=utf-8"));
app.MapPost("/v1/traces", async (HttpRequest request, SpanList spans) =>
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

    spans.Add(Otlp.Read(parsed));
    return Results.Bytes(new ExportTraceServiceResponse().ToByteArray(), "application/x-protobuf");
});

app.Run();
return 0;

static Stream ReadBody(HttpRequest request)
{
    foreach (var encoding in request.Headers.ContentEncoding)
    {
        if (encoding is not null && encoding.Contains("gzip", StringComparison.OrdinalIgnoreCase))
            return new GZipStream(request.Body, CompressionMode.Decompress, leaveOpen: true);
    }

    return request.Body;
}
