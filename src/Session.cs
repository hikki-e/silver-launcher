using System.Diagnostics;

namespace SilverLauncher;

/// <summary>One run of the local server and the client, from parking the user's own files to putting them back.</summary>
public sealed class Session(Settings settings)
{
    private readonly Lock _gate = new();
    private volatile bool _stop, _closeClient;
    private volatile string _phase = "stopped", _message = "Stopped.";
    private volatile string? _error;
    private volatile LunariaServers? _servers;
    private Thread? _thread;

    public string Phase => _phase;
    public string Message => _message;
    public string? Error => _error;
    /// <summary>True once servers or files were touched, so the process must not end before Run does.</summary>
    public bool NeedsCleanUp => _servers is not null;
    public string? AdminToken => _phase == "running" ? _servers?.AdminToken : null;

    /// <summary>Runs without blocking. The result is in Phase, Message and Error.</summary>
    public void StartInBackground(bool withLog)
    {
        lock (_gate)
        {
            if (_phase != "stopped") throw new UserError("The game is already started.");
            _phase = "starting";
            _stop = _closeClient = false;
            _thread = new Thread(() => {
                try { Run(withLog); }
                catch (Exception error)
                {
                    Console.Error.WriteLine(error is UserError ? $"Error: {error.Message}" : error);
                }
            });
            _thread.Start();
        }
    }

    public void Stop(bool closeClient)
    {
        _closeClient |= closeClient;
        _stop = true;
        if (closeClient && _phase is "starting" or "running") _message = "Stopping.";
    }

    public void Wait()
    {
        lock (_gate) _thread?.Join();
    }

    public void Run(bool withLog)
    {
        _phase = "starting";
        _message = "Starting the local server.";
        _error = null;
        try
        {
            using var _ = Lock(settings);
            CleanUp(settings);
            Start(withLog, Check(settings));
        }
        catch (Exception error)
        {
            _error ??= error.Message;
            throw;
        }
        finally
        {
            _servers = null;
            _message = "Stopped.";
            _phase = "stopped";
        }
    }

    private void Start(bool withLog, ClientInfo info)
    {
        var version = settings.ContentVersion;
        var swap = new ProfileSwap(settings.SavedDir, settings.ProfilesDir);
        var pak = new ConfigPak(settings, LunariaServers.Url);
        using var servers = _servers = new LunariaServers(settings);
        try
        {
            servers.Start();
            var exe = settings.ClientExe;
            var bytes = File.ReadAllBytes(exe);
            var patches = ClientPatcher.Find(bytes, info, LunariaServers.Url, servers.PublicKey());
            var keys = LaunchKeys.Find(bytes, info.Launch);
            if (ClientRunning(settings)) throw new UserError("The client was opened during startup. Close it and try again.");

            swap.EnterServer();
            pak.Install(version);
            Say("Your own files are parked. Starting the client.");

            if (_closeClient) return;
            var (section, keyArgument) = LaunchData.Create(keys, settings);
            using (section)
            using (var client = Launch(settings, exe, keyArgument, withLog))
            {
                try { Patch(client, patches); }
                catch
                {
                    if (!client.HasExited) client.Kill();
                    throw;
                }
                _phase = "running";
                Say("Connected to the local server. Close the client to stop.");

                while (!client.HasExited && !_stop)
                {
                    servers.ShowPlayers();
                    if (!servers.AllRunning) throw new UserError($"A server stopped by itself. See {settings.LogsDir}.");
                    Thread.Sleep(500);
                }
                if (_closeClient)
                {
                    _phase = "stopping";
                    AskToClose(client);
                }
            }
        }
        catch (Exception error)
        {
            _error = error.Message;
            throw;
        }
        finally
        {
            _phase = "stopping";
            if (ClientRunning(settings)) Say("Close the client and its launcher, so your progress is saved and your own files can come back...");
            while (ClientRunning(settings)) Thread.Sleep(500);
            Thread.Sleep(2000);
            servers.Dispose();
            try
            {
                pak.Remove();
                swap.RestoreMain();
                Console.WriteLine("Stopped. Your own files are in place.");
            }
            catch (Exception error)
            {
                _error = $"Your own files were NOT fully restored: {error.Message} Nothing was deleted, they are in {settings.ProfilesDir}\\main. Run: silver-launcher restore";
                Console.Error.WriteLine($"Your own files were NOT fully restored: {error.Message}");
                Console.Error.WriteLine($"Nothing was deleted, they are in {settings.ProfilesDir}\\main. Run: silver-launcher restore");
            }
        }
    }

