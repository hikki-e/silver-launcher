using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace SilverLauncher;

public sealed class Settings
{
    private readonly Dictionary<string, string> _values = new(StringComparer.OrdinalIgnoreCase);

    private string? _clientExe;

    public string Root { get; }

    public Settings(string envFile)
    {
        Root = Path.GetDirectoryName(Path.GetFullPath(envFile))!;
        foreach (var line in File.ReadLines(envFile).Select(line => line.Trim()))
        {
            if (line.Length == 0 || line[0] == '#') continue;
            var split = line.IndexOf('=');
            if (split < 1) throw new UserError($"{envFile}: expected NAME=value, got: {line}");
            _values[line[..split].Trim()] = line[(split + 1)..].Trim().Trim('"');
        }
    }

    public static Settings Find()
    {
        for (var folder = new DirectoryInfo(AppContext.BaseDirectory); folder is not null; folder = folder.Parent)
        {
            var file = Path.Combine(folder.FullName, ".env");
            if (File.Exists(file)) return new Settings(file);
        }
        throw new UserError("No .env found. Copy .env.example to .env next to the program and fill it in.");
    }

    public string ClientDir => PathOf("CLIENT_DIR");
    public string ClientExe => _clientExe ??= FindClient();
    public string BinariesDir => Path.GetDirectoryName(ClientExe)!;
    public string ProjectDir => Path.GetFullPath(Path.Combine(BinariesDir, "..", ".."));
    public string ProjectName => Path.GetFileName(ProjectDir);
    public string SavedDir => Path.Combine(ProjectDir, "Saved");
    public string ContentPaksDir => Path.Combine(SavedDir, "PersistentDownloadDir", "Paks");
    public string ProfilesDir => PathOf("PROFILES_DIR");
    public string LunariaDir => PathOf("LUNARIA_DIR");
    public string Manifest => PathOf("MANIFEST");
    public string PakKeys => PathOf("PAK_KEYS");
    public string DotNet => ProgramOf("DOTNET");
    public string Repak => ProgramOf("REPAK");
    public string LogsDir => Path.Combine(Root, "logs");

    public string DeviceUdid => _values.GetValueOrDefault("DEVICE_UDID") is { Length: > 0 } udid
        ? udid
        : Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(Environment.MachineName)))[..36];

    public string ContentVersion
    {
        get
        {
            const string prefix = "BaseVersion:";
            var file = Path.Combine(SavedDir, "BasePakState", "basepaks.txt");
            var line = File.Exists(file) ? File.ReadLines(file).FirstOrDefault(line => line.StartsWith(prefix)) : null;
            return line?[prefix.Length..].Trim() ?? throw new UserError($"No installed content version in {file}. Let the official launcher finish its update first.");
        }
    }

    private string FindClient()
    {
        var search = new EnumerationOptions { RecurseSubdirectories = true, MaxRecursionDepth = 4 };
        var found = Directory.Exists(ClientDir) ? Directory.GetFiles(ClientDir, "*Client-Win64-Shipping.exe", search) : [];
        return found.Length == 1 ? found[0] : throw new UserError($"Expected one *Client-Win64-Shipping.exe in {ClientDir}, found {found.Length}. Check CLIENT_DIR.");
    }

    private string Value(string name) => _values.GetValueOrDefault(name) is { Length: > 0 } value
        ? value
        : throw new UserError($"{name} is not set in {Path.Combine(Root, ".env")}.");

    private string PathOf(string name) => Path.GetFullPath(Value(name), Root);

    private string ProgramOf(string name) => File.Exists(PathOf(name)) ? PathOf(name) : Value(name);
}

public sealed record ClientInfo(LaunchInfo Launch, PublicKey[] PublicKeys, Dictionary<string, string> Urls)
{
    public static ClientInfo Load() => JsonSerializer.Deserialize<ClientInfo>(
        File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "client.json")), JsonSerializerOptions.Web)!;
}

public sealed record LaunchInfo(string KeySha256, string IvSha256, string Env);
public sealed record PublicKey(string Value, bool Utf16 = false);

public sealed class UserError(string message) : Exception(message);
