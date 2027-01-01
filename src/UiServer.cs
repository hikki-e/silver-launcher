using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace SilverLauncher;

public sealed class RequestError(int status, string message) : Exception(message)
{
    public int Status => status;
}

/// <summary>The control page and its API. Only for the browser on this PC.</summary>
public sealed class UiServer(Settings settings, int port = 10030, string? files = null) : IDisposable
{
    private const int MaxBody = 1 << 20;

    private static readonly Dictionary<string, string> ContentTypes = new(StringComparer.OrdinalIgnoreCase) {
        [".html"] = "text/html; charset=utf-8", [".js"] = "text/javascript; charset=utf-8", [".css"] = "text/css; charset=utf-8",
        [".svg"] = "image/svg+xml", [".png"] = "image/png", [".ico"] = "image/x-icon", [".woff2"] = "font/woff2", [".txt"] = "text/plain; charset=utf-8"
    };

    private readonly string _files = files ?? Path.Combine(AppContext.BaseDirectory, "ui");
    private readonly HttpListener _listener = new();
    private readonly HttpClient _admin = new(new SocketsHttpHandler { UseProxy = false }) {
        BaseAddress = new Uri($"http://127.0.0.1:{LunariaServers.AdminPort}/"), Timeout = TimeSpan.FromMinutes(2)
    };
    private readonly Session _session = new(settings);
    private readonly Catalog _catalog = new(settings);
    private readonly Backups _backups = new(Path.Combine(settings.LunariaDir, "game_server.db"), Path.Combine(settings.Root, "data", "backups"));
    private readonly Dictionary<string, LogTail> _logs = LunariaServers.All.Select(server => server.Name).Append("client")
        .ToDictionary(name => name, name => new LogTail(Path.Combine(settings.LogsDir, $"{name}.log")));
    private readonly ManualResetEventSlim _quit = new();

    public string Url => $"http://127.0.0.1:{port}/";

    public void Run()
    {
        try { Start(); }
        catch (UserError) when (AlreadyOpen())
        {
            Console.WriteLine($"The control page is already running: {Url}");
            OpenBrowser();
            return;
        }
        Console.CancelKeyPress += (_, e) => {
            e.Cancel = true;
            _quit.Set();
        };
        // Windows ends this process seconds after its window is closed. The client may need longer, so another process waits for it.
        using var closed = PosixSignalRegistration.Create(PosixSignal.SIGHUP, _ => {
            if (_session.Phase != "stopped")
                Process.Start(new ProcessStartInfo(Environment.ProcessPath!, ["restore", "--wait"]) { UseShellExecute = false, CreateNoWindow = true })?.Dispose();
        });
        Console.WriteLine($"The control page is {Url} - keep this window open, Ctrl+C ends it.");
        OpenBrowser();

        _quit.Wait();
        if (_session.Phase != "stopped") _session.Stop(closeClient: true);
        _session.Wait();
        Dispose();
    }

    private void OpenBrowser() => Process.Start(new ProcessStartInfo(Url) { UseShellExecute = true })?.Dispose();

    /// <summary>True if the port belongs to another copy of this program.</summary>
    public bool AlreadyOpen()
    {
        try
        {
            using var quick = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            using var answer = _admin.Send(new HttpRequestMessage(HttpMethod.Get, $"{Url}api/state"), quick.Token);
            using var content = answer.Content.ReadAsStream(quick.Token);
            return answer.IsSuccessStatusCode && JsonNode.Parse(content)?["phase"] is not null;
        }
        catch (Exception error) when (error is HttpRequestException or OperationCanceledException or JsonException or IOException) { return false; }
    }

    public void Start()
    {
        _listener.Prefixes.Add(Url);
        _listener.Prefixes.Add($"http://localhost:{port}/");
        try { _listener.Start(); }
        catch (HttpListenerException error) { throw new UserError($"Port {port} can not be used ({error.Message}). Another program may be using it."); }
        new Thread(Accept) { IsBackground = true }.Start();
    }

    public void Dispose()
    {
        _listener.Close();
        _admin.Dispose();
    }

    private void Accept()
    {
        try
        {
            while (true)
            {
                var context = _listener.GetContext();
                Task.Run(() => Answer(context));
            }
        }
        catch (Exception error) when (error is HttpListenerException or ObjectDisposedException or InvalidOperationException) { }
    }

