using System.Diagnostics;
using SilverLauncher;

const string Usage = """
    silver-launcher start [--log]        Start the local server and the client. Your own files come back when you close the client.
    silver-launcher check                Check the settings and the client version. Changes nothing.
    silver-launcher restore              Put your own files back after a crash.
    silver-launcher manifest [log]       List the installed content. Needed once, and after each client update.
    """;

try
{
    switch (args)
    {
        case ["start"]: Start(withLog: false); break;
        case ["start", "--log"]: Start(withLog: true); break;
        case ["check"]: Check(Settings.Find()); break;
        case ["restore"]: Restore(); break;
        case ["manifest", .. var logs]: ContentManifest.Write(Settings.Find(), LunariaServers.Url, logs); break;
        default: Console.WriteLine(Usage); return args.Length == 0 ? 0 : 2;
    }
    return 0;
}
catch (UserError error)
{
    Console.Error.WriteLine($"Error: {error.Message}");
    return 1;
}
catch (Exception error)
{
    Console.Error.WriteLine(error);
    return 1;
}

static bool ClientRunning(Settings settings) => Process.GetProcesses().Any(process => process.ProcessName.StartsWith(settings.ProjectName, StringComparison.OrdinalIgnoreCase));

static ClientInfo Check(Settings settings)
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

static FileStream Lock(Settings settings)
{
    Directory.CreateDirectory(settings.ProfilesDir);
    try { return File.Open(Path.Combine(settings.ProfilesDir, "in-use.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
    catch (IOException) { throw new UserError("Another copy is already running."); }
}

static void Restore()
{
    var settings = Settings.Find();
    using var _ = Lock(settings);
    CleanUp(settings);
    Console.WriteLine("Your own files are in place.");
}

static void CleanUp(Settings settings)
{
    if (ClientRunning(settings)) throw new UserError("The client or its launcher is running. Close it first.");
    new LunariaServers(settings).StopLeftovers();
    new ProfileSwap(settings.SavedDir, settings.ProfilesDir).RestoreMain();
    new ConfigPak(settings, LunariaServers.Url).Remove();
}

static void Start(bool withLog)
{
    var settings = Settings.Find();
    using var _ = Lock(settings);
    CleanUp(settings);
    var info = Check(settings);
    var version = settings.ContentVersion;
    var swap = new ProfileSwap(settings.SavedDir, settings.ProfilesDir);
    var pak = new ConfigPak(settings, LunariaServers.Url);

    var stop = false;
    Console.CancelKeyPress += (_, e) => {
        e.Cancel = true;
        stop = true;
    };

    using var servers = new LunariaServers(settings);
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
        Console.WriteLine("Your own files are parked. Starting the client.");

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
            Console.WriteLine("Connected to the local server. Close the client to stop.");

            while (!client.HasExited && !stop)
            {
                servers.ShowPlayers();
                if (!servers.AllRunning) throw new UserError($"A server stopped by itself. See {settings.LogsDir}.");
                Thread.Sleep(500);
            }
        }
    }
    finally
    {
        if (ClientRunning(settings)) Console.WriteLine("Close the client and its launcher, so your progress is saved and your own files can come back...");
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
            Console.Error.WriteLine($"Your own files were NOT fully restored: {error.Message}");
            Console.Error.WriteLine($"Nothing was deleted, they are in {settings.ProfilesDir}\\main. Run: silver-launcher restore");
        }
    }
}

static Process Launch(Settings settings, string exe, string keyArgument, bool withLog)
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

static void Patch(Process client, Patch[] patches)
{
    Thread.Sleep(1500);
    if (client.HasExited) throw new UserError($"The client closed right away (exit code {client.ExitCode}).");
    ClientPatcher.Apply(client, patches);
    Thread.Sleep(2000);
    if (client.HasExited) throw new UserError($"The client closed right after it was patched (exit code {client.ExitCode}).");
    if (!ClientPatcher.IsApplied(client, patches)) throw new UserError("The client undid the changes, so it was closed.");
}
