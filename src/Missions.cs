using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace SilverLauncher;

/// <param name="Id">The first row. A quest is split into several rows: its start, its parts and its endings.</param>
/// <param name="Type">1 for a main table quest, 2 for an enigma or another point of interest, 3 for a hunt of the bounty board.</param>
/// <param name="Done">The rows that end the quest: all of them, or with <paramref name="Any"/> one of them.</param>
/// <param name="Needs">[type, row] of the quests that must be finished first.</param>
/// <param name="Known">False if no table says what starts it.</param>
public sealed record Mission(long Id, int Type, string Name, string Category, string? Desc, string? Area, List<long> Rows, List<long> Done, bool Any,
    string? Map, int? X, int? Y, int? Z, int Level, List<long[]> Needs, bool Known);

/// <summary>Builds the quest list from the server's tables and the client's texts.</summary>
public sealed partial class Missions
{
    private const int Main = 1, Poi = 2, Hunt = 3;
    private const int HuntSet = 25;
    private const int Reputation = 99987; // seven separate story gates share this one's name

    private readonly string _tables;
    private readonly Func<long?, string?> _text;
    private readonly Dictionary<(int Type, long Id), JsonObject> _tasks = [];
    private readonly Dictionary<(int Type, long Id), JsonObject> _steps = [];
    private readonly Dictionary<(int Type, long Id), JsonObject> _actions = [];
    private readonly ILookup<(int, long), (int Type, long Id)> _before, _waitsFor, _waiters;
    private readonly Dictionary<(int, long), JsonObject> _rules;
    private readonly Dictionary<long, JsonObject> _conditions;
    private readonly HashSet<(int Type, long Id)> _listed = [];
    private readonly Dictionary<string, string?> _districts;
    private readonly List<(string Map, (int? X, int? Y, int? Z) At)> _places;

    private Missions(string tables, Func<long?, string?> text)
    {
        (_tables, _text) = (tables, text);
        foreach (var (type, name) in new[] { (Main, "QuestMain"), (Poi, "POIQuest") })
        {
            foreach (var row in Table($"P_TasksList_{name}")) _tasks[(type, Number(row, "id"))] = row;
            foreach (var row in Table($"P_TaskSteps_{name}")) _steps[(type, Number(row, "id"))] = row;
            foreach (var row in Table($"P_TaskActions_{name}")) _actions[(type, Number(row, "id"))] = row;
        }
        _rules = Table("P_TaskAcceptTable").ToDictionary(row => ((int)Number(row, "taskType"), Number(row, "taskId")));
        _conditions = Table("P_TaskAcceptCond").ToDictionary(row => Number(row, "id"));

        _districts = Table("P_SubRegionTable").ToDictionary(row => $"{row["id"]}", row => _text(Number(row, "subRegionName")));
        _places = [.. Table("P_FunctionalNPC_Com").Select(place => ($"{place["mapId"]}", Point($"{place["position"]}"))).Where(place => _districts.ContainsKey(place.Item1) && place.Item2.X is not null)];

        var before = _tasks.SelectMany(task => Numbers(task.Value, "nextTasks").Select(next => (Task: (task.Key.Type, next), Before: task.Key)))
            .Concat(Links(15)) // starts another task
            .Concat(Table("P_AffinityInteractionReward").SelectMany(date => Numbers(date, "dateTaskId")
                .SelectMany(task => Numbers(date, "unlockTaskId").Select(unlock => ((Main, task), (Main, unlock))))));
        _before = before.ToLookup(link => link.Item1, link => link.Item2);
        var waits = Links(20).ToList(); // waits until another task is finished
        _waitsFor = waits.ToLookup(link => link.Owner, link => link.Task);
        _waiters = waits.ToLookup(link => link.Task, link => link.Owner);
    }

    private IEnumerable<((int, long) Task, (int, long) Owner)> Links(int target) =>
        from action in _actions
        where Number(action.Value, "serverTargetType") == target
        let owner = _steps.GetValueOrDefault((action.Key.Type, Number(action.Value, "originStep")))
        where owner is not null
        let type = Number(action.Value, "serverParam2")
        select (((int)(type == 0 ? Main : type), Number(action.Value, "serverParam1")), (action.Key.Type, Number(owner, "originTaskId")));