    private void Answer(HttpListenerContext context)
    {
        var (request, response) = (context.Request, context.Response);
        try
        {
            response.Headers["Cache-Control"] = "no-store";
            response.Headers["X-Content-Type-Options"] = "nosniff";
            response.Headers["Content-Security-Policy"] = "frame-ancestors 'none'";
            int status;
            byte[] body;
            try
            {
                if (!IPAddress.IsLoopback(request.RemoteEndPoint.Address)) throw new RequestError(403, "Only this PC may use the control page.");
                if (Refusal(port, request.HttpMethod, request.Headers["Host"], request.Headers["Origin"], request.ContentType) is { } reason)
                    throw new RequestError(403, reason);
                var path = Uri.UnescapeDataString(request.Url!.AbsolutePath);
                if (path.StartsWith("/api/"))
                {
                    response.ContentType = "application/json; charset=utf-8";
                    (status, body) = Api(request, path["/api/".Length..]);
                }
                else
                {
                    if (request.HttpMethod is not ("GET" or "HEAD")) throw new RequestError(405, "Only GET is possible here.");
                    var file = StaticFile(_files, path) ?? throw new RequestError(404, "There is no such page.");
                    response.ContentType = ContentTypes[Path.GetExtension(file)];
                    (status, body) = (200, File.ReadAllBytes(file));
                }
            }
            catch (Exception error)
            {
                status = error switch { RequestError known => known.Status, UserError => 409, _ => 500 };
                if (status == 500) Console.Error.WriteLine(error);
                response.ContentType = "application/json; charset=utf-8";
                body = Json(new { error = error.Message });
            }
            response.StatusCode = status;
            response.ContentLength64 = body.Length;
            if (request.HttpMethod != "HEAD") response.OutputStream.Write(body);
            response.Close();
        }
        catch (Exception error) when (error is HttpListenerException or ObjectDisposedException or InvalidOperationException) { response.Abort(); } // the browser went away
    }

    /// <summary>Why a request may come from another website, or null. Such a site can send requests here, also under a name of its own that points to this PC.</summary>
    public static string? Refusal(int port, string method, string? host, string? origin, string? contentType)
    {
        if (host != $"127.0.0.1:{port}" && host != $"localhost:{port}") return "Unknown host name.";
        if (method is "GET" or "HEAD") return null;
        if (origin != $"http://{host}") return "The request does not come from the control page.";
        return string.Equals(contentType?.Split(';')[0].Trim(), "application/json", StringComparison.OrdinalIgnoreCase) ? null : "The content type must be application/json.";
    }

    /// <summary>The file for a path of the page, or null if it does not exist or is not one of the page's files.</summary>
    public static string? StaticFile(string root, string path)
    {
        if (path.Contains('\0')) return null;
        root = Path.GetFullPath(root) + Path.DirectorySeparatorChar;
        var file = Path.GetFullPath(Path.Combine(root, path == "/" ? "index.html" : path.TrimStart('/')));
        return file.StartsWith(root, StringComparison.OrdinalIgnoreCase) && ContentTypes.ContainsKey(Path.GetExtension(file)) && File.Exists(file) ? file : null;
    }

    private (int Status, byte[] Body) Api(HttpListenerRequest request, string path)
    {
        switch (request.HttpMethod, path)
        {
            case ("GET", "state"): return Ok(State());
            case ("GET", "catalog"): return Ok(_catalog.Get());
            case ("GET", "logs"): return Ok(Logs(request.QueryString["source"], request.QueryString["after"]));
            case ("GET", "backups"): return Ok(new { backups = _backups.List() });
            case ("GET", "chests" or "collectables" or "missions"): return Forward(HttpMethod.Get, path, null);
            case ("POST", "items" or "chests/collect" or "chests/reset" or "collectables/collect" or "travel"): return Forward(HttpMethod.Post, path, Body(request));
            case ("POST", "start"):
                if (_quit.IsSet) throw new RequestError(409, "The control page is closing.");
                _session.StartInBackground(withLog: Body(request)["log"] is JsonValue log && log.TryGetValue<bool>(out var on) && on);
                return (202, Json(new { }));
            case ("POST", "stop"):
                if (_session.Phase == "stopped") throw new RequestError(409, "The game is not running.");
                _session.Stop(closeClient: true);
                return (202, Json(new { }));
            case ("POST", "rebuild"):
                WhileStopped(() => {
                    Session.CleanUp(settings); // servers left over from a crash keep their files locked
                    new LunariaServers(settings).Build();
                });
                return Ok(new { });
            case ("POST", "backups"): return Ok(CreateBackup());
            case ("POST", "backups/restore"):
                var name = Body(request)["name"] is JsonValue value && value.TryGetValue<string>(out var text) ? text : throw new RequestError(400, "The name of the backup is missing.");
                WhileStopped(() => _backups.Restore(name));
                return Ok(new { });
            default: throw new RequestError(404, "There is no such request.");
        }
    }

