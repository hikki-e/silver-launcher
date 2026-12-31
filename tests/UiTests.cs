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
        using var server = new UiServer(new Settings(Write(".env", "CLIENT_DIR=client\nPROFILES_DIR=profiles\nLUNARIA_DIR=lunaria\n")), Port, Path.Combine(_root, "ui"));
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

        var made = JsonNode.Parse(await (await Post("/api/backups", "{}", null)).Content.ReadAsStringAsync())!;
        File.WriteAllText(Path.Combine(_root, "lunaria", "game_server.db"), "changed");
        Assert.Equal(HttpStatusCode.OK, (await Post("/api/backups/restore", $$"""{"name":"{{made["name"]}}"}""", null)).StatusCode);
        Assert.Equal("save", File.ReadAllText(Path.Combine(_root, "lunaria", "game_server.db")));
        using (Session.Lock(new Settings(Path.Combine(_root, ".env"))))
            Assert.Equal(HttpStatusCode.Conflict, (await Post("/api/backups", "{}", null)).StatusCode);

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
