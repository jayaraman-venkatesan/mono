using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using DotNet.Testcontainers.Builders;

namespace FlowTests;

public sealed class BoardHomeTest
{
    [Fact]
    public async Task Home_and_board_name_the_slow_method()
    {
        var cancel = TestContext.Current.CancellationToken;
        var root = ProjectRoot();
        AssertNoZipkin(root);

        var boardProject = Path.Combine(root, "src", "Board", "Board.csproj");
        var clusterProject = Path.Combine(root, "src", "Cluster", "Cluster.csproj");
        Assert.True(File.Exists(boardProject), "the board project does not exist");
        Assert.True(File.Exists(clusterProject), "the cluster project does not exist");

        var board = $"http://127.0.0.1:{FreePort()}";
        await using var boardProcess = Start(root, boardProject, board);
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(5) };
        await WaitForBoard(http, board, boardProcess, cancel);

        await using var clusterProcess = Start(root, clusterProject, board);
        var code = await clusterProcess.WaitAsync(TimeSpan.FromSeconds(90), cancel);
        Assert.True(code == 0, clusterProcess.Transcript);

        var card = await ReadCard(http, board, cancel);
        var html = await http.GetStringAsync($"{board}/", cancel);
        Assert.NotNull(card.Method);
        Assert.NotNull(card.P95Milliseconds);
        Assert.EndsWith("/Linger", card.Method);
        Assert.True(card.P95Milliseconds > 400, $"p95 was {card.P95Milliseconds}");
        Assert.Contains(card.Method, html);
        Assert.Contains(card.P95Milliseconds.Value.ToString("0.0", CultureInfo.InvariantCulture), html);
    }

    [Fact(Timeout = 600_000)]
    public async Task Ten_by_five_cluster_shows_the_injections()
    {
        var cancel = TestContext.Current.CancellationToken;
        Environment.SetEnvironmentVariable("TESTCONTAINERS_RYUK_DISABLED", "true");
        var root = ProjectRoot();
        AssertNoZipkin(root);
        AssertBoardIgnoresInjections(root);

        await using var nats = new ContainerBuilder("nats:2.15")
            .WithCommand("-js", "-m", "8222")
            .WithPortBinding(4222, true)
            .WithPortBinding(8222, true)
            .WithWaitStrategy(Wait.ForUnixContainer().UntilHttpRequestIsSucceeded(request =>
                request.ForPort(8222).ForPath("/healthz")))
            .Build();
        await nats.StartAsync(cancel);
        Assert.Contains("nats:2.15", nats.Image.FullName, StringComparison.Ordinal);

        var natsUrl = $"nats://127.0.0.1:{nats.GetMappedPublicPort(4222)}";
        var monitorUrl = $"http://127.0.0.1:{nats.GetMappedPublicPort(8222)}";
        var injections = Path.Combine(Path.GetTempPath(), $"orleans-flow-{Guid.NewGuid():N}.json");
        await File.WriteAllTextAsync(
            injections,
            """{"slowProjection":true,"hotGrain":true,"backlog":true,"stuckSaga":true}""",
            cancel);

        var boardProject = Path.Combine(root, "src", "Board", "Board.csproj");
        var clusterProject = Path.Combine(root, "src", "Cluster", "Cluster.csproj");
        Build(root, boardProject);
        Build(root, clusterProject);

        var board = $"http://127.0.0.1:{FreePort()}";
        var children = new List<Child>();
        try
        {
            var boardProcess = Start(root, boardProject, true, board);
            children.Add(boardProcess);
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(5) };
            await WaitForBoard(http, board, boardProcess, cancel);

            var primarySilo = FreePort();
            var primaryGateway = FreePort();
            var primary = Start(
                root,
                clusterProject,
                true,
                "silo",
                board,
                injections,
                natsUrl,
                primarySilo.ToString(CultureInfo.InvariantCulture),
                primaryGateway.ToString(CultureInfo.InvariantCulture),
                primarySilo.ToString(CultureInfo.InvariantCulture));
            children.Add(primary);
            await WaitForPort(primarySilo, primary, cancel);

            var joined = new List<(Child Process, int Port)>();
            for (var index = 1; index < 10; index++)
            {
                var siloPort = FreePort();
                var gatewayPort = FreePort();
                var silo = Start(
                    root,
                    clusterProject,
                    true,
                    "silo",
                    board,
                    injections,
                    natsUrl,
                    siloPort.ToString(CultureInfo.InvariantCulture),
                    gatewayPort.ToString(CultureInfo.InvariantCulture),
                    primarySilo.ToString(CultureInfo.InvariantCulture));
                children.Add(silo);
                joined.Add((silo, siloPort));
            }

            foreach (var (process, port) in joined)
                await WaitForPort(port, process, cancel);

            var statusUrl = $"http://127.0.0.1:{FreePort()}";
            var gateway = Start(
                root,
                clusterProject,
                true,
                "gateway",
                board,
                injections,
                natsUrl,
                primaryGateway.ToString(CultureInfo.InvariantCulture),
                statusUrl,
                primarySilo.ToString(CultureInfo.InvariantCulture));
            children.Add(gateway);
            var status = await ReadStatus(http, statusUrl, gateway, cancel);

            Assert.NotNull(status.Silos);
            Assert.Equal(10, status.Silos.Length);
            foreach (var silo in status.Silos)
            {
                Assert.NotNull(silo.Domains);
                Assert.Equal(
                    new[] { "catalog", "checkout", "inventory", "messaging", "orders" },
                    silo.Domains.OrderBy(name => name, StringComparer.Ordinal).ToArray());
            }

            Assert.False(string.IsNullOrEmpty(status.HotKey));
            Assert.True(status.HotCalls > 1, $"hot calls were {status.HotCalls}");
            Assert.NotNull(status.Consumers);
            Assert.True(status.Consumers.Length >= 2);
            Assert.True(status.Consumers.Max(item => item.Pending) > status.Consumers.Min(item => item.Pending));
            Assert.False(string.IsNullOrEmpty(status.SkippedStep));
            Assert.NotNull(status.CheckoutSteps);
            Assert.NotEmpty(status.CheckoutSteps);
            Assert.DoesNotContain(status.SkippedStep, status.CheckoutSteps);
            Assert.True(status.JournalVersion > 0);

            var monitor = await http.GetStringAsync($"{monitorUrl}/jsz?streams=1&consumers=1", cancel);
            using var monitorDoc = JsonDocument.Parse(monitor);
            var consumers = CountConsumers(monitorDoc.RootElement);
            Assert.True(consumers > 0, $"monitor URL has no consumers: {monitor}");

            var card = await ReadCard(http, board, cancel, TimeSpan.FromSeconds(60));
            var html = await http.GetStringAsync($"{board}/", cancel);
            var boardJson = await http.GetStringAsync($"{board}/board", cancel);
            Assert.NotNull(card.Method);
            Assert.NotNull(card.P95Milliseconds);
            Assert.EndsWith("/Project", card.Method, StringComparison.Ordinal);
            Assert.True(card.P95Milliseconds > 400, $"p95 was {card.P95Milliseconds}");
            Assert.Contains(card.Method, html, StringComparison.Ordinal);
            Assert.Contains(card.P95Milliseconds.Value.ToString("0.0", CultureInfo.InvariantCulture), html, StringComparison.Ordinal);
            using var boardDoc = JsonDocument.Parse(boardJson);
            Assert.Equal(
                new[] { "method", "p95Milliseconds" },
                boardDoc.RootElement.EnumerateObject().Select(property => property.Name).ToArray());
            Assert.Equal(new[] { "method", "p95" }, HtmlIds(html));
        }
        finally
        {
            foreach (var child in children)
                await child.DisposeAsync();
            if (File.Exists(injections))
                File.Delete(injections);
        }
    }

    static void AssertBoardIgnoresInjections(string root)
    {
        var boardSrc = Path.Combine(root, "src", "Board");
        foreach (var file in Directory.EnumerateFiles(boardSrc, "*.cs", SearchOption.AllDirectories))
        {
            var text = File.ReadAllText(file);
            Assert.DoesNotContain("slowProjection", text, StringComparison.Ordinal);
            Assert.DoesNotContain("stuckSaga", text, StringComparison.Ordinal);
        }
    }

    static void AssertNoZipkin(string root)
    {
        IEnumerable<string> files = [];
        if (Directory.Exists(root))
        {
            files = Directory.EnumerateFiles(root, "*.csproj", SearchOption.AllDirectories)
                .Concat(Directory.EnumerateFiles(root, "packages.lock.json", SearchOption.AllDirectories));
        }

        foreach (var file in files)
        {
            var text = File.ReadAllText(file);
            Assert.DoesNotContain("zipkin", text, StringComparison.OrdinalIgnoreCase);
        }
    }

    static async Task WaitForBoard(HttpClient http, string board, Child process, CancellationToken cancel)
    {
        var until = DateTime.UtcNow + TimeSpan.FromSeconds(60);
        Exception? last = null;
        while (DateTime.UtcNow < until)
        {
            cancel.ThrowIfCancellationRequested();
            if (process.HasExited)
                Assert.Fail($"board exited {process.ExitCode}: {process.Transcript}");
            try
            {
                var response = await http.GetAsync($"{board}/board", cancel);
                if (response.IsSuccessStatusCode)
                    return;
            }
            catch (Exception error) when (error is HttpRequestException or TaskCanceledException && !cancel.IsCancellationRequested)
            {
                last = error;
            }

            await Task.Delay(200, cancel);
        }

        Assert.Fail($"board did not answer GET /board: {last?.Message} {process.Transcript}");
    }

    static async Task<CardBody> ReadCard(HttpClient http, string board, CancellationToken cancel, TimeSpan? timeout = null)
    {
        var until = DateTime.UtcNow + (timeout ?? TimeSpan.FromSeconds(20));
        string? json = null;
        while (DateTime.UtcNow < until)
        {
            cancel.ThrowIfCancellationRequested();
            json = await http.GetStringAsync($"{board}/board", cancel);
            var card = JsonSerializer.Deserialize<CardBody>(json);
            if (card?.Method is { Length: > 0 } && card.P95Milliseconds is not null)
                return card;
            await Task.Delay(200, cancel);
        }

        Assert.Fail($"GET /board did not name a method: {json}");
        throw new InvalidOperationException();
    }

    static async Task WaitForPort(int port, Child process, CancellationToken cancel)
    {
        var until = DateTime.UtcNow + TimeSpan.FromSeconds(90);
        while (DateTime.UtcNow < until)
        {
            cancel.ThrowIfCancellationRequested();
            if (process.HasExited)
                Assert.Fail($"process exited {process.ExitCode}: {process.Transcript}");
            try
            {
                using var tcp = new TcpClient();
                await tcp.ConnectAsync(IPAddress.Loopback, port, cancel);
                return;
            }
            catch (SocketException)
            {
                await Task.Delay(200, cancel);
            }
        }

        Assert.Fail($"port {port} did not open: {process.Transcript}");
    }

    static async Task<StatusBody> ReadStatus(HttpClient http, string statusUrl, Child gateway, CancellationToken cancel)
    {
        var until = DateTime.UtcNow + TimeSpan.FromSeconds(180);
        string? body = null;
        Exception? last = null;
        while (DateTime.UtcNow < until)
        {
            cancel.ThrowIfCancellationRequested();
            if (gateway.HasExited)
                Assert.Fail($"gateway exited {gateway.ExitCode}: {gateway.Transcript}");
            try
            {
                var response = await http.GetAsync($"{statusUrl}/status", cancel);
                body = await response.Content.ReadAsStringAsync(cancel);
                if (response.IsSuccessStatusCode)
                {
                    var status = JsonSerializer.Deserialize<StatusBody>(body);
                    if (status?.Silos is { Length: 10 })
                        return status;
                }
            }
            catch (Exception error) when (error is HttpRequestException or TaskCanceledException && !cancel.IsCancellationRequested)
            {
                last = error;
            }

            await Task.Delay(200, cancel);
        }

        Assert.Fail($"gateway status did not report ten silos: {last?.Message} {body} {gateway.Transcript}");
        throw new InvalidOperationException();
    }

    static int CountConsumers(JsonElement element)
    {
        var count = 0;
        if (element.ValueKind == JsonValueKind.Object)
        {
            foreach (var property in element.EnumerateObject())
            {
                if (property.NameEquals("consumer_detail") && property.Value.ValueKind == JsonValueKind.Array)
                    count += property.Value.GetArrayLength();
                else
                    count += CountConsumers(property.Value);
            }
        }
        else if (element.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in element.EnumerateArray())
                count += CountConsumers(item);
        }

        return count;
    }

    static string[] HtmlIds(string html)
    {
        const string marker = "id=\"";
        var ids = new List<string>();
        var index = 0;
        while ((index = html.IndexOf(marker, index, StringComparison.Ordinal)) >= 0)
        {
            index += marker.Length;
            var end = html.IndexOf('"', index);
            if (end < 0)
                break;
            ids.Add(html[index..end]);
            index = end + 1;
        }

        return ids.ToArray();
    }

    static void Build(string root, string project)
    {
        var start = new ProcessStartInfo
        {
            FileName = "dotnet",
            WorkingDirectory = root,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        start.ArgumentList.Add("build");
        start.ArgumentList.Add(project);
        start.ArgumentList.Add("--configuration");
        start.ArgumentList.Add("Release");
        start.ArgumentList.Add("--nologo");
        start.Environment["DOTNET_CLI_TELEMETRY_OPTOUT"] = "1";
        start.Environment["DOTNET_NOLOGO"] = "1";
        using var process = Process.Start(start) ?? throw new InvalidOperationException("dotnet did not start");
        var output = process.StandardOutput.ReadToEnd() + process.StandardError.ReadToEnd();
        process.WaitForExit();
        Assert.True(process.ExitCode == 0, output);
    }

    static Child Start(string root, string project, params string[] arguments) =>
        Start(root, project, false, arguments);

    static Child Start(string root, string project, bool noBuild, params string[] arguments)
    {
        var start = new ProcessStartInfo
        {
            FileName = "dotnet",
            WorkingDirectory = root,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        start.ArgumentList.Add("run");
        start.ArgumentList.Add("--project");
        start.ArgumentList.Add(project);
        start.ArgumentList.Add("--configuration");
        start.ArgumentList.Add("Release");
        start.ArgumentList.Add("--no-launch-profile");
        if (noBuild)
            start.ArgumentList.Add("--no-build");
        start.ArgumentList.Add("--");
        foreach (var argument in arguments)
            start.ArgumentList.Add(argument);
        start.Environment["DOTNET_CLI_TELEMETRY_OPTOUT"] = "1";
        start.Environment["DOTNET_NOLOGO"] = "1";
        start.Environment["OTEL_BSP_SCHEDULE_DELAY"] = "500";
        return Child.Start(start);
    }

    static string ProjectRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "project.toml")))
                return dir.FullName;
            dir = dir.Parent;
        }

        throw new InvalidOperationException("project.toml was not found from the test output directory");
    }

    static int FreePort()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }

    sealed record CardBody(
        [property: JsonPropertyName("method")] string? Method,
        [property: JsonPropertyName("p95Milliseconds")] double? P95Milliseconds);

    sealed record StatusBody(
        [property: JsonPropertyName("silos")] SiloBody[]? Silos,
        [property: JsonPropertyName("hotKey")] string? HotKey,
        [property: JsonPropertyName("hotCalls")] int HotCalls,
        [property: JsonPropertyName("consumers")] ConsumerBody[]? Consumers,
        [property: JsonPropertyName("checkoutSteps")] string[]? CheckoutSteps,
        [property: JsonPropertyName("skippedStep")] string? SkippedStep,
        [property: JsonPropertyName("journalVersion")] int JournalVersion);

    sealed record SiloBody(
        [property: JsonPropertyName("address")] string? Address,
        [property: JsonPropertyName("domains")] string[]? Domains);

    sealed record ConsumerBody(
        [property: JsonPropertyName("name")] string? Name,
        [property: JsonPropertyName("pending")] long Pending);

    sealed class Child : IAsyncDisposable
    {
        readonly Process _process;
        readonly StringBuilder _output = new();

        Child(Process process) => _process = process;

        public string Transcript => _output.ToString();

        public bool HasExited => _process.HasExited;

        public int ExitCode => _process.ExitCode;

        public static Child Start(ProcessStartInfo start)
        {
            var process = new Process { StartInfo = start, EnableRaisingEvents = true };
            var child = new Child(process);
            process.OutputDataReceived += (_, eventArgs) => child.Append(eventArgs.Data);
            process.ErrorDataReceived += (_, eventArgs) => child.Append(eventArgs.Data);
            if (!process.Start())
                throw new InvalidOperationException("dotnet did not start");
            process.BeginOutputReadLine();
            process.BeginErrorReadLine();
            return child;
        }

        public async Task<int> WaitAsync(TimeSpan timeout, CancellationToken cancel)
        {
            using var limit = new CancellationTokenSource(timeout);
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancel, limit.Token);
            try
            {
                await _process.WaitForExitAsync(linked.Token);
            }
            catch (OperationCanceledException) when (!cancel.IsCancellationRequested)
            {
                Kill();
                Assert.Fail($"process did not exit within {timeout.TotalSeconds:0}s: {Transcript}");
            }

            return _process.ExitCode;
        }

        public async ValueTask DisposeAsync()
        {
            Kill();
            if (!_process.HasExited)
                await _process.WaitForExitAsync();
            _process.Dispose();
        }

        void Append(string? line)
        {
            if (line is null)
                return;
            lock (_output)
                _output.AppendLine(line);
        }

        void Kill()
        {
            if (_process.HasExited)
                return;
            _process.Kill(entireProcessTree: true);
        }
    }
}
