using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using Npgsql;

namespace MartenHarness;

/// <summary>
/// Runs a corpus through a TCP proxy that decodes what Npgsql sends to PostgreSQL, and
/// renders it as stable text. The proxy sees the wire, not Marten's objects, so it records
/// every statement (schema migration and Npgsql's own queries included) with the exact
/// parameter bytes the server receives, whatever .NET type Marten bound them as.
/// </summary>
public static class Recorder
{
    const string Schema = "mf_recorder";

    public static async Task<string> RecordAsync(string connection, IReadOnlyList<Step> steps)
    {
        await Db.DropSchemaAsync(connection, Schema);
        var upstream = new NpgsqlConnectionStringBuilder(connection);
        var log = new WireLog(FixedIds(steps));

        await using (var proxy = new WireProxy(upstream.Host ?? "127.0.0.1", upstream.Port, log))
        {
            var viaProxy = new NpgsqlConnectionStringBuilder(connection)
            {
                Host = "127.0.0.1",
                Port = proxy.Port,
                SslMode = SslMode.Disable,
            }.ConnectionString;

            using var store = Db.Store(viaProxy, Schema);
            log.Mark("-- schema");
            await store.Storage.ApplyAllConfiguredChangesToDatabaseAsync();
            for (var i = 0; i < steps.Count; i++)
            {
                log.Mark($"-- step {i} {steps[i].GetType().Name}");
                await RunAsync(store, steps[i]);
            }
        }

        return log.Text();
    }

    static async Task RunAsync(Marten.IDocumentStore store, Step step)
    {
        switch (step)
        {
            case StartStreamStep s:
                await Ops.StartStreamAsync(store, s.Stream, s.Events);
                break;
            case AppendStep s:
                await Ops.AppendAsync(store, s.Stream, s.ExpectedVersion, s.Events);
                break;
            case FetchForWritingStep s:
                Expect(await Ops.FetchForWritingAndAppendAsync(store, s.Stream, s.Events), s.ExpectedFolded, step);
                break;
            case AggregateStep s:
                Expect(await Ops.AggregateAsync(store, s.Stream), s.ExpectedFolded, step);
                break;
            case UpsertStep s:
                await Ops.UpsertAsync(store, s.Document);
                break;
            case CommandStep s:
                await Ops.CommandAsync(store, s.Stream, s.ExpectedVersion, s.Events, s.Document);
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(step), step.GetType().Name);
        }
    }

    static void Expect(int folded, int expected, Step step)
    {
        if (folded != expected) throw new InvalidOperationException($"{step.GetType().Name} folded {folded} events, expected {expected}");
    }

    /// <summary>Ids the corpus chose. They print as themselves; any other uuid was generated during the run.</summary>
    static HashSet<Guid> FixedIds(IEnumerable<Step> steps) => steps.SelectMany<Step, Guid>(step => step switch
    {
        StartStreamStep s => [s.Stream],
        AppendStep s => [s.Stream],
        FetchForWritingStep s => [s.Stream],
        AggregateStep s => [s.Stream],
        UpsertStep s => [s.Document.Id],
        CommandStep s => [s.Stream, s.Document.Id],
        _ => [],
    }).ToHashSet();
}

/// <summary>
/// The rendered recording. Values that differ between runs by design (uuids the run generated,
/// timestamps) are numbered in order of first appearance, so equal behavior gives equal text.
/// </summary>
sealed class WireLog(IReadOnlySet<Guid> fixedIds)
{
    const int InlineTextBytes = 128;
    const int InlineBinaryBytes = 64;

