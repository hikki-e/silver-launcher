using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace SilverLauncher;

public sealed record CatalogItem(long Id, string? Name, string? Desc, int Type, int Rare, long Limit);

/// <param name="Warning">Why the names are missing, else null.</param>
public sealed record CatalogData(List<CatalogItem> Items, SortedDictionary<string, string> Types, SortedDictionary<string, string> Regions, string? Warning)
{
    public List<Mission> Missions { get; init; } = [];
    /// <summary>The titles of signs and posters to read in the city.</summary>
    public Dictionary<string, string> Gossip { get; init; } = [];
}

/// <summary>The items of the server with the names from the installed client.</summary>
public sealed partial class Catalog(Settings settings)
{
    private readonly Lock _gate = new();
    private readonly string _tables = Path.Combine(settings.LunariaDir, "assets", "tables");
    private (string Version, DateTime Tables, CatalogData Data)? _loaded;

    public CatalogData Get()
    {
        lock (_gate)
        {
            try
            {
                var version = settings.ContentVersion;
                var changed = Directory.GetFiles(_tables).Max(File.GetLastWriteTimeUtc);
                if (_loaded is { } loaded && loaded.Version == version && loaded.Tables == changed) return loaded.Data;
                var data = Load(Path.Combine(settings.Root, "data", $"catalog-{version}-2.json"), changed);
                _loaded = (version, changed, data);
                return data;
            }
            catch (Exception error)
            {
                // Not kept, so the next request tries again: the client's files are moved for a moment during start and stop.
                Console.Error.WriteLine($"The item names could not be read: {error.Message}");
                return Join(_tables, [], []) with { Warning = $"The item names could not be read: {error.Message}" };
            }
        }
    }

    private CatalogData Load(string cache, DateTime changed)
    {
        if (File.Exists(cache) && File.GetLastWriteTimeUtc(cache) > changed)
        {
            try { return JsonSerializer.Deserialize<CatalogData>(File.ReadAllText(cache), JsonSerializerOptions.Web)!; }
            catch (JsonException) { }
        }
        var client = Extract("pakchunk1-BaseTable-*.pak", "c_itemuitable.data", "c_tasktypeuitable.data", "c_tasksetuitable.data", "c_observeboardtable.data",
            "c_huntuitable.data", "c_huntnodeuitable.data").ConvertAll(Protobuf.Rows);
        var texts = Protobuf.Rows(Extract("pakchunk81-EnglishText-*.pak", "c_en.data")[0]);
        var data = Join(_tables, client[0], texts) with {
            Missions = Missions.Build(_tables, TextOf(texts), client[1], client[2], client[4], client[5]),
            Gossip = Gossip(client[3], TextOf(texts))
        };
        Directory.CreateDirectory(Path.GetDirectoryName(cache)!);
        File.WriteAllText(cache + ".tmp", JsonSerializer.Serialize(data, JsonSerializerOptions.Web));
        File.Move(cache + ".tmp", cache, overwrite: true);
        return data;
    }

    /// <summary>Reads each table from the newest pak that has it.</summary>
    private List<byte[]> Extract(string paks, params string[] tables)
    {
        var keyOf = ContentManifest.PakKeyFinder(settings);
        var folder = $"{settings.ProjectName}/Content/TableData/Binary/Client/";
        var found = new Dictionary<string, byte[]>();
        var work = Directory.CreateTempSubdirectory("silver-launcher-");
        try
        {
            foreach (var pak in new DirectoryInfo(settings.ContentPaksDir).EnumerateFiles(paks, SearchOption.AllDirectories)
                         .OrderByDescending(file => int.TryParse(PatchNumber().Match(file.Name).Groups[1].Value, out var number) ? number : 0))
            {
                var missing = tables.Where(table => !found.ContainsKey(table)).ToList();
                if (missing.Count == 0) break;
                var start = new ProcessStartInfo(settings.Repak, ["--aes-key", keyOf(pak), "unpack", "-q", "-f", .. missing.SelectMany(table => new[] { "-i", folder + table }), "-o", work.FullName, pak.FullName]) {
                    UseShellExecute = false,
                    CreateNoWindow = true
                };
                using var repak = Process.Start(start)!;
                repak.WaitForExit();
                if (repak.ExitCode != 0) throw new UserError($"repak could not read {pak.Name}. Update the PAK_KEYS file.");
                foreach (var table in missing)
                    if (Path.Combine(work.FullName, folder + table) is var file && File.Exists(file)) found[table] = File.ReadAllBytes(file);
            }
        }
        finally { work.Delete(recursive: true); }
        return [.. tables.Select(table => found.GetValueOrDefault(table) ?? throw new UserError($"{table} is not in the installed content."))];
    }

    public static Func<long?, string?> TextOf(IEnumerable<ProtoRow> rows)
    {
        var texts = new Dictionary<long, string>();
        foreach (var row in rows) texts[row.Number(1)] = row.Text(2);
        return id => id is { } known && texts.GetValueOrDefault(known) is { Length: > 0 } text ? text : null;
    }

    /// <summary>A sign has a title, or a category name, or only its text.</summary>
    public static Dictionary<string, string> Gossip(IEnumerable<ProtoRow> rows, Func<long?, string?> text)
    {
        var titles = new Dictionary<string, string>();
        foreach (var row in rows)
            if (new[] { 7, 6, 8 }.Select(field => Missions.Clean(text(row.Number(field)))).FirstOrDefault(title => title is not null)?.Split('\n')[0] is { } title)
                titles[$"{row.Number(1)}"] = title.Length > 80 ? $"{title[..80].TrimEnd()}\u2026" : title;
        return titles;
    }

