using System.Diagnostics;
using System.Text;

namespace SilverLauncher;

public sealed class ConfigPak(Settings settings, string server)
{
    private readonly string _target = Path.Combine(settings.ProjectDir, "Content", "Paks", "pakchunk0-Project-WindowsClient_P.pak");

    public void Install(string contentVersion)
    {
        Remove();
        if (File.Exists(_target)) throw new UserError($"{_target} already exists. It was not made by this program.");

        var work = Directory.CreateTempSubdirectory("silver-launcher-");
        try
        {
            var templates = Path.Combine(AppContext.BaseDirectory, "pak");
            var files = Path.Combine(work.FullName, "files");
            foreach (var template in Directory.EnumerateFiles(templates, "*", SearchOption.AllDirectories))
            {
                var file = Path.Combine(files, settings.ProjectName, Path.GetRelativePath(templates, template));
                Directory.CreateDirectory(Path.GetDirectoryName(file)!);
                File.WriteAllText(file, File.ReadAllText(template).Replace("{{NAME}}", settings.ProjectName.ToLowerInvariant()).Replace("{{SERVER}}", server).Replace("{{CONTENT_VERSION}}", contentVersion));
            }

            var pak = Path.Combine(work.FullName, "out.pak");
            using var repak = Process.Start(new ProcessStartInfo(settings.Repak, ["pack", "-q", "--version", "V11", files, pak]) { UseShellExecute = false })!;
            repak.WaitForExit();
            if (repak.ExitCode != 0 || !File.Exists(pak)) throw new UserError("repak could not build the config pak.");
            File.Copy(pak, _target);
        }
        finally { work.Delete(recursive: true); }
    }

    public void Remove()
    {
        if (File.Exists(_target) && new FileInfo(_target).Length < 1 << 20 &&
            File.ReadAllBytes(_target).AsSpan().IndexOf(Encoding.ASCII.GetBytes(server)) >= 0)
            File.Delete(_target);
    }
}