    static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);
    static readonly JsonSerializerOptions Quoting = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    static readonly Dictionary<uint, string> TypeNames = new()
    {
        [0] = "unspecified", [16] = "bool", [17] = "bytea", [18] = "char", [19] = "name", [20] = "int8", [21] = "int2",
        [23] = "int4", [25] = "text", [26] = "oid", [114] = "json", [199] = "json[]", [700] = "float4", [701] = "float8",
        [1000] = "bool[]", [1001] = "bytea[]", [1005] = "int2[]", [1007] = "int4[]", [1009] = "text[]", [1015] = "varchar[]",
        [1016] = "int8[]", [1021] = "float4[]", [1022] = "float8[]", [1043] = "varchar", [1082] = "date",
        [1114] = "timestamp", [1115] = "timestamp[]", [1184] = "timestamptz", [1185] = "timestamptz[]",
        [1700] = "numeric", [2950] = "uuid", [2951] = "uuid[]", [3802] = "jsonb", [3807] = "jsonb[]",
    };

    static readonly HashSet<uint> ArrayTypes = [199, 1000, 1001, 1005, 1007, 1009, 1015, 1016, 1021, 1022, 1115, 1185, 2951, 3807];

    readonly StringBuilder text = new();
    readonly Dictionary<Guid, int> guids = new();
    readonly Dictionary<long, int> times = new();
    readonly List<Exception> errors = [];

    public void Mark(string line)
    {
        lock (text) text.Append(line).Append('\n');
    }

    public void Fail(Exception error)
    {
        lock (text) errors.Add(error);
    }

    public string Text()
    {
        lock (text)
        {
            if (errors.Count > 0) throw new AggregateException("The wire decoder failed; the recording is incomplete.", errors);
            return text.ToString();
        }
    }

    public void Startup(ReadOnlySpan<byte> body)
    {
        var reader = new WireReader(body);
        var line = new StringBuilder("STARTUP");
        for (var name = reader.CString(); name.Length > 0; name = reader.CString())
            line.Append(' ').Append(name).Append('=').Append(reader.CString());
        Mark(line.ToString());
    }

    /// <summary>Renders one frontend message. Messages that only drive the protocol (Describe, Execute, Flush, Close, Terminate) and passwords are left out.</summary>
    public void Message(char type, ReadOnlySpan<byte> body, Dictionary<string, uint[]> statements)
    {
        var reader = new WireReader(body);
        lock (text)
        {
            switch (type)
            {
                case 'Q':
                    text.Append("Q\n");
                    Sql(reader.CString());
                    break;
                case 'P':
                {
                    var name = reader.CString();
                    var sql = reader.CString();
                    var oids = new uint[reader.Int16()];
                    for (var i = 0; i < oids.Length; i++) oids[i] = reader.UInt32();
                    statements[name] = oids;
                    text.Append("P ").Append(name.Length == 0 ? "" : name + " ")
                        .Append('(').Append(string.Join(", ", oids.Select(TypeName))).Append(")\n");
                    Sql(sql);
                    break;
                }
                case 'B':
                {
                    reader.CString(); // portal
                    var statement = reader.CString();
                    var formats = new short[reader.Int16()];
                    for (var i = 0; i < formats.Length; i++) formats[i] = reader.Int16();
                    var oids = statements.GetValueOrDefault(statement) ?? [];
                    var count = reader.Int16();
                    text.Append("B ").Append(statement.Length == 0 ? "" : statement + " ").Append(count).Append(" params\n");
                    for (var i = 0; i < count; i++)
                    {
                        var oid = i < oids.Length ? oids[i] : 0;
                        var format = formats.Length switch { 0 => 0, 1 => formats[0], _ => formats[i] };
                        var length = reader.Int32();
                        text.Append("  $").Append(i + 1).Append(' ').Append(TypeName(oid)).Append(' ');
                        text.Append(length < 0 ? "null" : format == 0 ? Text(reader.Bytes(length)) : Value(oid, reader.Bytes(length)));
                        text.Append('\n');
                    }
                    break;
                }
                case 'S':
                    text.Append("S\n");
                    break;
                case 'D' or 'E' or 'H' or 'C' or 'X' or 'p':
                    break;
                default:
                    text.Append(type).Append(' ').Append(Digest(body)).Append('\n');
                    break;
            }
        }
    }

    void Sql(string sql)
    {
        foreach (var line in sql.Replace("\r", "\\r").Split('\n')) text.Append("  ").Append(line).Append('\n');
    }

    static string TypeName(uint oid) => TypeNames.GetValueOrDefault(oid) ?? $"oid{oid}";

    string Value(uint oid, ReadOnlySpan<byte> value)
    {
        if (ArrayTypes.Contains(oid)) return Array(value);
        return oid switch
        {
            16 => value[0] != 0 ? "true" : "false",
            21 => BinaryPrimitives.ReadInt16BigEndian(value).ToString(),
            23 => BinaryPrimitives.ReadInt32BigEndian(value).ToString(),
            20 => BinaryPrimitives.ReadInt64BigEndian(value).ToString(),
            26 => BinaryPrimitives.ReadUInt32BigEndian(value).ToString(),
            2950 => Guid(new Guid(value, bigEndian: true)),
            1114 or 1184 => "t" + Number(times, BinaryPrimitives.ReadInt64BigEndian(value)),
            18 or 19 or 25 or 114 or 1043 => Text(value),
            3802 when value.Length > 0 && value[0] == 1 => Text(value[1..]),
            _ => Binary(value),
        };
    }

    string Array(ReadOnlySpan<byte> value)
    {
        var reader = new WireReader(value);
        var dimensions = reader.Int32();
        reader.Int32(); // has-nulls flag
        var element = reader.UInt32();
        var count = dimensions == 0 ? 0 : 1;
        for (var d = 0; d < dimensions; d++)
        {
            count *= reader.Int32();
            reader.Int32(); // lower bound
        }
        var items = new string[count];
        for (var i = 0; i < count; i++)
        {
            var length = reader.Int32();
            items[i] = length < 0 ? "null" : Value(element, reader.Bytes(length));
        }
        return (dimensions > 1 ? $"{dimensions}d" : "") + "[" + string.Join(", ", items) + "]";
    }

    string Guid(Guid id) => fixedIds.Contains(id) ? id.ToString() : "g" + Number(guids, id);

    static int Number<T>(Dictionary<T, int> seen, T key) where T : notnull
    {
        if (!seen.TryGetValue(key, out var n)) seen[key] = n = seen.Count + 1;
        return n;
    }

    static string Text(ReadOnlySpan<byte> value)
    {
        if (value.Length > InlineTextBytes) return Digest(value);
        try
        {
            return JsonSerializer.Serialize(StrictUtf8.GetString(value), Quoting);
        }
        catch (DecoderFallbackException)
        {
            return Binary(value);
        }
    }

    static string Binary(ReadOnlySpan<byte> value) =>
        value.Length > InlineBinaryBytes ? Digest(value) : "0x" + Convert.ToHexStringLower(value);

    static string Digest(ReadOnlySpan<byte> value) => $"({value.Length} bytes, sha256 {Convert.ToHexStringLower(SHA256.HashData(value))})";
}