    public static CatalogData Join(string tables, IEnumerable<ProtoRow> itemRows, IEnumerable<ProtoRow> textRows)
    {
        var texts = textRows.ToList();
        var Text = TextOf(texts);

        var named = new Dictionary<long, ProtoRow>();
        foreach (var row in itemRows) named[row.Number(1)] = row;

        var items = Table(tables, "P_ItemTable").Select(item => {
            var id = (long)item["id"]!;
            var row = named.GetValueOrDefault(id);
            return new CatalogItem(id, Text(row?.Number(3)), Text(row?.Number(4)), (int)item["showType"]!, (int)item["rare"]!, (long)item["holdLimit"]!);
        }).ToList();
        var types = new SortedDictionary<string, string>();
        var regions = new SortedDictionary<string, string>();
        if (texts.Count == 0) return new CatalogData(items, types, regions, null);

        foreach (var type in Table(tables, "P_ItemTypeTable"))
            if (Text((long?)type["desc"]) is { } name) types[$"{type["id"]}"] = name;
        foreach (var region in Table(tables, "P_SubRegionTable"))
            if (Text((long?)region["subRegionName"]) is { } name) regions[$"{region["id"]}"] = name;
        AddQuestMaps(tables, regions, Text);
        return new CatalogData(items, types, regions, null);
    }

    /// <summary>Chests on separate maps: those maps have no name, so they get the one of the quest that enters them.</summary>
    private static void AddQuestMaps(string tables, SortedDictionary<string, string> regions, Func<long?, string?> text)
    {
        var maps = Table(tables, "P_WorldCollectObjTable").Select(item => $"{item["blockId"]}").Where(map => !regions.ContainsKey(map)).ToHashSet();
        var steps = Table(tables, "P_TaskSteps_POIQuest").ToDictionary(step => (long)step["id"]!, step => (long)step["originTaskId"]!);
        var quests = Table(tables, "C_TaskTaskUITable_POI").ToDictionary(quest => (long)quest["id"]!);
        var areas = Table(tables, "P_MapDataTable").ToDictionary(map => $"{map["id"]}", map => (int?)map["loadingGroupId"]); // shared by a region and the maps below it
        var found = new Dictionary<string, string>();
        foreach (var action in Table(tables, "P_TaskActions_POIQuest"))
            foreach (var parameter in new[] { "clientParam1", "clientParam2" })
                if (action[parameter]?.ToString() is { } map && maps.Contains(map) &&
                    steps.TryGetValue((long)action["originStep"]!, out var task) && quests.TryGetValue(task, out var quest) &&
                    text((long?)quest["taskName"]) is { } name)
                    found.TryAdd(map, name);
        var places = regions.Where(region => areas.GetValueOrDefault(region.Key) is not null).ToLookup(region => areas[region.Key], region => region.Value);
        foreach (var same in found.GroupBy(map => map.Value).ToList())
            foreach (var (map, name) in same)
                regions[map] = same.Count() == 1 ? name : $"{name} ({places[areas.GetValueOrDefault(map)].FirstOrDefault() ?? map})";
    }

    public static IEnumerable<JsonObject> Table(string tables, string name) =>
        JsonNode.Parse(File.ReadAllText(Path.Combine(tables, $"{name}.json")))![name]!.AsObject().Select(row => row.Value!.AsObject());

    [GeneratedRegex(@"_(\d+)_P\.pak$")]
    private static partial Regex PatchNumber();
}

/// <summary>One message: the last value of each field.</summary>
public sealed class ProtoRow
{
    private readonly Dictionary<int, long> _numbers = [];
    private readonly Dictionary<int, ReadOnlyMemory<byte>> _bytes = [];

    public ProtoRow(ReadOnlyMemory<byte> data)
    {
        foreach (var (field, number, bytes) in Protobuf.Fields(data))
            if (bytes is { } value) _bytes[field] = value;
            else _numbers[field] = number;
    }

    public long Number(int field) => _numbers.GetValueOrDefault(field);
    public ReadOnlyMemory<byte> Bytes(int field) => _bytes.GetValueOrDefault(field);
    public string Text(int field) => Encoding.UTF8.GetString(_bytes.GetValueOrDefault(field).Span);
}

public static class Protobuf
{
    /// <summary>The rows of a client table: field 1 is its description, field 2 the array message with the rows in field 1.</summary>
    public static List<ProtoRow> Rows(byte[] table) =>
        [.. Fields(table).Where(field => field.Field == 2).SelectMany(array => Fields(array.Bytes!.Value)).Where(field => field.Field == 1).Select(row => new ProtoRow(row.Bytes!.Value))];

    public static IEnumerable<(int Field, long Number, ReadOnlyMemory<byte>? Bytes)> Fields(ReadOnlyMemory<byte> data)
    {
        var position = 0;
        while (position < data.Length)
        {
            var tag = Varint(data.Span, ref position);
            var field = (int)(tag >> 3);
            if ((tag & 7) == 0)
            {
                yield return (field, Varint(data.Span, ref position), null);
                continue;
            }
            var length = (tag & 7) switch {
                1 => 8,
                2 => Varint(data.Span, ref position),
                5 => 4,
                var type => throw new InvalidDataException($"Unknown field type {type}.")
            };
            if (length < 0 || length > data.Length - position) throw new InvalidDataException("The table ends too early.");
            yield return (field, 0, data.Slice(position, (int)length));
            position += (int)length;
        }
    }

    private static long Varint(ReadOnlySpan<byte> data, ref int position)
    {
        var value = 0L;
        for (var shift = 0; shift < 64; shift += 7)
        {
            if (position == data.Length) throw new InvalidDataException("The table ends too early.");
            var next = data[position++];
            value |= (long)(next & 127) << shift;
            if (next < 128) return value;
        }
        throw new InvalidDataException("Bad number.");
    }
}
