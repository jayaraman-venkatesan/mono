using System.Net;
using System.Net.Sockets;
using Flow.Cluster;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using OpenTelemetry.Trace;

if (args.Length != 1 || !Uri.TryCreate(args[0], UriKind.Absolute, out var board))
{
    Console.Error.WriteLine("usage: Cluster <board-url>");
    return 2;
}

var builder = Host.CreateApplicationBuilder();
builder.Logging.SetMinimumLevel(LogLevel.Warning);
builder.UseOrleans(silo => silo
    .UseLocalhostClustering(siloPort: FreePort(), gatewayPort: FreePort())
    .AddActivityPropagation());
builder.Services.AddOpenTelemetry()
    .WithTracing(tracing => tracing
        .AddSource("Microsoft.Orleans.Application")
        .AddSource("Microsoft.Orleans.Runtime")
        .AddOtlpExporter(options =>
        {
            options.Protocol = OpenTelemetry.Exporter.OtlpExportProtocol.HttpProtobuf;
            options.Endpoint = new Uri(board.AbsoluteUri.TrimEnd('/') + "/v1/traces");
        }));

using var host = builder.Build();
await host.StartAsync();
try
{
    var client = host.Services.GetRequiredService<IClusterClient>();
    var grain = client.GetGrain<ILingerGrain>(0);
    for (var call = 0; call < 5; call++)
        await grain.Linger();
    if (!host.Services.GetRequiredService<TracerProvider>().ForceFlush(10_000))
        return 1;
}
finally
{
    await host.StopAsync();
}

return 0;

static int FreePort()
{
    var listener = new TcpListener(IPAddress.Loopback, 0);
    listener.Start();
    var port = ((IPEndPoint)listener.LocalEndpoint).Port;
    listener.Stop();
    return port;
}
