using System.Runtime.InteropServices;
using SilverLauncher;

const string Usage = """
    silver-launcher                      Open the control page in the browser: start, stop, items, chests, logs and backups.
    silver-launcher help                 Show this list.
    silver-launcher start [--log]        Start the local server and the client. Your own files come back when you close the client.
    silver-launcher check                Check the settings and the client version. Changes nothing.
    silver-launcher restore [--wait]     Put your own files back after a crash. --wait: as soon as the client is closed.
    silver-launcher manifest [log]       List the installed content. Needed once, and after each client update.
    """;

try
{
    switch (args)
    {
        case [] or ["ui"]: new UiServer(Settings.Find()).Run(); break;
        case ["start"]: Start(withLog: false); break;
        case ["start", "--log"]: Start(withLog: true); break;
        case ["check"]: Session.Check(Settings.Find()); break;
        case ["restore"]: Restore(); break;
        case ["restore", "--wait"]: RestoreAfterClient(); break;
        case ["manifest", .. var logs]: ContentManifest.Write(Settings.Find(), LunariaServers.Url, logs); break;
        case ["help"]: Console.WriteLine(Usage); break;
        default: Console.WriteLine(Usage); return 2;
    }
    return 0;
}
catch (UserError error)
{
    Console.Error.WriteLine($"Error: {error.Message}");
    KeepWindow();
    return 1;
}
catch (Exception error)
{
    Console.Error.WriteLine(error);
    KeepWindow();
    return 1;
}

// A double-click opens a console window of its own. It would close before anyone can read the error.
static void KeepWindow()
{
    if (Console.IsInputRedirected || GetConsoleProcessList(new uint[1], 1) != 1) return;
    Console.WriteLine("Press any key to close this window.");
    Console.ReadKey(intercept: true);
}

[DllImport("kernel32.dll")]
static extern uint GetConsoleProcessList(uint[] processes, uint size);

static void Start(bool withLog)
{
    var session = new Session(Settings.Find());
    Console.CancelKeyPress += (_, e) => {
        e.Cancel = session.NeedsCleanUp;
        session.Stop(closeClient: false);
    };
    session.Run(withLog);
}

static void Restore()
{
    var settings = Settings.Find();
    using var _ = Session.Lock(settings);
    Session.CleanUp(settings);
    Console.WriteLine("Your own files are in place.");
}

static void RestoreAfterClient()
{
    var settings = Settings.Find();
    for (var attempt = 1; ; attempt++)
    {
        while (Session.ClientRunning(settings)) Thread.Sleep(500);
        Thread.Sleep(2000);
        try
        {
            Restore();
            return;
        }
        catch (UserError) when (attempt < 10) { }
    }
}