ref struct WireReader(ReadOnlySpan<byte> span)
{
    ReadOnlySpan<byte> rest = span;

    public string CString()
    {
        var end = rest.IndexOf((byte)0);
        var value = Encoding.UTF8.GetString(rest[..end]);
        rest = rest[(end + 1)..];
        return value;
    }

    public short Int16() => BinaryPrimitives.ReadInt16BigEndian(Bytes(2));

    public int Int32() => BinaryPrimitives.ReadInt32BigEndian(Bytes(4));

    public uint UInt32() => BinaryPrimitives.ReadUInt32BigEndian(Bytes(4));

    public ReadOnlySpan<byte> Bytes(int length)
    {
        var value = rest[..length];
        rest = rest[length..];
        return value;
    }
}

/// <summary>Splits the client's byte stream into PostgreSQL frontend messages.</summary>
sealed class FrontendDecoder(WireLog log)
{
    const int ProtocolVersion3 = 196608;

    readonly Dictionary<string, uint[]> statements = new();
    byte[] buffer = new byte[64 * 1024];
    int count;
    bool started;
    bool broken;

    public void Feed(ReadOnlySpan<byte> data)
    {
        if (broken) return;
        try
        {
            if (count + data.Length > buffer.Length) System.Array.Resize(ref buffer, Math.Max(buffer.Length * 2, count + data.Length));
            data.CopyTo(buffer.AsSpan(count));
            count += data.Length;
            Drain();
        }
        catch (Exception error)
        {
            broken = true;
            log.Fail(error);
        }
    }