    private object State()
    {
        var error = _session.Error;
        string? version = null;
        var client = false;
        try
        {
            client = Session.ClientRunning(settings);
            version = settings.ContentVersion;
        }
        catch (Exception problem) when (problem is UserError or IOException or UnauthorizedAccessException)
        {
            // While files are moved the version is missing for a moment, that is no error.
            if (_session.Phase == "stopped") error ??= problem.Message;
        }
        var listening = LunariaServers.Listening().ToHashSet();
        return new {
            phase = _session.Phase,
            message = _session.Message,
            error,
            servers = LunariaServers.All.Reverse().Select(server => new { name = server.Name, port = server.Port, running = listening.Contains(server.Port) }),
            client,
            player = Player(),
            contentVersion = version
        };
    }

    private JsonNode? Player()
    {
        if (_session.AdminToken is null) return null;
        try
        {
            using var quick = new CancellationTokenSource(TimeSpan.FromSeconds(2));
            var (status, body) = Forward(HttpMethod.Get, "status", null, quick.Token);
            return status == 200 ? JsonNode.Parse(body)?["player"] : null;
        }
        catch (Exception error) when (error is RequestError or JsonException) { return null; }
    }

    private object Logs(string? source, string? after)
    {
        if (source is null || !_logs.TryGetValue(source, out var log)) throw new RequestError(400, $"The source must be one of: {string.Join(", ", _logs.Keys)}.");
        var (lines, next) = log.Read(int.TryParse(after, out var number) ? number : 0);
        return new { lines, next };
    }

    private Backup CreateBackup()
    {
        if (_session.Phase == "stopped") return WhileStopped(() => _backups.Create());
        if (_session.Phase != "running") throw new RequestError(409, "Wait until the server is fully started or stopped.");
        return _backups.Create(file => {
            var (status, body) = Forward(HttpMethod.Post, "backup", new JsonObject { ["path"] = file });
            if (status != 200) throw new RequestError(status, (string?)JsonNode.Parse(body)?["error"] ?? "The server could not write the backup.");
        });
    }

    private T WhileStopped<T>(Func<T> action)
    {
        if (_session.Phase != "stopped") throw new RequestError(409, "Stop the game first.");
        using var _ = Session.Lock(settings); // also keeps `silver-launcher start` in another window out
        return action();
    }

    private void WhileStopped(Action action) => WhileStopped(() => {
        action();
        return true;
    });

    private (int Status, byte[] Body) Forward(HttpMethod method, string path, JsonObject? body, CancellationToken cancel = default)
    {
        using var message = new HttpRequestMessage(method, path);
        message.Headers.Add("X-Admin-Token", _session.AdminToken ?? throw new RequestError(409, "The game is not running."));
        if (body is not null) message.Content = JsonContent.Create(body);
        try
        {
            using var answer = _admin.Send(message, cancel);
            using var content = new MemoryStream();
            answer.Content.CopyTo(content, null, cancel);
            if (answer.StatusCode == HttpStatusCode.Unauthorized || answer.Content.Headers.ContentType?.MediaType != "application/json")
                throw new RequestError(502, $"The game server could not do this (code {(int)answer.StatusCode}). See its log.");
            return ((int)answer.StatusCode, content.ToArray());
        }
        catch (Exception error) when (error is HttpRequestException or OperationCanceledException or IOException)
        {
            throw new RequestError(502, "The game server does not answer. If this stays, update and rebuild Lunaria.");
        }
    }

    private static JsonObject Body(HttpListenerRequest request)
    {
        using var body = new MemoryStream();
        var buffer = new byte[16384];
        for (int read; (read = request.InputStream.Read(buffer)) > 0;)
        {
            if (body.Length + read > MaxBody) throw new RequestError(413, "The request is too large.");
            body.Write(buffer, 0, read);
        }
        try { return JsonNode.Parse(body.ToArray()) as JsonObject ?? throw new RequestError(400, "The request must be a JSON object."); }
        catch (JsonException) { throw new RequestError(400, "The request is not valid JSON."); }
    }

    private static (int Status, byte[] Body) Ok(object value) => (200, Json(value));

    private static byte[] Json(object value) => JsonSerializer.SerializeToUtf8Bytes(value, JsonSerializerOptions.Web);
}
