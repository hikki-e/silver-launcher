using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Text;
using System.Text.Json.Nodes;
using Xunit;

namespace SilverLauncher.Tests;

public sealed class UiTests : IDisposable
{
    private const int Port = 10939;
    private readonly string _root = Directory.CreateTempSubdirectory("ui-").FullName;

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private string Write(string name, string text)
    {
        var file = Path.Combine(_root, name);
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, text);
        return file;
    }

    // Protobuf, by hand

    private static byte[] Varint(long value)
    {
        var bytes = new List<byte>();
        for (; value > 127; value >>= 7) bytes.Add((byte)(value & 127 | 128));
        return [.. bytes, (byte)value];
    }

    private static byte[] Number(int field, long value) => [.. Varint(field << 3), .. Varint(value)];
    private static byte[] Bytes(int field, byte[] value) => [.. Varint(field << 3 | 2), .. Varint(value.Length), .. value];
    private static byte[] Text(int field, string value) => Bytes(field, Encoding.UTF8.GetBytes(value));
    private static byte[] Table(params byte[][] rows) => [.. Text(1, "schema"), .. Bytes(2, [.. rows.SelectMany(row => Bytes(1, row))])];

    [Fact]
    public void JoinsClientNamesWithServerItems()
    {
        Write("P_ItemTable.json", """{"P_ItemTable":{"1":{"id":1,"showType":1,"rare":3,"holdLimit":99},"7":{"id":7,"showType":2,"rare":1,"holdLimit":5}}}""");
        Write("P_ItemTypeTable.json", """{"P_ItemTypeTable":{"1":{"id":1,"desc":1320000000},"2":{"id":2,"desc":5}}}""");
        Write("P_SubRegionTable.json", """{"P_SubRegionTable":{"100001":{"id":100001,"subRegionName":21},"100002":{"id":100002,"subRegionName":22}}}""");
        Write("P_WorldCollectObjTable.json", """{"P_WorldCollectObjTable":{"1":{"blockId":100001},"2":{"blockId":300},"3":{"blockId":301},"4":{"blockId":302},"5":{"blockId":303}}}""");
        Write("P_TaskSteps_POIQuest.json", """{"P_TaskSteps_POIQuest":{"10":{"id":10,"originTaskId":1},"20":{"id":20,"originTaskId":2},"30":{"id":30,"originTaskId":3}}}""");
        Write("C_TaskTaskUITable_POI.json", """{"C_TaskTaskUITable_POI":{"1":{"id":1,"taskName":31},"2":{"id":2,"taskName":31},"3":{"id":3,"taskName":32}}}""");
        Write("P_MapDataTable.json", """{"P_MapDataTable":{"1":{"id":100001,"loadingGroupId":5},"2":{"id":100002,"loadingGroupId":6},"3":{"id":300,"loadingGroupId":5},"4":{"id":301,"loadingGroupId":6},"5":{"id":302}}}""");
        Write("P_TaskActions_POIQuest.json", """{"P_TaskActions_POIQuest":{"1":{"originStep":10,"clientParam1":"300"},"2":{"originStep":20,"clientParam2":"301"},"3":{"originStep":30,"clientParam1":"302"}}}""");
        var texts = Table([.. Number(1, 1310000001), .. Text(2, "Ounce")], [.. Number(1, 1310000002), .. Text(2, "Money \u2013 small")], [.. Number(1, 1320000000), .. Text(2, "Currency")],
            [.. Number(1, 21), .. Text(2, "Riverside")], [.. Number(1, 22), .. Text(2, "Felix")], [.. Number(1, 31), .. Text(2, "Special Response")], [.. Number(1, 32), .. Text(2, "Nightmare")]);
        var items = Table([.. Number(1, 1), .. Number(3, 1310000001), .. Number(4, 1310000002)], [.. Number(1, 8), .. Number(3, 1310000001)]);

        var data = Catalog.Join(_root, Protobuf.Rows(items), Protobuf.Rows(texts));

        Assert.Equal([new CatalogItem(1, "Ounce", "Money \u2013 small", 1, 3, 99), new CatalogItem(7, null, null, 2, 1, 5)], data.Items);
        Assert.Equal(new Dictionary<string, string> { ["1"] = "Currency" }, data.Types);
        Assert.Equal(new Dictionary<string, string> {
            ["100001"] = "Riverside", ["100002"] = "Felix", ["300"] = "Special Response (Riverside)", ["301"] = "Special Response (Felix)", ["302"] = "Nightmare"
        }, data.Regions);
        Assert.Throws<InvalidDataException>(() => Protobuf.Rows(texts[..^3]));
        Assert.All(Catalog.Join(_root, [], []).Items, item => Assert.Null(item.Name));
    }

    [Fact]
    public void BuildsTheQuestList()
    {
        void Table(string name, string rows) => Write($"{name}.json", $"{{\"{name}\":{{{rows}}}}}");
        foreach (var name in new[] { "P_AffinityInteractionReward", "P_RegionSequenceTable_Four", "P_RegionSequenceTable_Dayfair" }) Table(name, "");
        // 1 leads to the hidden 2, which leads to 3. 4 and its endings 5 and 6 need 3 and level 20. 7 is hidden and waits for 4, 8 needs 7. 9 has no start.
        Table("P_TasksList_QuestMain", """
            "1":{"id":1,"steps":[10],"nextTasks":[2],"rewardId":7}, "2":{"id":2,"steps":[],"nextTasks":[3]}, "3":{"id":3,"steps":[30]}, "4":{"id":4,"steps":[],"rewardId":7},
            "5":{"id":5,"steps":[50]}, "6":{"id":6,"steps":[60]}, "7":{"id":7,"steps":[70]}, "8":{"id":8,"steps":[]}, "9":{"id":9,"steps":[]}, "20":{"id":20,"steps":[]}, "21":{"id":21,"steps":[]}
            """);
        Table("P_TaskSteps_QuestMain", """
            "10":{"id":10,"originTaskId":1,"actions":[100]}, "30":{"id":30,"originTaskId":3,"actions":[300]}, "50":{"id":50,"originTaskId":5}, "60":{"id":60,"originTaskId":6}, "70":{"id":70,"originTaskId":7}
            """);
        Table("P_TaskActions_QuestMain", """
            "100":{"id":100,"originStep":10,"targetType":1,"mapId":100,"clientParam1":"10,20.6,30"}, "300":{"id":300,"originStep":30,"targetType":1,"mapId":100,"clientParam1":"900,900,900"},
            "500":{"id":500,"originStep":50,"serverTargetType":34,"serverParam1":"1","serverParam2":"77"}, "600":{"id":600,"originStep":60,"serverTargetType":34,"serverParam1":"1","serverParam2":"78"},
            "700":{"id":700,"originStep":70,"serverTargetType":20,"serverParam1":"4","serverParam2":"1"}
            """);
        Table("P_CaseStageTable", """ "1":{"id":1,"stageAdvanceType":3,"nextStageList":[77,78]} """);
        Table("P_TaskAcceptTable", """ "1":{"taskType":1,"taskId":4,"unlockConditionId":1,"acceptConditionIdList":[2,3]}, "2":{"taskType":1,"taskId":8,"unlockConditionId":4} """);
        Table("P_TaskAcceptCond", """
            "1":{"id":1,"conditionType":4,"conditionParams":["20"]}, "2":{"id":2,"conditionType":5,"conditionParams":["1","3"]}, "3":{"id":3,"conditionType":1,"conditionParams":["3000","890","890","890"]},
            "4":{"id":4,"conditionType":5,"conditionParams":["1","7"]}
            """);
        Table("P_AchievementTable", """ "1":{"subType":4,"args":["3"]} """);
        Table("P_HuntRefreshBoardTable", """ "1":{"id":1,"nameId":73,"huntIds":[101,102]} """);
        Table("P_HuntTable", """ "101":{"id":101,"stageIdList":[11,12]}, "102":{"id":102,"stageIdList":[21]}, "103":{"id":103,"stageIdList":[21]} """);
        Table("P_HuntStageTable", """ "11":{"id":11,"nodeIdList":[110]}, "12":{"id":12,"nodeIdList":[120]}, "21":{"id":21,"nodeIdList":[210]} """);
        Table("C_TaskTaskUITable", string.Join(',', new[] { (1, 1, 1), (3, 2, 2), (4, 3, 2), (5, 3, 2), (6, 3, 2), (8, 4, 2), (9, 5, 2), (20, 6, 25), (21, 7, 25) }
            .Select(row => $$""" "{{row.Item1}}":{"id":{{row.Item1}},"taskName":{{row.Item2}},"taskAreaName":50,"taskType":{{(row.Item3 == 1 ? 1 : 2)}},"taskSetid":{{row.Item3}},"hideInpanel":false} """)
            .Append(""" "2":{"id":2,"taskName":1,"hideInpanel":true} """)));
        Table("P_SubRegionTable", """ "100001":{"id":100001,"subRegionName":51}, "100002":{"id":100002,"subRegionName":52} """);
        Table("P_FunctionalNPC_Com", """ "1":{"mapId":100001,"position":"0,0,0"}, "2":{"mapId":100002,"position":"900,900,900"}, "3":{"mapId":555,"position":"10,20,30"} """);
        Table("P_TasksList_POIQuest", """ "40":{"id":40,"steps":[]}, "41":{"id":41,"steps":[]} """);
        Table("P_TaskSteps_POIQuest", "");
        Table("P_TaskActions_POIQuest", "");
        Table("P_RegionProgressTypeRegistTable", """ "5":{"id":5,"isTask":1}, "6":{"id":6} """);
        Table("P_RegionSequenceTable_Morgue", """ "1":{"type":5,"paramId":[40]}, "2":{"type":6,"paramId":[41]} """);
        Table("C_TaskTaskUITable_POI", """ "40":{"id":40,"taskName":60,"taskTypeid":61,"subregionId":100002,"poiPoint":"1.4,2,3"}, "41":{"id":41,"taskName":60} """);
        var texts = new Dictionary<long, string> {
            [1] = "Start", [2] = "Middle", [3] = "<i>Case</>", [4] = "After", [5] = "Lost", [6] = "Hunt", [7] = "Unreleased", [50] = "Riverside, Morgue Street", [51] = "Riverside", [52] = "Felix",
            [60] = "Maze", [61] = "Mini Enigma", [70] = "Major Cases", [71] = "Untold Cases", [72] = "WANTED", [73] = "Board", [74] = "???", [75] = "Harmant", [76] = "Noblewoman"
        };
        ProtoRow Named(int id, int text) => new((byte[])[.. Number(1, id), .. Number(2, text)]);

        ProtoRow Hunt(int id, int name) => new((byte[])[.. Number(1, id), .. Number(9, name)]);
        ProtoRow Node(int id, int name, string x) => new((byte[])[.. Number(1, id), .. Number(3, name), .. Bytes(11, [.. Text(1, "FVector"), .. Text(1, x), .. Text(1, "900.2"), .. Text(1, "900")])]);

        var quests = Missions.Build(_root, id => texts.GetValueOrDefault(id ?? 0), [Named(1, 70)], [Named(2, 71), Named(25, 72)],
            [Hunt(101, 75), Hunt(102, 74), Hunt(103, 75)], [Node(110, 76, "901.4"), Node(210, 76, "902")]).ToDictionary(quest => quest.Name);

        Assert.Equal(["??? Noblewoman", "After", "Case", "Harmant", "Lost", "Maze", "Middle", "Start"], quests.Keys.Order());
        var hunt = quests["Harmant"];
        Assert.Equal((101L, 3, "Board", "Felix", 901, "100002"), (hunt.Id, hunt.Type, hunt.Category, hunt.Area, hunt.X, hunt.Map));
        var start = quests["Start"];
        Assert.Equal(("Major Cases", 10, 21, 30, "100001"), (start.Category, start.X, start.Y, start.Z, start.Map));
        Assert.Equal([new[] { 1L, 1 }], quests["Middle"].Needs);
        Assert.Null(quests["Middle"].X); // that objective is in another district
        var split = quests["Case"];
        Assert.Equal((4L, "Untold Cases", 20, true, "100002"), (split.Id, split.Category, split.Level, split.Any, split.Map));
        Assert.Equal([4L, 5, 6], split.Rows);
        Assert.Equal([5L, 6], split.Done);
        Assert.Equal([new[] { 1L, 3 }], split.Needs);
        Assert.Equal([new[] { 1L, 4 }], quests["After"].Needs);
        Assert.False(quests["Lost"].Known);
        Assert.Equal((2, "Mini Enigma", "Felix", 1), (quests["Maze"].Type, quests["Maze"].Category, quests["Maze"].Area, quests["Maze"].X));
    }

    [Fact]
    public void NamesSignsByTitleOrText()
    {
        var rows = Protobuf.Rows(Table([.. Number(1, 5), .. Number(7, 1), .. Number(8, 2)], [.. Number(1, 6), .. Number(8, 2)], Number(1, 7)));
        Assert.Equal(new Dictionary<string, string> { ["5"] = "Plaque", ["6"] = "First line" },
            Catalog.Gossip(rows, id => id switch { 1 => "Plaque", 2 => "First line\nSecond line", _ => null }));
    }

    // Logs

    [Fact]
    public void ReadsOnlyNewLogLines()
    {
        var file = Write("GameServer.log", "00:55:48.179 \u001b[92mINF\u001b[0m \u001b[90mWorld\u001b[0m ready\r\n00:55:49.001 \u001b[91mERR\u001b[0m World broke\r\nSystem.Exception: no\r\n   at Here()\r\n00:55:50.000 INF Client POST http://127.0.0.1:10020/heartbeat\r\n00:55:51.000 INF half");
        var log = new LogTail(file);
        var (lines, next) = log.Read(0);
        Assert.Equal([
            new LogLine(1, "00:55:48", "INF", "World ready"), new LogLine(2, "00:55:49", "ERR", "World broke"),
            new LogLine(3, "00:55:49", "ERR", "System.Exception: no"), new LogLine(4, "00:55:49", "ERR", "   at Here()")
        ], lines);
        Assert.Equal(4, next);

        File.AppendAllText(file, " done\r\n");
        Assert.Equal(new LogLine(5, "00:55:51", "INF", "half done"), Assert.Single(log.Read(next).Lines));
        Assert.Empty(log.Read(5).Lines);

        File.WriteAllText(file, "00:01:00.000 WRN new run\n"); // same file, started again
        Assert.Equal(new LogLine(6, "00:01:00", "WRN", "new run"), Assert.Single(log.Read(5).Lines));
    }

    [Fact]
    public void ReadsTheOtherLogFormatsAndDropsHeartbeats()
    {
        var log = new LogTail(Write("a.log", """
            info: Microsoft.AspNetCore.Hosting.Diagnostics[1]
                  Request starting HTTP/1.1 POST http://127.0.0.1:10020/heartbeat - -
            info: Microsoft.AspNetCore.Mvc.StatusCodeResult[1]
                  Executing StatusCodeResult, setting HTTP status code 200
            fail: Program[0]
                  It broke
            System.Exception: no
            LogHAL: Display: Platform
            [2026.12.31-00.55.48:123][  0]LogNet: Warning: slow

            """));
        Assert.Equal([
            new LogLine(1, null, "ERR", "Program[0] It broke"), new LogLine(2, null, "ERR", "System.Exception: no"),
            new LogLine(3, null, "INF", "LogHAL: Display: Platform"), new LogLine(4, "00:55:48", "WRN", "LogNet: Warning: slow")
        ], log.Read(0).Lines);
    }

    [Fact]
    public void KeepsTheAnswerSmallForAHugeLog()
    {
        var file = Write("big.log", string.Concat(Enumerable.Range(1, 100_000).Select(number => $"00:00:00.000 INF line {number}\n")));
        var (lines, next) = new LogTail(file).Read(0);
        Assert.Equal(2000, lines.Count);
        Assert.Equal("line 100000", lines[^1].Text);
        Assert.Equal(next, lines[^1].N);
    }

    // Backups

    [Fact]
    public void BackupAndRestoreBringBackTheSaveWithItsWal()
    {
        var save = Write(@"live\game_server.db", "old");
        Write(@"live\game_server.db-wal", "old wal");
        Write(@"live\game_server.db-shm", "old shm");
        var backups = new Backups(save, Path.Combine(_root, "backups"));
        var first = backups.Create();
        Assert.Equal(17, first.Bytes);

        File.WriteAllText(save, "new");
        File.WriteAllText(save + "-wal", "new wal");
        backups.Restore(first.Name);
        Assert.Equal("old", File.ReadAllText(save));
        Assert.Equal("old wal", File.ReadAllText(save + "-wal"));
        Assert.False(File.Exists(save + "-shm"));

        var second = Assert.Single(backups.List(), backup => backup.Name != first.Name);
        backups.Restore(second.Name);
        Assert.Equal("new", File.ReadAllText(save));
        Assert.Equal("new wal", File.ReadAllText(save + "-wal"));

        var live = backups.Create(file => File.WriteAllText(file, "vacuumed"));
        backups.Restore(live.Name);
        Assert.Equal("vacuumed", File.ReadAllText(save));
        Assert.Equal([save], Directory.GetFiles(Path.GetDirectoryName(save)!)); // no stale -wal or -shm
        Assert.Equal(5, backups.List().Count);
    }

    [Theory]
    [InlineData(@"..\outside")]
    [InlineData("../outside")]
    [InlineData(".")]
    [InlineData("")]
    [InlineData("missing")]
    public void RestoresOnlyListedNames(string name)
    {
        var save = Write(@"live\game_server.db", "live");
        Write(@"outside\game_server.db", "outside");
        Write(@"backups\2026-12-31_02-10-00\game_server.db", "good");
        Assert.Throws<RequestError>(() => new Backups(save, Path.Combine(_root, "backups")).Restore(name));
        Assert.Throws<RequestError>(() => new Backups(save, Path.Combine(_root, "backups")).Restore(Path.Combine(_root, "outside")));
        Assert.Equal("live", File.ReadAllText(save));
    }

    [Fact]
    public void DoesNotTouchASaveThatIsInUse()
    {
        var save = Write(@"live\game_server.db", "live");
        Write(@"backups\2026-12-31_02-10-00\game_server.db", "good");
        var backups = new Backups(save, Path.Combine(_root, "backups"));
        using (new FileStream(save, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite))
        {
            Assert.Throws<UserError>(() => backups.Create());
            Assert.Throws<UserError>(() => backups.Restore("2026-12-31_02-10-00"));
        }
        Assert.Equal("live", File.ReadAllText(save));
        Assert.Single(backups.List());
        Assert.Single(Directory.GetDirectories(Path.Combine(_root, "backups")));
    }

    // Requests

    [Theory]
    [InlineData("GET", "127.0.0.1:10939", null, null, true)]
    [InlineData("GET", "localhost:10939", null, null, true)]
    [InlineData("GET", "evil.example:10939", null, null, false)]
    [InlineData("GET", "127.0.0.1", null, null, false)]
    [InlineData("GET", null, null, null, false)]
    [InlineData("POST", "127.0.0.1:10939", "http://127.0.0.1:10939", "application/json; charset=utf-8", true)]
    [InlineData("POST", "127.0.0.1:10939", "http://evil.example", "application/json", false)]
    [InlineData("POST", "127.0.0.1:10939", "http://127.0.0.1:3000", "application/json", false)]
    [InlineData("POST", "127.0.0.1:10939", "null", "application/json", false)]
    [InlineData("POST", "127.0.0.1:10939", null, "application/json", false)]
    [InlineData("POST", "127.0.0.1:10939", "http://127.0.0.1:10939", "text/plain", false)]
    [InlineData("POST", "127.0.0.1:10939", "http://127.0.0.1:10939", null, false)]
    public void AcceptsOnlyTheControlPage(string method, string? host, string? origin, string? type, bool accepted) =>
        Assert.Equal(accepted, UiServer.Refusal(Port, method, host, origin, type) is null);

    [Theory]
    [InlineData("/", "index.html")]
    [InlineData("/fonts/a.woff2", @"fonts\a.woff2")]
    [InlineData("/../secret.txt", null)]
    [InlineData("/..\\secret.txt", null)]
    [InlineData("/fonts/../../secret.txt", null)]
    [InlineData("/../ui-other/index.html", null)]
    [InlineData("/C:/Windows/win.ini", null)]
    [InlineData("//localhost/c$/a.txt", null)]
    [InlineData("/index.html::$DATA", null)]
    [InlineData("/notes.env", null)]
    [InlineData("/fonts", null)]
    public void ServesOnlyFilesOfThePage(string path, string? expected)
    {
        foreach (var name in new[] { @"ui\index.html", @"ui\fonts\a.woff2", @"ui\notes.env", @"ui-other\index.html", "secret.txt" }) Write(name, name);
        var root = Path.Combine(_root, "ui");
        Assert.Equal(expected is null ? null : Path.Combine(root, expected), UiServer.StaticFile(root, path));
        if (expected is null) Assert.Null(UiServer.StaticFile(root, "/C:" + Path.Combine(_root, "secret.txt")[2..]));
    }

    [Fact]
    public async Task AnswersOverHttp()
    {
        Write(@"client\Some Folder\Example\Binaries\Win64\ExampleClient-Win64-Shipping.exe", "");
        Write("secret.txt", "secret");
        Write(@"ui\index.html", "<h1>page</h1>");
        Write(@"lunaria\game_server.db", "save");
        Write(@"logs\GameServer.log", "00:00:01.000 INF hello\n");
        Write("build.cmd", "@if exist broken.txt (echo A.cs: error CS1: broken& exit /b 1) else echo %1 %~nx2");
        using var server = new UiServer(new Settings(Write(".env", "CLIENT_DIR=client\nPROFILES_DIR=profiles\nLUNARIA_DIR=lunaria\nDOTNET=build.cmd\n")), Port, Path.Combine(_root, "ui"));
        Assert.False(server.AlreadyOpen());
        server.Start();
        Assert.True(server.AlreadyOpen());
        using var http = new HttpClient { BaseAddress = new Uri(server.Url) };

        Assert.Equal("<h1>page</h1>", await http.GetStringAsync("/"));
        Assert.False((await http.GetAsync("/%2e%2e%5csecret.txt")).IsSuccessStatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await http.GetAsync("/missing.js")).StatusCode);
        Assert.DoesNotContain("page", await Raw("GET / HTTP/1.1\r\nHost: evil.example:10939\r\nConnection: close\r\n\r\n"));
        Assert.DoesNotContain("secret", (await Raw("GET /../secret.txt HTTP/1.1\r\nHost: 127.0.0.1:10939\r\nConnection: close\r\n\r\n")).Split("\r\n\r\n")[^1]);

        var state = JsonNode.Parse(await http.GetStringAsync("/api/state"))!;
        Assert.Equal("stopped", (string?)state["phase"]);
        Assert.Equal(3, state["servers"]!.AsArray().Count);
        Assert.Equal("hello", (string?)JsonNode.Parse(await http.GetStringAsync("/api/logs?source=GameServer&after=0"))!["lines"]![0]!["text"]);
        Assert.Equal(HttpStatusCode.BadRequest, (await http.GetAsync("/api/logs?source=../secret")).StatusCode);

        Assert.Equal(HttpStatusCode.Forbidden, (await Post("/api/backups", "{}", "http://evil.example")).StatusCode);
        Assert.False(Directory.Exists(Path.Combine(_root, "data")));
        Assert.Equal(HttpStatusCode.BadRequest, (await Post("/api/backups/restore", "{", null)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await Post("/api/backups/restore", """{"name":"../.."}""", null)).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await Post("/api/items", """{"items":[]}""", null)).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await Post("/api/stop", "{}", null)).StatusCode);
        foreach (var path in new[] { "collectables", "missions" }) Assert.Equal(HttpStatusCode.Conflict, (await http.GetAsync($"/api/{path}")).StatusCode);
        foreach (var path in new[] { "collectables/collect", "travel" }) Assert.Equal(HttpStatusCode.Conflict, (await Post($"/api/{path}", "{}", null)).StatusCode);

        var made = JsonNode.Parse(await (await Post("/api/backups", "{}", null)).Content.ReadAsStringAsync())!;
        File.WriteAllText(Path.Combine(_root, "lunaria", "game_server.db"), "changed");
        Assert.Equal(HttpStatusCode.OK, (await Post("/api/backups/restore", $$"""{"name":"{{made["name"]}}"}""", null)).StatusCode);
        Assert.Equal("save", File.ReadAllText(Path.Combine(_root, "lunaria", "game_server.db")));

        Assert.Equal(HttpStatusCode.OK, (await Post("/api/rebuild", "{}", null)).StatusCode);
        Assert.Equal(["build Lunaria.QueryGateway", "build Lunaria.SdkServer", "build Lunaria.GameServer"], File.ReadAllLines(Path.Combine(_root, "logs", "build.log")));
        Write(@"lunaria\broken.txt", "");
        var failed = await Post("/api/rebuild", "{}", null);
        Assert.Equal(HttpStatusCode.Conflict, failed.StatusCode);
        Assert.Contains("A.cs: error CS1: broken", await failed.Content.ReadAsStringAsync());

        using (Session.Lock(new Settings(Path.Combine(_root, ".env"))))
            foreach (var path in new[] { "backups", "rebuild" }) Assert.Equal(HttpStatusCode.Conflict, (await Post($"/api/{path}", "{}", null)).StatusCode);

        async Task<HttpResponseMessage> Post(string path, string body, string? origin)
        {
            var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = new StringContent(body, new MediaTypeHeaderValue("application/json")) };
            request.Headers.Add("Origin", origin ?? server.Url.TrimEnd('/'));
            return await http.SendAsync(request);
        }
    }

    private static async Task<string> Raw(string request)
    {
        using var client = new TcpClient("127.0.0.1", Port);
        await client.GetStream().WriteAsync(Encoding.ASCII.GetBytes(request));
        using var reader = new StreamReader(client.GetStream());
        return await reader.ReadToEndAsync();
    }
}