    void Drain()
    {
        var position = 0;
        while (true)
        {
            var rest = buffer.AsSpan(position, count - position);
            if (!started)
            {
                // Untyped: a startup message, or an SSL, GSS or cancel request. Only startup is recorded.
                if (rest.Length < 8) break;
                var length = BinaryPrimitives.ReadInt32BigEndian(rest);
                if (rest.Length < length) break;
                if (BinaryPrimitives.ReadInt32BigEndian(rest[4..]) == ProtocolVersion3)
                {
                    started = true;
                    log.Startup(rest[8..length]);
                }
                position += length;
            }
            else
            {
                if (rest.Length < 5) break;
                var length = BinaryPrimitives.ReadInt32BigEndian(rest[1..]);
                if (rest.Length < 1 + length) break;
                log.Message((char)rest[0], rest[5..(1 + length)], statements);
                position += 1 + length;
            }
        }
        buffer.AsSpan(position, count - position).CopyTo(buffer);
        count -= position;
    }
}

/// <summary>Relays each client connection to PostgreSQL, decoding the client's side before forwarding it.</summary>
sealed class WireProxy : IAsyncDisposable
{
    readonly TcpListener listener = new(IPAddress.Loopback, 0);
    readonly CancellationTokenSource stop = new();
    readonly List<Task> sessions = [];
    readonly string host;
    readonly int port;
    readonly WireLog log;
    readonly Task accepting;

    public WireProxy(string host, int port, WireLog log)
    {
        this.host = host;
        this.port = port;
        this.log = log;
        listener.Start();
        accepting = AcceptAsync();
    }

    public int Port => ((IPEndPoint)listener.LocalEndpoint).Port;

    async Task AcceptAsync()
    {
        try
        {
            while (true)
            {
                var client = await listener.AcceptTcpClientAsync(stop.Token);
                lock (sessions) sessions.Add(RelayAsync(client));
            }
        }
        catch (Exception) when (stop.IsCancellationRequested)
        {
        }
    }

    async Task RelayAsync(TcpClient client)
    {
        using var server = new TcpClient { NoDelay = true };
        using (client)
        {
            client.NoDelay = true;
            try
            {
                await server.ConnectAsync(host, port, stop.Token);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            var fromClient = client.GetStream();
            var toServer = server.GetStream();
            var decoder = new FrontendDecoder(log);

            var up = Task.Run(async () =>
            {
                var chunk = new byte[64 * 1024];
                int read;
                while ((read = await fromClient.ReadAsync(chunk, stop.Token)) > 0)
                {
                    // Decode before forwarding: a message is logged before the server can answer it,
                    // so the log order follows the client's order across connections.
                    decoder.Feed(chunk.AsSpan(0, read));
                    await toServer.WriteAsync(chunk.AsMemory(0, read), stop.Token);
                }
            });
            var down = toServer.CopyToAsync(fromClient, stop.Token);

            await Task.WhenAny(up, down);
            client.Close();
            server.Close();
            try
            {
                await Task.WhenAll(up, down);
            }
            catch (Exception error) when (error is IOException or SocketException or ObjectDisposedException or OperationCanceledException)
            {
                // One side closed; the other side's pump ends with this.
            }
        }
    }

    public async ValueTask DisposeAsync()
    {
        stop.Cancel();
        listener.Stop();
        await accepting;
        Task[] running;
        lock (sessions) running = [.. sessions];
        await Task.WhenAll(running);
        stop.Dispose();
    }
}
