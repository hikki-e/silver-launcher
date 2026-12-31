using System.IO.Hashing;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace SilverLauncher;

public static partial class ContentManifest
{
    private const int MissingKey = -1;

    private sealed record Entry(long Size, long Modified, string Md5, string Hash);

    public static void Write(Settings settings, string server, IEnumerable<string> clientLogs)
    {
        var cacheFile = Path.ChangeExtension(settings.Manifest, ".hashes.json");
        var cache = File.Exists(cacheFile) ? JsonSerializer.Deserialize<Dictionary<string, Entry>>(File.ReadAllText(cacheFile))! : [];
        var keyIds = KeyIds(settings);
        var version = settings.ContentVersion;
        var files = new JsonArray();
        var archives = new JsonArray();
        long total = 0;
        var missing = 0;

        foreach (var folder in Folders(settings.ContentPaksDir))
        {
            var paks = folder.GetFiles().OrderBy(file => file.Name, StringComparer.Ordinal).ToArray();
            if (paks.Length == 0) continue;
            var ids = paks.Where(file => file.Extension == ".pak")
                .ToDictionary(file => Path.GetFileNameWithoutExtension(file.Name), file => KeyId(file, keyIds));
            missing += ids.Values.Count(id => id == MissingKey);
            var summary = new StringBuilder();

            foreach (var file in paks)
            {
                var name = $"{folder.Name}/{file.Name}";
                var modified = new DateTimeOffset(file.LastWriteTimeUtc).ToUnixTimeSeconds();
                if (!cache.TryGetValue(name, out var entry) || entry.Size != file.Length || entry.Modified != modified)
                {
                    Console.WriteLine($"Hashing {name}");
                    cache[name] = entry = HashFile(file, modified);
                }
                files.Add(new JsonObject {
                    ["filename"] = file.Name,
                    ["tag"] = file.Name.Contains("-base-", StringComparison.OrdinalIgnoreCase) ? "BaseResource" : "",
                    ["path"] = "",
                    ["MD5"] = entry.Md5,
                    ["full_md5"] = entry.Md5,
                    ["size"] = file.Length,
                    ["language"] = "",
                    ["hash"] = entry.Hash,
                    ["id"] = Math.Max(0, ids.GetValueOrDefault(Path.GetFileNameWithoutExtension(file.Name)))
                });
                summary.Append(file.Name).Append(file.Length).Append(entry.Md5);
            }

            var size = paks.Sum(file => file.Length);
            total += size;
            archives.Add(new JsonObject {
                ["zip_name"] = $"{folder.Name}.zip",
                ["path"] = $"local/{folder.Name}.zip",
                ["version"] = version,
                ["size"] = size,
                ["full_md5"] = Convert.ToHexStringLower(MD5.HashData(Encoding.UTF8.GetBytes(summary.ToString()))),
                ["paks"] = new JsonArray([.. paks.Select(file => (JsonNode)file.Name)])
            });
        }

        var (officialVersion, officialHashes) = OfficialHashes(settings);
        foreach (var (name, entry) in cache)
            if (officialHashes.TryGetValue(entry.Md5, out var hash)) cache[name] = entry with { Hash = hash };

        foreach (var match in clientLogs.SelectMany(File.ReadLines).Select(line => ClientHash().Match(line)).Where(match => match.Success))
        {
            var name = match.Groups["name"].Value;
            if (cache.TryGetValue(name, out var entry) && entry.Size == long.Parse(match.Groups["size"].Value))
                cache[name] = entry with { Hash = match.Groups["hash"].Value };
        }
        var position = 0;
        foreach (var archive in archives)
            foreach (var pak in archive!["paks"]!.AsArray())
                files[position++]!["hash"] = cache[$"{Path.GetFileNameWithoutExtension((string)archive["zip_name"]!)}/{pak}"].Hash;

        var manifest = new JsonObject {
            ["ReqResult"] = "OK", ["ErrorCode"] = "", ["Ext"] = "userid:",
            ["Data"] = new JsonArray(new JsonObject {
                ["ver"] = version,
                ["addr"] = $"{server}hotupdate/",
                ["addrs"] = new JsonArray($"{server}hotupdate/"),
                ["enableAuth"] = false,
                ["hot_update"] = true,
                ["audit"] = false,
                ["hasPreDownload"] = false,
                ["totalsize"] = total,
                ["fileinfo"] = files,
                ["zipinfo"] = archives
            })
        };
        Directory.CreateDirectory(Path.GetDirectoryName(settings.Manifest)!);
        File.WriteAllText(settings.Manifest, manifest.ToJsonString());
        File.WriteAllText(cacheFile, JsonSerializer.Serialize(cache));
        Console.WriteLine($"{files.Count} files of version {version} written to {settings.Manifest}");
        if (missing > 0) Console.WriteLine($"Warning: Lunaria's assets\\pak-keys.json has no key for {missing} of the installed paks, so their content will not load.");
        if (officialVersion != version) Console.WriteLine($"Warning: Lunaria's assets\\queryversionres.json is for version {officialVersion}, so the client may download newer files again. Update Lunaria, then run manifest again.");
    }

