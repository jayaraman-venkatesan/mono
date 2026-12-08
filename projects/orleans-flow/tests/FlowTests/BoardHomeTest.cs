using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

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

    static async Task<CardBody> ReadCard(HttpClient http, string board, CancellationToken cancel)
    {
        var until = DateTime.UtcNow + TimeSpan.FromSeconds(20);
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

    static Child Start(string root, string project, string argument)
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
        start.ArgumentList.Add("--");
        start.ArgumentList.Add(argument);
        start.Environment["DOTNET_CLI_TELEMETRY_OPTOUT"] = "1";
        start.Environment["DOTNET_NOLOGO"] = "1";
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
