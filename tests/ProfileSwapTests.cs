using Xunit;

namespace SilverLauncher.Tests;

public sealed class ProfileSwapTests : IDisposable
{
    private static readonly string[] DataFolders = ["LocalCache", @"HeSDKGlobal\Data", "webcache_1"];
    private const string Pak = @"PersistentDownloadDir\Paks\a\x.pak";
    private const string Version = @"Version\Version.txt";

    private readonly string _root = Directory.CreateTempSubdirectory("profile-swap-").FullName;
    private readonly ProfileSwap _swap;

    private string Saved(string name) => Path.Combine(_root, "Saved", name);
    private string Profile(string name) => Path.Combine(_root, "profiles", name);

    public ProfileSwapTests()
    {
        _swap = new ProfileSwap(Saved(""), Profile("")) { MoveAttempts = 1 };
        WriteData("main");
        Write(Saved(Pak), "main pak");
        Write(Saved(Version), "21");
        Write(Saved("settings.ini"), "shared");
    }

    public void Dispose() => Directory.Delete(_root, recursive: true);

    [Fact]
    public void EachSideKeepsItsOwnData()
    {
        _swap.RestoreMain();
        AssertData("main");
        _swap.EnterServer();
        AssertData(null);
        WriteData("server");
        Write(Saved(@"webcache_2\id.txt"), "server");
        _swap.RestoreMain();
        AssertData("main");
        Assert.False(Directory.Exists(Saved("webcache_2")));
        _swap.EnterServer();
        AssertData("server");
        _swap.RestoreMain();
        _swap.RestoreMain();
        AssertData("main");
        Assert.Equal("shared", File.ReadAllText(Saved("settings.ini")));
    }

    [Fact]
    public void MainContentSurvivesDeletesAndReplacements()
    {
        for (var round = 0; round < 2; round++)
        {
            _swap.EnterServer();
            Assert.Equal("main pak", File.ReadAllText(Saved(Pak)));
            Assert.Equal("21", File.ReadAllText(Saved(Version)));
            File.Delete(Saved(Pak));
            File.WriteAllText(Saved(Pak), "other");
            File.WriteAllText(Saved(Version), "16");
            _swap.RestoreMain();
            Assert.Equal("main pak", File.ReadAllText(Saved(Pak)));
            Assert.Equal("21", File.ReadAllText(Saved(Version)));
        }
    }

    [Fact]
    public void CrashWhileParkingMain()
    {
        Directory.CreateDirectory(Profile("main"));
        Directory.Move(Saved("LocalCache"), Profile(@"main\LocalCache"));
        _swap.RestoreMain();
        AssertData("main");
    }

    [Fact]
    public void CrashWhileLoadingServer()
    {
        EnterWithServerData();
        Directory.Move(Saved("LocalCache"), Profile(@"server\LocalCache"));
        _swap.RestoreMain();
        AssertData("main");
        _swap.EnterServer();
        AssertData("server");
    }

    [Fact]
    public void CrashWhileRestoringMain()
    {
        EnterWithServerData();
        foreach (var name in new[] { "LocalCache", @"HeSDKGlobal\Data", "webcache_1", "PersistentDownloadDir", "Version" })
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Profile(@$"server\{name}"))!);
            Directory.Move(Saved(name), Profile(@$"server\{name}"));
        }
        File.Delete(Profile("server-active"));
        Directory.Move(Profile(@"main\LocalCache"), Saved("LocalCache"));
        _swap.RestoreMain();
        AssertData("main");
        Assert.Equal("main pak", File.ReadAllText(Saved(Pak)));
    }

    [Fact]
    public void AFileInUseStopsTheSwapWithoutLoss()
    {
        using (File.Open(Saved(@"HeSDKGlobal\Data\id.txt"), FileMode.Open, FileAccess.Read, FileShare.None))
            Assert.ThrowsAny<Exception>(_swap.EnterServer);
        _swap.RestoreMain();
        AssertData("main");
        Assert.Equal("main pak", File.ReadAllText(Saved(Pak)));
    }

    private void EnterWithServerData()
    {
        _swap.EnterServer();
        WriteData("server");
    }

    private void WriteData(string text)
    {
        foreach (var name in DataFolders) Write(Saved(Path.Combine(name, "id.txt")), text);
    }

    private void AssertData(string? expected)
    {
        foreach (var file in DataFolders.Select(name => Saved(Path.Combine(name, "id.txt"))))
            Assert.Equal(expected, File.Exists(file) ? File.ReadAllText(file) : null);
    }

    private static void Write(string file, string text)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, text);
    }
}
