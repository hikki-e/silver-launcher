using System.IO.MemoryMappedFiles;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace SilverLauncher;

public static class LaunchData
{
    private const int SectionSize = 4096;

    public static (MemoryMappedFile Section, string KeyArgument) Create(LaunchKeys keys, Settings settings)
    {
        var id = Guid.NewGuid().ToString("N");
        var name = $"{settings.ProjectName}_{id}";
        var json = JsonSerializer.Serialize(new Dictionary<string, object> {
            ["DeviceUDID"] = settings.DeviceUdid,
            ["InstallDir"] = Path.Combine(settings.ProjectDir, "SDKGamedata", "Paks"),
            ["IpcPipeName"] = $@"\\.\pipe\SPLauncher_{id}",
            ["SubPlatform"] = "",
            ["Ticket"] = $"||02:00:4C:4F:4F:50|{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff}|{Convert.ToBase64String(Encoding.ASCII.GetBytes(keys.Key))}",
            ["Timestamp"] = DateTimeOffset.UtcNow.ToUnixTimeSeconds(),
            ["TrackId"] = "",
            ["account"] = "",
            ["env"] = keys.Env
        });

        var payload = Encoding.ASCII.GetBytes(Encrypt(json, keys));
        if (payload.Length >= SectionSize) throw new UserError("CLIENT_DIR is too long for the launch data.");
        var section = MemoryMappedFile.CreateNew(name, SectionSize);
        using var view = section.CreateViewAccessor();
        view.WriteArray(0, payload, 0, payload.Length);
        return (section, Encrypt(name, keys));
    }

    public static string Encrypt(string text, LaunchKeys keys)
    {
        using var aes = Aes.Create();
        aes.Key = Encoding.ASCII.GetBytes(keys.Key);
        return Convert.ToBase64String(aes.EncryptCbc(Encoding.UTF8.GetBytes(text), Encoding.ASCII.GetBytes(keys.Iv)));
    }
}