    public static List<Mission> Build(string tables, Func<long?, string?> text, IEnumerable<ProtoRow> typeRows, IEnumerable<ProtoRow> setRows,
        IEnumerable<ProtoRow> huntRows, IEnumerable<ProtoRow> huntNodeRows)
    {
        var builder = new Missions(tables, text);
        return builder.WithoutIndirectNeeds([.. builder.MainQuests(typeRows, setRows), .. builder.PointsOfInterest(), .. builder.Hunts(huntRows, huntNodeRows)]);
    }

    private List<Mission> MainQuests(IEnumerable<ProtoRow> typeRows, IEnumerable<ProtoRow> setRows)
    {
        var types = typeRows.ToDictionary(row => row.Number(1), row => _text(row.Number(2)));
        var sets = setRows.ToDictionary(row => row.Number(1), row => _text(row.Number(2)));
        var ui = Table("C_TaskTaskUITable").ToDictionary(row => Number(row, "id"));
        var achievements = Table("P_AchievementTable").Where(row => Number(row, "subType") == 4).Select(row => Number(row["args"]![0])).ToHashSet();
        var endings = Endings();

        var groups = _tasks.Keys.Where(task => task.Type == Main).Select(task => task.Id)
            .Where(id => ui.TryGetValue(id, out var row) && row["hideInpanel"]?.GetValue<bool>() != true && Name(row) is not null)
            .GroupBy(id => {
                var (row, type) = (ui[id], Number(ui[id], "taskType"));
                return (type, Set: type == 2 ? Number(row, "taskSetid") : 0, Name: Name(row)!, Alone: Name(row) == Name(ui.GetValueOrDefault(Reputation)) ? id : 0);
            })
            // The parts of hunts belong to the bounty board, and nothing starts this one.
            .Where(group => group.Key.Set != HuntSet && !group.Contains(910001))
            .ToList();
        foreach (var id in groups.SelectMany(group => group)) _listed.Add((Main, id));

        return groups.ConvertAll(group => {
            var rows = group.ToList();
            var start = rows.FirstOrDefault(id => _rules.ContainsKey((Main, id)),
                rows.FirstOrDefault(id => _before[(Main, id)].Any(task => !rows.Contains(task.Id)), rows.Min()));
            var (done, any) = Done(rows);
            var (needs, level, known) = Needs((Main, start), rows);
            var area = First("taskAreaName");
            var (x, y, z, map) = Position(start, area);
            return new Mission(start, Main, group.Key.Name, sets.GetValueOrDefault(group.Key.Set) ?? types.GetValueOrDefault(group.Key.type) ?? "Other",
                First("taskDesc"), area, rows, done, any, map, x, y, z, level, needs, known);

            string? First(string field) => rows.Select(id => Clean(_text(Number(ui[id], field)))).FirstOrDefault(text => text is not null);
        });

        string? Name(JsonObject? row) => row is null ? null : Clean(_text(Number(row, "taskName")));

        (List<long>, bool) Done(List<long> rows)
        {
            if (rows.Where(endings.Contains).ToList() is { Count: > 0 } ends) return (ends, true);
            if (rows.Where(achievements.Contains).ToList() is { Count: > 0 } counted) return (counted, false);
            if (rows.Where(id => Number(_tasks[(Main, id)], "rewardId") != 0).ToList() is { Count: > 0 } paid) return (paid, false);
            return (rows.Where(id => !Numbers(_tasks[(Main, id)], "nextTasks").Any(rows.Contains)).ToList(), false);
        }
    }

    /// <summary>The quest rows that close a case with one of its endings.</summary>
    private HashSet<long> Endings()
    {
        var final = Table("P_CaseStageTable").Where(stage => Number(stage, "stageAdvanceType") == 3).SelectMany(stage => Numbers(stage, "nextStageList")).ToHashSet();
        return [.. from action in _actions
            where action.Key.Type == Main && Number(action.Value, "serverTargetType") == 34 && final.Contains(Number(action.Value, "serverParam2"))
            select Number(_steps[(Main, Number(action.Value, "originStep"))], "originTaskId")];
    }

