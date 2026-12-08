using System.Globalization;
using System.Text.Json;

namespace Flow.Cluster;

public enum ProcessRole
{
    Silo,
    Gateway,
}

public sealed record Injections(bool SlowProjection, bool HotGrain, bool Backlog, bool StuckSaga);

public sealed record ClusterConfig(
    ProcessRole Role,
    Uri Board,
    Injections Injections,
    string NatsUrl,
    int SiloPort,
    int GatewayPort,
    int PrimaryPort,
    Uri? StatusUrl);

static class ClusterIds
{
    public const string ServiceId = "orleans-flow";
    public const string ClusterId = "orleans-flow";
}

static class Domains
{
    public static readonly (string Name, Type Grain)[] All =
    [
        ("catalog", typeof(IProjectionGrain)),
        ("inventory", typeof(IHotGrain)),
        ("messaging", typeof(IInboxGrain)),
        ("checkout", typeof(ICheckoutGrain)),
        ("orders", typeof(IOrderGrain)),
    ];

    public static string[] Names()
    {
        var names = new string[All.Length];
        for (var index = 0; index < All.Length; index++)
            names[index] = All[index].Name;
        return names;
    }
}

static class FlowTrace
{
    public const string SourceName = "Flow.Cluster";
    public const string Step = "flow.step";
    public static readonly System.Diagnostics.ActivitySource Source = new(SourceName);
}

static class ClusterArgs
{
    public static bool TryParse(string[] args, out ClusterConfig config, out string error)
    {
        config = null!;
        error = """
            usage: Cluster silo <board-url> <injections> <nats-url> <silo-port> <gateway-port> <primary-port>
            usage: Cluster gateway <board-url> <injections> <nats-url> <gateway-port> <status-url> <primary-port>
            """;
        if (args.Length != 7 || args[0] is not ("silo" or "gateway"))
            return false;
        if (!Uri.TryCreate(args[1], UriKind.Absolute, out var board))
            return false;
        if (!Uri.TryCreate(args[3], UriKind.Absolute, out _))
            return false;

        Injections injections;
        try
        {
            injections = InjectionsFile.Read(args[2]);
        }
        catch (Exception caught) when (caught is IOException or JsonException or FormatException)
        {
            return false;
        }

        if (args[0] == "silo")
        {
            if (!TryPort(args[4], out var siloPort) || !TryPort(args[5], out var gatewayPort) || !TryPort(args[6], out var primaryPort))
                return false;
            config = new ClusterConfig(ProcessRole.Silo, board, injections, args[3], siloPort, gatewayPort, primaryPort, null);
            return true;
        }

        if (!TryPort(args[4], out var clientGateway) || !Uri.TryCreate(args[5], UriKind.Absolute, out var status) || !TryPort(args[6], out var primary))
            return false;
        config = new ClusterConfig(ProcessRole.Gateway, board, injections, args[3], 0, clientGateway, primary, status);
        return true;
    }

    static bool TryPort(string text, out int port) =>
        int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out port) && port is > 0 and < 65536;
}

static class InjectionsFile
{
    public static Injections Read(string path)
    {
        using var document = JsonDocument.Parse(File.ReadAllText(path));
        var root = document.RootElement;
        return new Injections(
            Flag(root, "slowProjection"),
            Flag(root, "hotGrain"),
            Flag(root, "backlog"),
            Flag(root, "stuckSaga"));
    }

    static bool Flag(JsonElement root, string name)
    {
        if (!root.TryGetProperty(name, out var value) || value.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
            throw new FormatException($"injection {name} must be a boolean");
        return value.GetBoolean();
    }
}
