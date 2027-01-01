using System.Diagnostics;
using System.Net.NetworkInformation;
using System.Security.Cryptography;

namespace SilverLauncher;

public sealed class LunariaServers(Settings settings) : IDisposable
{
    public const string Url = "http://127.0.0.1:10010/";
    public const int AdminPort = 30010;
    private static readonly int[] Ports = [10010, 10020, 30000, 30002, AdminPort];
    public static readonly (string Name, int Port)[] All = [("QueryGateway", 10020), ("SdkServer", 10010), ("GameServer", 30000)];

    private readonly List<Process> _running = [];

    private readonly string _pidFile = Path.Combine(settings.ProfilesDir, "servers.txt");
    private long _logPosition;

    public string AdminToken { get; } = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));

    private string ServerLog => Path.Combine(settings.LogsDir, "GameServer.log");
    private string DllOf(string name) => Path.Combine(settings.LunariaDir, "Source", $"Lunaria.{name}", "bin", "Release", "net10.0", $"Lunaria.{name}.dll");

    public bool AllRunning => _running.All(server => !server.HasExited);

    public void Check()
    {
        foreach (var (name, _) in All)
            if (!File.Exists(DllOf(name))) throw new UserError($"{DllOf(name)} not found. Build Lunaria with: dotnet build -c Release");
    }

    /// <summary>Builds the servers from the sources in LUNARIA_DIR. They must not be running.</summary>
    public void Build()
    {
        Directory.CreateDirectory(settings.LogsDir);
        var file = Path.Combine(settings.LogsDir, "build.log");
        using var log = TextWriter.Synchronized(new StreamWriter(file) { AutoFlush = true });
        foreach (var (name, _) in All)
        {
            Console.WriteLine($"Building {name}.");
            // Build servers would outlive the build and keep its output open, so WaitForExit would not return.
            var start = DotNet("build", Path.Combine(settings.LunariaDir, "Source", $"Lunaria.{name}"), "-c", "Release", "--disable-build-servers");
            string? problem = null;
            using var build = Process.Start(start)!;
            build.OutputDataReceived += (_, e) => {
                if (e.Data is null) return;
                log.WriteLine(e.Data);
                if (e.Data.Contains(": error ")) problem ??= e.Data.Trim();
            };
            build.ErrorDataReceived += (_, e) => { if (e.Data is not null) log.WriteLine(e.Data); };
            build.BeginOutputReadLine();
            build.BeginErrorReadLine();
            build.WaitForExit();
            if (build.ExitCode != 0) throw new UserError($"{name} could not be built. {problem} See {file}.");
        }
    }

    public void Start()
    {
        var busy = Listening().Intersect(Ports).ToArray();
        if (busy.Length > 0) throw new UserError($"Ports already in use: {string.Join(", ", busy)}. Is a server already running?");
        Directory.CreateDirectory(settings.LogsDir);
        File.Delete(_pidFile);
        foreach (var (name, port) in All) StartOne(name, port);
    }

    private ProcessStartInfo DotNet(params string[] arguments)
    {
        var start = new ProcessStartInfo(settings.DotNet, arguments) {
            WorkingDirectory = settings.LunariaDir,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        if (Path.IsPathRooted(settings.DotNet)) start.Environment["DOTNET_ROOT"] = Path.GetDirectoryName(settings.DotNet);
        return start;
    }

    private void StartOne(string name, int port)
    {
        var start = DotNet(DllOf(name));
        start.Environment["SdkServer__HotupdateManifestPath"] = settings.Manifest;
        start.Environment["LUNARIA_GameServer__ListenAddress"] = "127.0.0.1";
        start.Environment["QueryGateway__ListenAddress"] = "127.0.0.1";
        if (name == "GameServer")
        {
            start.Environment["LUNARIA_GameServer__AdminPort"] = $"{AdminPort}";
            start.Environment["LUNARIA_GameServer__AdminToken"] = AdminToken;
        }

        var server = Process.Start(start)!;
        _running.Add(server);
        File.AppendAllLines(_pidFile, [$"{server.Id} {server.StartTime.Ticks}"]);
        Log.Capture(server, Path.Combine(settings.LogsDir, $"{name}.log"));

        for (var wait = Stopwatch.StartNew(); !Listening().Contains(port); Thread.Sleep(200))
            if (server.HasExited || wait.Elapsed.TotalSeconds > 60) throw new UserError($"{name} did not start. See {settings.LogsDir}.");
        Console.WriteLine($"{name} is ready on 127.0.0.1:{port}");
    }

    public string PublicKey()
    {
        using var key = ECDsa.Create();
        key.ImportFromPem(File.ReadAllText(Path.Combine(settings.LunariaDir, "sdk-keys", "sdk-private.pem")));
        return Convert.ToBase64String(key.ExportSubjectPublicKeyInfo());
    }

    public void ShowPlayers()
    {
        using var log = new FileStream(ServerLog, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        log.Position = _logPosition;
        using var reader = new StreamReader(log);
        var text = reader.ReadToEnd();
        var end = text.LastIndexOf('\n') + 1;
        _logPosition += System.Text.Encoding.UTF8.GetByteCount(text.AsSpan(0, end));
        foreach (var line in text[..end].Split('\n'))
            foreach (var word in new[] { "player online", "player offline", "handshake failed" })
                if (line.Contains(word)) Console.WriteLine($"{DateTime.Now:HH:mm:ss} {word}");
    }

    public void StopLeftovers()
    {
        if (!File.Exists(_pidFile)) return;
        foreach (var parts in File.ReadLines(_pidFile).Select(line => line.Split(' ')))
        {
            try
            {
                using var server = Process.GetProcessById(int.Parse(parts[0]));
                if (server.StartTime.Ticks == long.Parse(parts[1])) Stop(server);
            }
            catch (ArgumentException) { }
        }
        File.Delete(_pidFile);
    }

    public void Dispose()
    {
        foreach (var server in _running)
        {
            if (!server.HasExited) Stop(server);
            server.Dispose();
        }
        if (_running.Count > 0) File.Delete(_pidFile);
        _running.Clear();
    }

    private static void Stop(Process server)
    {
        server.Kill();
        server.WaitForExit();
    }

    public static IEnumerable<int> Listening() =>
        IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpListeners().Select(endpoint => endpoint.Port);
}

public static class Log
{
    public static void Capture(Process process, string? file)
    {
        var writer = file is null ? TextWriter.Null : TextWriter.Synchronized(new StreamWriter(
            new FileStream(file, FileMode.Create, FileAccess.Write, FileShare.ReadWrite)) { AutoFlush = true });
        if (file is not null) File.SetCreationTimeUtc(file, DateTime.UtcNow); // LogTail sees by this that the log is a new one
        process.OutputDataReceived += (_, e) => { if (e.Data is not null) writer.WriteLine(e.Data); };
        process.ErrorDataReceived += (_, e) => { if (e.Data is not null) writer.WriteLine(e.Data); };
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
    }
}