    /// <summary>The hunts a bounty board can offer, placed where they begin.</summary>
    private IEnumerable<Mission> Hunts(IEnumerable<ProtoRow> huntRows, IEnumerable<ProtoRow> nodeRows)
    {
        var hunts = huntRows.ToDictionary(row => row.Number(1));
        var nodes = nodeRows.ToDictionary(row => row.Number(1));
        var stages = Table("P_HuntStageTable").ToDictionary(row => Number(row, "id"));
        var definitions = Table("P_HuntTable").ToDictionary(row => Number(row, "id"));
        foreach (var board in Table("P_HuntRefreshBoardTable"))
            foreach (var id in Numbers(board, "huntIds"))
            {
                if (!hunts.TryGetValue(id, out var hunt) || Clean(_text(hunt.Number(9))) is not { } name) continue;
                var first = nodes.GetValueOrDefault(Numbers(stages[Numbers(definitions[id], "stageIdList").First()], "nodeIdList").First());
                // Secret bounties all have the same title. The person to see first tells them apart.
                if (name.All(letter => letter == '?') && Clean(_text(first?.Number(3))) is { } person) name = $"{name} {person}";
                var at = first is null ? [] : Protobuf.Fields(first.Bytes(11)).Select(part => Encoding.UTF8.GetString(part.Bytes!.Value.Span)).Skip(1).ToList();
                var (x, y, z, map) = Placed(Point(string.Join(',', at)));
                yield return new Mission(id, Hunt, name, Clean(_text(Number(board, "nameId"))) ?? "Hunts", Clean(_text(hunt.Number(10))),
                    map is null ? null : _districts.GetValueOrDefault(map), [id], [id], false, map, x, y, z, 0, [], true);
            }
    }

    /// <summary>The ones the game counts for the exploration of a district.</summary>
    private List<Mission> PointsOfInterest()
    {
        var quests = Table("P_RegionProgressTypeRegistTable").Where(type => Number(type, "isTask") == 1).Select(type => Number(type, "id")).ToHashSet();
        var counted = new[] { "Morgue", "Four", "Dayfair" }.SelectMany(area => Table($"P_RegionSequenceTable_{area}"))
            .Where(row => quests.Contains(Number(row, "type"))).SelectMany(row => Numbers(row, "paramId")).ToHashSet();
        var rows = Table("C_TaskTaskUITable_POI").Where(row => counted.Contains(Number(row, "id")) && _text(Number(row, "taskName")) is not null).ToList();
        foreach (var row in rows) _listed.Add((Poi, Number(row, "id")));

        return rows.ConvertAll(row => {
            var (id, region) = (Number(row, "id"), Number(row, "subregionId"));
            var (needs, level, known) = Needs((Poi, id), [id]);
            var (x, y, z) = Point($"{row["poiPoint"]}");
            return new Mission(id, Poi, Clean(_text(Number(row, "taskName")))!, Clean(_text(Number(row, "taskTypeid"))) ?? "Other", Clean(_text(Number(row, "taskDesc"))),
                _districts.GetValueOrDefault($"{region}"), [id], [id], false, _districts.ContainsKey($"{region}") && x is not null ? $"{region}" : null, x, y, z, level, needs, known);
        });
    }

