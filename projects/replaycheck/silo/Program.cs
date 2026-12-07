using System.Net;
using System.Net.Sockets;
using Marten;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Orleans.Hosting;
using ReplayCheck.Silo;

if (args.Length != 2)
{
    Console.Error.WriteLine("usage: ReplayCheck.Silo <nats-url> <connection>");
    return 2;
}

var store = await LedgerStore.Open(args[1], CancellationToken.None);
var gate = new ProofGate();
var builder = Host.CreateApplicationBuilder();
builder.Logging.ClearProviders();
builder.UseOrleans(silo => silo.UseLocalhostClustering(siloPort: FreePort(), gatewayPort: FreePort()));
builder.Services.AddSingleton<IDocumentStore>(store);
builder.Services.AddSingleton(new ProofSettings(args[0]));
builder.Services.AddSingleton(gate);
builder.Services.AddSingleton<ProofWorker>();
using var host = builder.Build();
await host.StartAsync();
try
{
    await host.Services.GetRequiredService<ProofWorker>().Execute(CancellationToken.None);
}
finally
{
    await host.StopAsync();
}
return gate.Code;

static int FreePort()
{
    var listener = new TcpListener(IPAddress.Loopback, 0);
    listener.Start();
    var port = ((IPEndPoint)listener.LocalEndpoint).Port;
    listener.Stop();
    return port;
}
