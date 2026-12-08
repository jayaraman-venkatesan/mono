using System.Net;
using Flow.Cluster;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using OpenTelemetry.Trace;

var launch = ClusterArgs.Parse(args, out var error);
if (launch is null)
{
    Console.Error.WriteLine(error);
    return 2;
}

var builder = Host.CreateApplicationBuilder();
builder.Logging.SetMinimumLevel(LogLevel.Warning);
builder.Services.AddSingleton(launch.Config);

switch (launch)
{
    case SiloLaunch silo:
        builder.UseOrleans(siloBuilder => siloBuilder
            .UseLocalhostClustering(
                siloPort: silo.SiloPort,
                gatewayPort: silo.GatewayPort,
                primarySiloEndpoint: new IPEndPoint(IPAddress.Loopback, silo.PrimaryPort),
                serviceId: ClusterIds.ServiceId,
                clusterId: ClusterIds.ClusterId)
            .AddActivityPropagation());
        break;
    case GatewayLaunch gateway:
        builder.UseOrleansClient(client => client.UseLocalhostClustering(
            gatewayPort: gateway.GatewayPort,
            serviceId: ClusterIds.ServiceId,
            clusterId: ClusterIds.ClusterId));
        break;
    default:
        Console.Error.WriteLine(error);
        return 2;
}

builder.Services.AddOpenTelemetry()
    .WithTracing(tracing => tracing
        .AddSource("Microsoft.Orleans.Application")
        .AddSource(FlowTrace.SourceName)
        .AddOtlpExporter(options =>
        {
            options.Protocol = OpenTelemetry.Exporter.OtlpExportProtocol.HttpProtobuf;
            options.Endpoint = new Uri(launch.Config.Board.AbsoluteUri.TrimEnd('/') + "/v1/traces");
        }));

using var host = builder.Build();
try
{
    await host.StartAsync();
    switch (launch)
    {
        case SiloLaunch:
            await SiloStartup.Join(host.Services);
            await host.WaitForShutdownAsync();
            break;
        case GatewayLaunch gateway:
            var status = await GatewayWork.Run(host.Services);
            using (var server = StatusServer.Start(gateway.StatusUrl, status))
                await host.WaitForShutdownAsync();
            break;
        default:
            return 2;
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