    private (List<long[]> Needs, int Level, bool Known) Needs((int Type, long Id) start, List<long> own)
    {
        var level = 0;
        var known = false;
        var needs = new HashSet<(int Type, long Id)>();
        var seen = new HashSet<(int, long)>();
        Follow(start);
        // Some quests start in the world. A hidden task that waits for the quest was started together with it.
        if (!known)
            foreach (var waiter in _waiters[start].Where(task => !_listed.Contains(task))) Follow(waiter);
        needs.RemoveWhere(need => need.Type == start.Type && own.Contains(need.Id));
        return ([.. needs.Select(need => new[] { need.Type, need.Id })], level, known);

        void Follow((int Type, long Id) task)
        {
            if (!seen.Add(task)) return;
            if (_rules.TryGetValue(task, out var rule))
            {
                known = true;
                foreach (var condition in Numbers(rule, "acceptConditionIdList").Prepend(Number(rule, "unlockConditionId")).Where(id => id != 0).Select(id => _conditions[id]))
                {
                    var values = condition["conditionParams"]!.AsArray();
                    if (Number(condition, "conditionType") == 4) level = Math.Max(level, (int)Number(values[0]));
                    if (Number(condition, "conditionType") == 5) Require(((int)Number(values[0]), Number(values[1])));
                }
                return;
            }
            foreach (var before in _before[task])
            {
                known = true;
                Require(before);
            }
        }

        // A hidden task stands for what it waits for and what comes before it.
        void Require((int Type, long Id) task)
        {
            if (_listed.Contains(task)) { needs.Add(task); return; }
            foreach (var waited in _waitsFor[task].Where(_listed.Contains)) needs.Add(waited);
            Follow(task);
        }
    }

    /// <summary>Drops what another needed quest needs anyway.</summary>
    private List<Mission> WithoutIndirectNeeds(List<Mission> missions)
    {
        var owner = missions.SelectMany(mission => mission.Rows.Select(row => (Task: ((long)mission.Type, row), mission))).ToDictionary(pair => pair.Task, pair => pair.mission);
        return missions.ConvertAll(mission => mission with {
            Needs = mission.Needs.Where(need => !mission.Needs.Any(other => other != need && Leads(owner[(other[0], other[1])], owner[(need[0], need[1])], []))).ToList()
        });

        bool Leads(Mission from, Mission to, HashSet<Mission> seen) => from != to && seen.Add(from)
            && from.Needs.Select(need => owner[(need[0], need[1])]).Any(next => next == to || Leads(next, to, seen));
    }

    /// <summary>Where the quest is accepted, or else the place of an early objective if that is in the area the game names.</summary>
    private (int? X, int? Y, int? Z, string? Map) Position(long task, string? area)
    {
        if (_rules.TryGetValue((Main, task), out var rule))
            foreach (var condition in Numbers(rule, "acceptConditionIdList").Select(id => _conditions[id]).Where(row => Number(row, "conditionType") == 1))
                return Placed(Point(string.Join(',', condition["conditionParams"]!.AsArray().Skip(1))));
        return Numbers(_tasks[(Main, task)], "steps").Take(6).SelectMany(step => Numbers(_steps[(Main, step)], "actions"))
            .Select(id => _actions.GetValueOrDefault((Main, id))).Where(action => action is not null && Number(action, "targetType") == 1 && Number(action, "mapId") == 100)
            .Select(action => Placed(Point($"{action!["clientParam1"]}")))
            .FirstOrDefault(place => place.Map is not null && _districts.GetValueOrDefault(place.Map) is { } name && area?.StartsWith(name) == true);
    }

    private (int?, int?, int?, string? Map) Placed((int? X, int? Y, int? Z) at) => at is not ({ } x, { } y, { } z) ? default
        : (x, y, z, _places.MinBy(place => Math.Pow(place.At.X!.Value - x, 2) + Math.Pow(place.At.Y!.Value - y, 2) + Math.Pow(place.At.Z!.Value - z, 2)).Map);

    private static (int? X, int? Y, int? Z) Point(string text)
    {
        var parts = text.Split(',').Select(part => double.TryParse(part, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) ? (int?)Math.Round(value) : null).ToArray();
        return parts is [{ } x, { } y, { } z] ? (x, y, z) : default;
    }

    public static string? Clean(string? text) => text is null ? null : Markup().Replace(text, "").Trim() is { Length: > 0 } clean ? clean : null;

    private IEnumerable<JsonObject> Table(string name) => Catalog.Table(_tables, name);
    private static IEnumerable<long> Numbers(JsonObject row, string field) => row[field]?.AsArray().Select(Number) ?? [];
    private static long Number(JsonObject row, string field) => Number(row[field]);
    private static long Number(JsonNode? value) => long.TryParse($"{value}", NumberStyles.Integer, CultureInfo.InvariantCulture, out var number) ? number : 0;

    [GeneratedRegex(@"<[^<>]*>")]
    private static partial Regex Markup();
}
