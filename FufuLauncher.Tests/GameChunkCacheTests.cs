using FufuLauncher.Services.GameServer;
using Xunit;

namespace FufuLauncher.Tests;

public sealed class GameChunkCacheTests : IDisposable
{
    private const string Game = "f1fa53f325db3392_775b27da9ea2be0dc1b36e745f319033";
    private const string Voice = "84a647d4f00bcee8_278626d94ea5fbafc6c4780000d5f887";
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("FufuChunkTests-");
    private string Cache => Path.Combine(_root.FullName, "chunk");

    [Fact]
    public void CompletionTracksCurrentFilesWithoutWritingStatus()
    {
        var blocks = new Dictionary<string, long> { [Game] = 1, [Voice] = 2 };
        Assert.False(GameChunkCache.HasFiles(Cache));
        Assert.False(GameChunkCache.HasAllBlocks(Cache, blocks));
        Assert.False(Directory.Exists(Cache));
        Directory.CreateDirectory(Cache);
        File.WriteAllText(Path.Combine(Cache, Game), "a");
        string voice = Path.Combine(Cache, Voice);
        File.WriteAllText(voice, "b");
        Assert.False(GameChunkCache.HasAllBlocks(Cache, blocks));
        File.AppendAllText(voice, "c");
        Assert.True(GameChunkCache.HasAllBlocks(Cache, blocks));
        Assert.Equal(2, Directory.GetFiles(Cache).Length);
        File.Delete(voice);
        Assert.False(GameChunkCache.HasAllBlocks(Cache, blocks));
        Assert.False(GameChunkCache.HasAllBlocks(Cache, new Dictionary<string, long>()));
    }

    [Fact]
    public void AutomaticCleanupOnlyRemovesUsedBlocks()
    {
        Directory.CreateDirectory(Cache);
        File.WriteAllText(Path.Combine(Cache, Game), "a");
        File.WriteAllText(Path.Combine(Cache, Voice), "b");
        GameChunkCache.DeleteUsed(Cache, [Game]);
        Assert.Equal(Voice, Path.GetFileName(Assert.Single(Directory.GetFiles(Cache))));
    }

    [Fact]
    public void ManualCleanupKeepsDatabasesNewOrChangedFilesAndUnrelatedData()
    {
        string db = Directory.CreateDirectory(Path.Combine(Cache, "8xfMve0uwQ_10017_db")).FullName;
        string[] keep = ["CURRENT", "8xfMve0uwQ_10017", "test.tmp", Game + ".tmp",
            Path.Combine(db, "000001.ldb"), Path.Combine(db, Game)];
        foreach (string name in keep) File.WriteAllText(Path.Combine(Cache, name), "keep");
        Assert.False(GameChunkCache.HasFiles(Cache));
        string temp = Path.Combine(Cache, $"{Game}.fufu-{Guid.NewGuid():N}.tmp");
        File.WriteAllText(temp, "partial");
        File.WriteAllText(Path.Combine(Cache, Game), "bad");
        var entries = GameChunkCache.Inspect(Cache);
        Assert.Equal(2, entries.Count);
        File.WriteAllText(Path.Combine(Cache, Voice), "new");
        File.AppendAllText(temp, "in use");
        Assert.Equal(1, GameChunkCache.Clear(Cache, entries));
        Assert.False(File.Exists(Path.Combine(Cache, Game)));
        Assert.True(File.Exists(temp));
        Assert.True(File.Exists(Path.Combine(Cache, Voice)));
        foreach (string name in keep) Assert.Equal("keep", File.ReadAllText(Path.Combine(Cache, name)));
    }

    [Fact]
    public void CleanupIncludesBothOfficialCachesAndSkipsLockedFiles()
    {
        string patches = Directory.CreateDirectory(Path.Combine(_root.FullName, "ldiff")).FullName;
        string legacy = Directory.CreateDirectory(Path.Combine(_root.FullName, "chunks")).FullName;
        Directory.CreateDirectory(Cache);
        File.WriteAllText(Path.Combine(patches, Game), "patch");
        File.WriteAllText(Path.Combine(Cache, Voice), "chunk");
        File.WriteAllText(Path.Combine(legacy, Voice), "legacy");
        File.WriteAllText(Path.Combine(patches, "settings.db"), "metadata");

        var caches = GameChunkCache.InspectGame(_root.FullName);
        Assert.Equal(2, caches.Count);
        Assert.Equal(10, caches.Values.SelectMany(entries => entries).Sum(file => file.Size));
        using (File.Open(Path.Combine(patches, Game), FileMode.Open, FileAccess.Read, FileShare.None))
        {
            int skipped = caches.Sum(pair => GameChunkCache.Clear(pair.Key, pair.Value));
            Assert.Equal(1, skipped);
            Assert.True(File.Exists(Path.Combine(patches, Game)));
            Assert.False(File.Exists(Path.Combine(Cache, Voice)));
        }
        Assert.Equal(0, GameChunkCache.Clear(patches, caches[patches]));
        Assert.Empty(GameChunkCache.InspectGame(_root.FullName));
        Assert.True(File.Exists(Path.Combine(legacy, Voice)));
        Assert.True(File.Exists(Path.Combine(patches, "settings.db")));
    }

    [Fact]
    public void ConfirmationDoesNotAuthorizeAReplacementWithTheSameSize()
    {
        Directory.CreateDirectory(Cache);
        string path = Path.Combine(Cache, Game);
        File.WriteAllText(path, "old");
        var entries = GameChunkCache.Inspect(Cache);
        File.WriteAllText(path, "new");
        File.SetLastWriteTimeUtc(path, entries[0].LastWriteUtc.AddMinutes(1));
        Assert.Equal(1, GameChunkCache.Clear(Cache, entries));
        Assert.Equal("new", File.ReadAllText(path));
    }

    [Fact]
    public void RefusesNamesOutsideTheSharedBlockNamespace()
    {
        foreach (string name in new[] { "../" + Game, Game + ":stream", "chunk.db", "foo", Game[1..], "Z" + Game[1..] })
        {
            Assert.Throws<InvalidDataException>(() => GameChunkCache.BlockPath(Cache, name));
            Assert.Throws<InvalidDataException>(() => GameChunkCache.Clear(Cache, [new(name, 0, DateTime.UtcNow)]));
        }
    }

    public void Dispose() => _root.Delete(recursive: true);
}
