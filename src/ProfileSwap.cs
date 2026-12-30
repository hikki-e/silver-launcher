using System.ComponentModel;
using System.Runtime.InteropServices;

namespace SilverLauncher;

public sealed class ProfileSwap(string saved, string profiles)
{
    private static readonly string[] ContentFolders =
        ["Version", "BasePakState", "StartupDownloadDir", "FastCheckCache", "Paks", "PersistentDownloadDir"];

    private readonly string _main = Path.Combine(profiles, "main");
    private readonly string _server = Path.Combine(profiles, "server");

    private readonly string _marker = Path.Combine(profiles, "server-active");

    public int MoveAttempts { get; init; } = 12;

    public void EnterServer()
    {
        Directory.CreateDirectory(_main);
        Directory.CreateDirectory(_server);
        Move(saved, _main);
        File.Create(_marker).Dispose();
        foreach (var name in ContentFolders) LinkContent(Path.Combine(_main, name), Path.Combine(_server, name));
        Move(_server, saved);
    }

    public void RestoreMain()
    {
        if (File.Exists(_marker))
        {
            Move(saved, _server);
            File.Delete(_marker);
        }
        Move(_main, saved);
    }

    private void Move(string from, string to)
    {
        if (!Directory.Exists(from)) return;
        var names = ContentFolders.Concat(["LocalCache", Path.Combine("HeSDKGlobal", "Data")])
            .Concat(Directory.GetDirectories(from, "webcache_*").Select(folder => Path.GetFileName(folder)!));
        foreach (var name in names)
        {
            var source = Path.Combine(from, name);
            var target = Path.Combine(to, name);
            if (!Directory.Exists(source)) continue;
            if (Directory.Exists(target)) throw new UserError($"{target} already exists, so {source} was not moved.");
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);

            for (var attempt = 1; ; attempt++)
            {
                try
                {
                    Directory.Move(source, target);
                    break;
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException && attempt < MoveAttempts)
                {
                    if (attempt == 1) Console.WriteLine($"Waiting for {source}, another program is using it...");
                    Thread.Sleep(3000);
                }
            }
        }
    }

    private static void LinkContent(string from, string to)
    {
        if (Directory.Exists(to)) Directory.Delete(to, recursive: true);
        if (!Directory.Exists(from)) return;
        Directory.CreateDirectory(to);
        foreach (var folder in Directory.EnumerateDirectories(from, "*", SearchOption.AllDirectories))
            Directory.CreateDirectory(Path.Combine(to, Path.GetRelativePath(from, folder)));
        foreach (var file in Directory.EnumerateFiles(from, "*", SearchOption.AllDirectories))
        {
            var target = Path.Combine(to, Path.GetRelativePath(from, file));
            if (Path.GetExtension(file).ToLowerInvariant() is not (".pak" or ".ucas" or ".utoc")) File.Copy(file, target);
            else if (!CreateHardLink(target, file, 0)) throw new Win32Exception();
        }
    }

    [DllImport("kernel32.dll", EntryPoint = "CreateHardLinkW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CreateHardLink(string link, string existing, nint security);
}
