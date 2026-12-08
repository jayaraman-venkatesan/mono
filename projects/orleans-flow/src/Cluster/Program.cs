using System.Net;
using Flow.Cluster;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using OpenTelemetry.Trace;

if (!ClusterArgs.TryParse(args, out var config, out var error))
{
    Console.Error.WriteLine(error);
    return 2;
}

var builder = Host.CreateApplicationBuilder();
builder.Logging.SetMinimumLevel(LogLevel.Warning);
builder.Services.AddSingleton(config);

if (config.Role == ProcessRole.Silo)
{
    builder.UseOrleans(silo => silo
        .UseLocalhostClustering(
            siloPort: config.SiloPort,
            gatewayPort: config.GatewayPort,
            primarySiloEndpoint: new IPEndPoint(IPAddress.Loopback, config.PrimaryPort),
            serviceId: ClusterIds.ServiceId,
            clusterId: ClusterIds.ClusterId)
        .AddActivityPropagation());
}
else
{
    builder.UseOrleansClient(client => client.UseLocalhostClustering(
        gatewayPort: config.GatewayPort,
        serviceId: ClusterIds.ServiceId,
        clusterId: ClusterIds.ClusterId));
}

builder.Services.AddOpenTelemetry()
    .WithTracing(tracing => tracing
        .AddSource("Microsoft.Orleans.Application")
        .AddSource(FlowTrace.SourceName)
        .AddOtlpExporter(options =>
        {
            options.Protocol = OpenTelemetry.Exporter.OtlpExportProtocol.HttpProtobuf;
            options.Endpoint = new Uri(config.Board.AbsoluteUri.TrimEnd('/') + "/v1/traces");
        }));

using var host = builder.Build();
try
{
    await host.StartAsync();
    if (config.Role == ProcessRole.Silo)
    {
        await SiloStartup.Join(host.Services);
        await host.WaitForShutdownAsync();
    }
    else
    {
        var status = await GatewayWork.Run(host.Services);
        using var server = StatusServer.Start(config.StatusUrl!, status);
        await host.WaitForShutdownAsync();
    }
}
catch (Exception caught)
{
    Console.Error.WriteLine(caught);
    return 1;
}
finally
{
    await host.StopAsync();
}

return 0;
