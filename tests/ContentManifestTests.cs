using System.Security.Cryptography;
using System.Text.Json.Nodes;
using Xunit;

namespace SilverLauncher.Tests;

public sealed class ContentManifestTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("silver-launcher-").FullName;

    [Fact]
    public void HashesComeFromTheOfficialListAndThenFromTheClientLog()
    {
        const string saved = "client/Game/Saved";
        Put(".env", "CLIENT_DIR=client\nLUNARIA_DIR=lunaria\nMANIFEST=data/manifest.json\nPAK_KEYS=keys.json\n");
        Put("client/Game/Binaries/Win64/TestClient-Win64-Shipping.exe", "");
        Put($"{saved}/BasePakState/basepaks.txt", "BaseVersion: 1.0.1.2\n");
        foreach (var name in new[] { "listed", "logged", "changed" })
            Put($"{saved}/PersistentDownloadDir/Paks/Normal-001/{name}.utoc", name);
        Put("keys.json", """{ "mainKey": "0x00", "dynamicKeys": [] }""");
        Put("lunaria/assets/pak-keys.json", """{ "keys": {} }""");
        Put("lunaria/assets/queryversionres.json", new JsonObject {
            ["Data"] = new JsonArray(new JsonObject {
                ["ver"] = "1.0.1.2",
                ["fileinfo"] = new JsonArray(Official("listed", "listed"), Official("logged", "logged"), Official("changed", "other content"))
            })
        }.ToJsonString());
        Put("client.log", "Paks/Normal-001/logged.utoc size=6 -> 00000000000000aa\n");
        var settings = new Settings(Path.Combine(_root, ".env"));

        ContentManifest.Write(settings, "http://127.0.0.1/", []);
        var own = Hashes(settings);
        Assert.Equal("0ff1c1a10ff1c1a1", own["listed.utoc"]);
        Assert.Equal("0ff1c1a10ff1c1a1", own["logged.utoc"]);
        Assert.NotEqual("0ff1c1a10ff1c1a1", own["changed.utoc"]);

        ContentManifest.Write(settings, "http://127.0.0.1/", [Path.Combine(_root, "client.log")]);
        Assert.Equal("00000000000000aa", Hashes(settings)["logged.utoc"]);
    }

    private static JsonNode Official(string name, string content) => new JsonObject {
        ["filename"] = $"{name}.utoc",
        ["full_md5"] = Convert.ToHexStringLower(MD5.HashData(System.Text.Encoding.UTF8.GetBytes(content))),
        ["hash"] = "0ff1c1a10ff1c1a1"
    };

    private static Dictionary<string, string> Hashes(Settings settings) =>
        JsonNode.Parse(File.ReadAllText(settings.Manifest))!["Data"]![0]!["fileinfo"]!.AsArray()
            .ToDictionary(file => (string)file!["filename"]!, file => (string)file!["hash"]!);

    private void Put(string name, string text)
    {
        var file = Path.Combine(_root, name);
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, text);
    }

    public void Dispose() => Directory.Delete(_root, recursive: true);
}
