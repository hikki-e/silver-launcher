using System.Diagnostics;
using System.IO.MemoryMappedFiles;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Xunit;

namespace SilverLauncher.Tests;

public sealed class ClientTests : IDisposable
{
    private const string Server = "http://127.0.0.1:10010/";
    private static readonly ClientInfo Info = ClientInfo.Load();
    private static readonly LaunchKeys Keys = new("ExampleKey0123456789ABCD", "ExampleIv0123456", "test");
    private static readonly string NewKey = new('K', Info.PublicKeys[0].Value.Length);

    private readonly string _root = Directory.CreateTempSubdirectory("client-").FullName;

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private static byte[] Exe(params string[] extra)
    {
        var exe = new byte[0x400];
        BitConverter.TryWriteBytes(exe.AsSpan(0x3C), 0x80);
        BitConverter.TryWriteBytes(exe.AsSpan(0x86), (ushort)1);
        var data = new List<byte> { 0, 0 };
        foreach (var key in Info.PublicKeys) data.AddRange((key.Utf16 ? Encoding.Unicode : Encoding.ASCII).GetBytes(key.Value + '\0'));
        foreach (var url in Info.Urls.Keys.Concat(extra)) data.AddRange(Encoding.ASCII.GetBytes(url + '\0'));
        BitConverter.TryWriteBytes(exe.AsSpan(0x98 + 12), 0x5000);
        BitConverter.TryWriteBytes(exe.AsSpan(0x98 + 16), data.Count);
        BitConverter.TryWriteBytes(exe.AsSpan(0x98 + 20), 0x400);
        return [.. exe, .. data];
    }

    [Fact]
    public void FindsEveryStringAndKeepsItsLength()
    {
        var patches = ClientPatcher.Find(Exe(), Info, Server, NewKey);
        Assert.Equal(16, patches.Length);
        Assert.Equal(0x5002, patches[0].Rva);
        Assert.All(patches, patch => Assert.Equal(patch.Original.Length, patch.Replacement.Length));
        Assert.StartsWith(Server + "collect\0", Encoding.ASCII.GetString(patches.Single(patch => patch.Name.EndsWith("/collect")).Replacement));
    }

    [Fact]
    public void RefusesAClientWithAMissingOrRepeatedString()
    {
        var url = Info.Urls.Keys.First();
        var without = Exe();
        without[without.AsSpan().IndexOf(Encoding.ASCII.GetBytes(url))] = (byte)'X';
        Assert.Throws<UserError>(() => ClientPatcher.Find(without, Info, Server, NewKey));
        Assert.Throws<UserError>(() => ClientPatcher.Find(Exe(url), Info, Server, NewKey));
    }

    [Fact]
    public void PatchesARunningProcessOnlyWhereTheOriginalIs()
    {
        var file = Path.Combine(Environment.SystemDirectory, "PING.EXE");
        var text = "This program cannot be run in DOS mode"u8.ToArray();
        var patch = new Patch("text", text, [.. Enumerable.Repeat((byte)'x', text.Length)], File.ReadAllBytes(file).AsSpan().IndexOf(text));
        using var ping = Process.Start(new ProcessStartInfo(file, "-n 30 127.0.0.1") { CreateNoWindow = true, RedirectStandardOutput = true })!;
        try
        {
            Thread.Sleep(500);
            Assert.False(ClientPatcher.IsApplied(ping, [patch]));
            ClientPatcher.Apply(ping, [patch]);
            Assert.True(ClientPatcher.IsApplied(ping, [patch]));
            Assert.Throws<UserError>(() => ClientPatcher.Apply(ping, [patch]));
        }
        finally { ping.Kill(); }
    }

    [Fact]
    public void LaunchDataCanBeReadBackLikeTheClientDoes()
    {
        var (section, argument) = LaunchData.Create(Keys, FakeInstall());
        using (section)
        using (var opened = MemoryMappedFile.OpenExisting(Decrypt(argument)))
        using (var reader = new StreamReader(opened.CreateViewStream()))
        {
            var data = JsonNode.Parse(Decrypt(reader.ReadToEnd().TrimEnd('\0')))!;
            Assert.Equal("abc", (string?)data["DeviceUDID"]);
            Assert.EndsWith("|" + Convert.ToBase64String(Encoding.ASCII.GetBytes(Keys.Key)), (string?)data["Ticket"]);
            Assert.StartsWith(_root, (string?)data["InstallDir"]);
        }
    }

    [Fact]
    public void FindsTheLaunchKeyByItsFingerprint()
    {
        static string Hash(string text) => Convert.ToHexString(SHA256.HashData(Encoding.ASCII.GetBytes(text)));
        var info = new LaunchInfo(Hash(Keys.Key), Hash(Keys.Iv), Keys.Env);

        Assert.Equal(Keys, LaunchKeys.Find(Encoding.ASCII.GetBytes($"\0AnotherText0123456789XYZ\0{Keys.Iv}\0\0{Keys.Key}"), info));
        Assert.Throws<UserError>(() => LaunchKeys.Find(Encoding.ASCII.GetBytes($"\0{Keys.Iv}\0x{Keys.Key}\0"), info));
    }

    [Fact]
    public void RemovesOnlyItsOwnPak()
    {
        var settings = FakeInstall();
        Assert.Equal("Example", settings.ProjectName);
        var file = Path.Combine(settings.ProjectDir, "Content", "Paks", "pakchunk0-Project-WindowsClient_P.pak");
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);

        File.WriteAllText(file, "official");
        new ConfigPak(settings, Server).Remove();
        Assert.True(File.Exists(file));
        Assert.Throws<UserError>(() => new ConfigPak(settings, Server).Install("1"));

        File.WriteAllText(file, $"Url=\"{Server}query_client_url\"");
        new ConfigPak(settings, Server).Remove();
        Assert.False(File.Exists(file));
    }

    private Settings FakeInstall()
    {
        var binaries = Directory.CreateDirectory(Path.Combine(_root, "client", "Some Folder", "Example", "Binaries", "Win64"));
        File.WriteAllText(Path.Combine(binaries.FullName, "ExampleClient-Win64-Shipping.exe"), "");
        var env = Path.Combine(_root, ".env");
        File.WriteAllText(env, "# ignored\nCLIENT_DIR=client\nDEVICE_UDID=abc\n");
        return new Settings(env);
    }

    private static string Decrypt(string text)
    {
        using var aes = Aes.Create();
        aes.Key = Encoding.ASCII.GetBytes(Keys.Key);
        return Encoding.UTF8.GetString(aes.DecryptCbc(Convert.FromBase64String(text), Encoding.ASCII.GetBytes(Keys.Iv)));
    }
}