    private void Say(string message)
    {
        _message = message;
        Console.WriteLine(message);
    }

    // The window can be missing during startup, so this asks until one takes the message. The client is never killed here.
    private void AskToClose(Process client)
    {
        Say("Close the game to finish stopping.");
        for (var asked = false; !client.HasExited; Thread.Sleep(500))
        {
            client.Refresh();
            asked = asked || client.CloseMainWindow();
        }
    }

    public static bool ClientRunning(Settings settings) => Process.GetProcesses().Any(process => process.ProcessName.StartsWith(settings.ProjectName, StringComparison.OrdinalIgnoreCase));

    public static ClientInfo Check(Settings settings)
    {
        var info = ClientInfo.Load();
        var exe = settings.ClientExe;
        if (!string.Equals(Path.GetPathRoot(settings.ProfilesDir), Path.GetPathRoot(settings.SavedDir), StringComparison.OrdinalIgnoreCase))
            throw new UserError("PROFILES_DIR must be on the same drive as the client.");
        new LunariaServers(settings).Check();

        var bytes = File.ReadAllBytes(exe);
        var patches = ClientPatcher.Find(bytes, info, LunariaServers.Url, publicKey: "");
        LaunchKeys.Find(bytes, info.Launch);
        var installed = settings.ContentVersion;
        var listed = ContentManifest.VersionOf(settings.Manifest);
        if (listed != installed) throw new UserError($"The manifest is for version {listed ?? "none"}, the client has {installed}. Run: silver-launcher manifest");
        Console.WriteLine($"Client content {installed}, all {patches.Length} strings and the launch key found.");
        return info;
    }

    public static FileStream Lock(Settings settings)
    {
        Directory.CreateDirectory(settings.ProfilesDir);
        try { return File.Open(Path.Combine(settings.ProfilesDir, "in-use.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
        catch (IOException) { throw new UserError("Another copy is already running."); }
    }

    public static void CleanUp(Settings settings)
    {
        if (ClientRunning(settings)) throw new UserError("The client or its launcher is running. Close it first.");
        new LunariaServers(settings).StopLeftovers();
        new ProfileSwap(settings.SavedDir, settings.ProfilesDir).RestoreMain();
        new ConfigPak(settings, LunariaServers.Url).Remove();
    }

    private static Process Launch(Settings settings, string exe, string keyArgument, bool withLog)
    {
        var start = new ProcessStartInfo(exe) {
            Arguments = $"{settings.ProjectName} -Key={keyArgument} -ClickId=",
            WorkingDirectory = settings.BinariesDir,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        if (withLog) start.Arguments += " -stdout -AllowStdOutLogVerbosity -FullStdOutLogOutput -LogCmds=\"global Verbose\"";

        var launcher = Directory.GetFiles(settings.ClientDir, $"{settings.ProjectName}Monitor*.exe", new EnumerationOptions { RecurseSubdirectories = true, MaxRecursionDepth = 1 });
        if (launcher.Length > 0) start.Environment["HESDK_LAUNCHER_DIR"] = Path.GetDirectoryName(launcher.Max());

        var client = Process.Start(start)!;
        Log.Capture(client, withLog ? Path.Combine(settings.LogsDir, "client.log") : null);
        return client;
    }

    private static void Patch(Process client, Patch[] patches)
    {
        Thread.Sleep(1500);
        if (client.HasExited) throw new UserError($"The client closed right away (exit code {client.ExitCode}).");
        ClientPatcher.Apply(client, patches);
        Thread.Sleep(2000);
        if (client.HasExited) throw new UserError($"The client closed right after it was patched (exit code {client.ExitCode}).");
        if (!ClientPatcher.IsApplied(client, patches)) throw new UserError("The client undid the changes, so it was closed.");
    }
}