    /// <summary>The client hashes large files in its own way, so its hashes are taken from the official list, by MD5.</summary>
    private static (string? Version, Dictionary<string, string> Hashes) OfficialHashes(Settings settings)
    {
        var data = JsonNode.Parse(File.ReadAllText(Path.Combine(settings.LunariaDir, "assets", "queryversionres.json")))!["Data"]![0]!;
        return ((string?)data["ver"], data["fileinfo"]!.AsArray()
            .DistinctBy(file => (string)file!["full_md5"]!)
            .ToDictionary(file => (string)file!["full_md5"]!, file => (string)file!["hash"]!));
    }

    public static string? VersionOf(string manifest) => File.Exists(manifest)
        ? (string?)JsonNode.Parse(File.ReadAllText(manifest))?["Data"]?[0]?["ver"]
        : null;

    private static IEnumerable<DirectoryInfo> Folders(string root) => new DirectoryInfo(root).GetDirectories()
        .OrderBy(folder => folder.Name, StringComparer.Ordinal)
        .SelectMany(folder => Folders(folder.FullName).Prepend(folder));

    private static Entry HashFile(FileInfo file, long modified)
    {
        using var md5 = IncrementalHash.CreateHash(HashAlgorithmName.MD5);
        var xxh3 = new XxHash3();
        using var stream = new FileStream(file.FullName, FileMode.Open, FileAccess.Read, FileShare.Read, 1, FileOptions.SequentialScan);
        var buffer = new byte[4 << 20];
        int read;
        while ((read = stream.Read(buffer)) > 0)
        {
            md5.AppendData(buffer, 0, read);
            xxh3.Append(buffer.AsSpan(0, read));
        }
        return new Entry(file.Length, modified, Convert.ToHexStringLower(md5.GetHashAndReset()), xxh3.GetCurrentHashAsUInt64().ToString("x16"));
    }

    private static Dictionary<Guid4, int> KeyIds(Settings settings)
    {
        var catalog = JsonNode.Parse(File.ReadAllText(Path.Combine(settings.LunariaDir, "assets", "pak-keys.json")))!["keys"]!.AsObject();
        var byKey = new Dictionary<string, int>();
        foreach (var (id, key) in catalog) byKey[(string)key!] = int.Parse(id);

        return DynamicKeys(settings).ToDictionary(key => key.Guid,
            key => byKey.GetValueOrDefault(Convert.ToBase64String(Convert.FromHexString(key.Hex)), MissingKey));
    }

    private static IEnumerable<(Guid4 Guid, string Hex)> DynamicKeys(Settings settings) =>
        JsonNode.Parse(File.ReadAllText(settings.PakKeys))!["dynamicKeys"]!.AsArray()
            .Select(key => (Guid4.Parse((string)key!["guid"]!), ((string)key["key"]!).Replace("0x", "", StringComparison.OrdinalIgnoreCase)))
            .DistinctBy(key => key.Item1);

    /// <summary>The key that opens a pak, for each installed pak.</summary>
    public static Func<FileInfo, string> PakKeyFinder(Settings settings)
    {
        var main = (string)JsonNode.Parse(File.ReadAllText(settings.PakKeys))!["mainKey"]!;
        var keys = DynamicKeys(settings).ToDictionary(key => key.Guid, key => key.Hex);
        return pak => Match(pak, keys, main);
    }

    private static int KeyId(FileInfo pak, Dictionary<Guid4, int> ids) => Match(pak, ids, 0);

    private static T Match<T>(FileInfo pak, Dictionary<Guid4, T> byGuid, T fallback)
    {
        using var stream = pak.OpenRead();
        stream.Seek(-Math.Min(stream.Length, 4096), SeekOrigin.End);
        var tail = new byte[stream.Length - stream.Position];
        stream.ReadExactly(tail);
        for (var i = 0; i + 16 <= tail.Length; i++)
            if (byGuid.TryGetValue(Guid4.Read(tail.AsSpan(i)), out var found)) return found;
        return fallback;
    }

    private readonly record struct Guid4(uint A, uint B, uint C, uint D)
    {
        public static Guid4 Parse(string hex) => new(Part(hex, 0), Part(hex, 1), Part(hex, 2), Part(hex, 3));

        public static Guid4 Read(ReadOnlySpan<byte> data) => new(
            BitConverter.ToUInt32(data), BitConverter.ToUInt32(data[4..]), BitConverter.ToUInt32(data[8..]), BitConverter.ToUInt32(data[12..]));

        private static uint Part(string hex, int index) => Convert.ToUInt32(hex.Substring(index * 8, 8), 16);
    }

    [GeneratedRegex(@"Paks/(?<name>[^/\s]+/\S+) size=(?<size>\d+) -> (?<hash>[0-9a-f]{16})")]
    private static partial Regex ClientHash();
}
