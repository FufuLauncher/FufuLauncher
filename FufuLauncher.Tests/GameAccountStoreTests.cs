using System.Text.Json;
using FufuLauncher.Models;
using FufuLauncher.Services;
using Xunit;

namespace FufuLauncher.Tests;

public sealed class GameAccountStoreTests : IDisposable
{
    private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("FufuLauncher-accounts-");
    private string Cn => Path.Combine(_directory.FullName, "game_accounts.json");
    private string Os => Path.Combine(_directory.FullName, "game_accounts_os.json");
    private GameAccountStore Store => new(Cn);

    private static GameAccountData Row(string server, string sdk) =>
        new() { Id = Guid.NewGuid(), ServerType = server, SdkData = sdk, Name = sdk };

    private static void Write(string path, params GameAccountData[] rows) =>
        File.WriteAllText(path, JsonSerializer.Serialize(rows));

    private static GameAccountData[] Read(string path) =>
        JsonSerializer.Deserialize<GameAccountData[]>(File.ReadAllText(path))!;

    [Theory]
    [InlineData("os_123", null, "os")]
    [InlineData("OS_123", " ", "os")]
    [InlineData("cn_123", null, "cn")]
    [InlineData("123", "OS", "os")]
    [InlineData("123", null, "cn")]
    public void LegacyAccountUsesItsOwnIdWhenRegionMissing(string id, string? server, string expected)
    {
        var account = JsonSerializer.Deserialize<AccountEntry>(JsonSerializer.Serialize(new { Id = id, ServerType = server }));
        Assert.Equal(expected, account!.ServerType);
    }

    [Theory]
    [InlineData("CN", true, "cn")]
    [InlineData(" os ", false, "os")]
    [InlineData(null, true, "os")]
    [InlineData("", false, "cn")]
    [InlineData("unknown", true, "os")]
    public void ExplicitServerOrDetectedInstallationReadsOnlyTheMatchingSlot(string? configured, bool installedOs, string expected)
    {
        var reads = new List<string>();
        var result = GameAccountRegistry.Select(configured, installedOs, server =>
        {
            reads.Add(server);
            return (true, System.Text.Encoding.UTF8.GetBytes(server + "\0ignored"));
        });
        Assert.Equal(expected, Assert.Single(reads));
        Assert.Equal((expected, expected), result);
    }

    [Fact]
    public void UnknownInstallationUsesOnlyAnUnambiguousLogin()
    {
        Assert.Throws<InvalidOperationException>(() =>
            GameAccountRegistry.Select(null, null, _ => (true, [65])));
        Assert.Equal(("B", "os"), GameAccountRegistry.Select(null, null,
            server => (true, server == "cn" ? [0] : [66])));
        Assert.Null(GameAccountRegistry.Select(null, true, server => (true, server == "cn" ? [65] : null)).Sdk);
    }

    [Fact]
    public async Task RegionScopesIdenticalIdsAndSdkDuringEditAndDelete()
    {
        var cn = Row("cn", "shared");
        var os = Row("os", "shared");
        os.Id = cn.Id;
        Write(Cn, cn);
        Write(Os, os);
        var originalCn = File.ReadAllBytes(Cn);
        Assert.Equal(2, (await Store.LoadAsync()).Count);
        await Store.UpdateAsync(os, a => a.Remark = "new");
        await Store.UpdateAsync(os, a => a.LastUsed = DateTime.Today);
        Assert.Equal("new", Assert.Single(Read(Os)).Remark);
        Assert.Equal(DateTime.Today, Assert.Single(Read(Os)).LastUsed);
        await Store.DeleteAsync(os);
        Assert.Empty(Read(Os));
        Assert.Equal(originalCn, File.ReadAllBytes(Cn));
    }

    [Theory]
    [InlineData("cn", "{")]
    [InlineData("os", "[null]")]
    [InlineData("cn", "")]
    [InlineData("os", "null")]
    [InlineData("os", "[{}]")]
    public async Task UnreadableFileBlocksOnlyItsOwnWrites(string broken, string json)
    {
        var path = broken == "cn" ? Cn : Os;
        File.WriteAllText(path, json);
        var other = Row(broken == "cn" ? "os" : "cn", "good");
        await Store.AddAsync(other);
        Assert.Equal(other.Id, Assert.Single(await Store.LoadAsync()).Id);
        await Assert.ThrowsAsync<JsonException>(() => Store.AddAsync(Row(broken, "bad")));
        await Store.UpdateAsync(other, row => row.Remark = "changed");
        await Store.DeleteAsync(other);
        Assert.Equal(json, File.ReadAllText(path));
    }

    [Fact]
    public async Task MigratesBothWaysAndPreservesLegacyFieldsAndFileDefaults()
    {
        File.WriteAllText(Cn, """
            [{"innerId":"00000000-0000-0000-0000-000000000123","mihoyoSDK":"old","mid":"legacy","lastUsed":null},
             {"SdkData":"global","ServerType":" OS "},{"SdkData":"legacyOS","Type":"Oversea"}]
            """);
        File.WriteAllText(Os, """[{"SdkData":"global2"},{"SdkData":"china","ServerType":"cn"}]""");
        var rows = await Store.LoadAsync();
        Assert.Equal(5, rows.Count);
        Assert.Equal(["old", "china"], Read(Cn).Select(a => a.SdkData));
        Assert.Equal(["global2", "global", "legacyOS"], Read(Os).Select(a => a.SdkData));
        var old = rows.Single(a => a.SdkData == "old");
        Assert.Equal("cn", old.ServerType);
        Assert.Equal(Guid.Parse("00000000-0000-0000-0000-000000000123"), old.Id);
        Assert.Equal("legacy", old.AdditionalFields!["mid"].GetString());
        Assert.Equal("os", rows.Single(a => a.SdkData == "global2").ServerType);
        var migrated = File.ReadAllBytes(Os);
        await Store.LoadAsync();
        Assert.Equal(migrated, File.ReadAllBytes(Os));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task FailureAtEitherMoveKeepsAllRowsAndRetryIsIdempotent(bool lockSource)
    {
        var cn = Row("cn", "cn");
        var migrating = Row("os", "moving");
        var existing = Row("os", "existing");
        existing.Id = migrating.Id;
        Write(Cn, cn, migrating);
        Write(Os, existing);
        var mixed = File.ReadAllBytes(Cn);
        using (File.Open(lockSource ? Cn : Os, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            var rows = await Store.LoadAsync();
            Assert.Equal(3, rows.Count);
            Assert.Equal(mixed, File.ReadAllBytes(Cn));
            Assert.Equal(lockSource ? 2 : 1, Read(Os).Length);
            var pending = rows.Single(a => a.SdkData == "moving");
            await Assert.ThrowsAsync<InvalidOperationException>(() => Store.DeleteAsync(pending));
            if (!lockSource)
            {
                await Store.UpdateAsync(cn, a => a.Remark = "safe");
                Assert.Contains(Read(Cn), a => a.Id == migrating.Id);
            }
            Assert.Empty(_directory.GetFiles("*.tmp"));
        }

        Assert.Equal(3, (await Store.LoadAsync()).Count);
        Assert.Equal("cn", Assert.Single(Read(Cn)).SdkData);
        Assert.Equal(["existing", "moving"], Read(Os).Select(a => a.SdkData));
        await Store.DeleteAsync(migrating);
        Assert.DoesNotContain(await Store.LoadAsync(), a => a.SdkData == "moving");
    }

    [Fact]
    public async Task LockedDestinationLeavesLegacyRowsInPlaceDuringUnrelatedChanges()
    {
        var cn = Row("cn", "cn");
        var moving = Row("os", "moving");
        Write(Cn, cn, moving);
        Write(Os, Row("os", "existing"));
        var original = File.ReadAllBytes(Os);

        using (File.Open(Os, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            var rows = await Store.LoadAsync();
            Assert.Equal(2, rows.Count);
            Assert.True(rows.Single(a => a.Id == moving.Id).MigrationPending);
            await Store.DeleteAsync(cn);
            Assert.Equal(moving.Id, Assert.Single(Read(Cn)).Id);
            await Assert.ThrowsAnyAsync<IOException>(() => Store.AddAsync(Row("os", "blocked")));
        }

        Assert.Equal(original, File.ReadAllBytes(Os));
        Assert.Equal(2, (await Store.LoadAsync()).Count);
        Assert.Empty(Read(Cn));
        Assert.Equal(2, Read(Os).Length);
    }

    [Fact]
    public async Task FailedSaveCannotTruncateOrDeleteLastRecord()
    {
        var os = Row("os", "os");
        Write(Os, os);
        var original = File.ReadAllBytes(Os);
        using (File.Open(Os, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            var failure = await Record.ExceptionAsync(() => Store.DeleteAsync(os));
            Assert.True(failure is IOException or UnauthorizedAccessException);
            Assert.Empty(_directory.GetFiles("*.tmp"));
        }
        Assert.Equal(original, File.ReadAllBytes(Os));
        Assert.False(File.Exists(Cn));
    }

    [Fact]
    public async Task RetryKeepsCanonicalCopyAfterRollbackDroppedTheTag()
    {
        var os = Row("os", "os");
        os.Remark = "current";
        Write(Os, os);
        File.WriteAllText(Cn, JsonSerializer.Serialize(new[] { new { os.Id, os.SdkData, Remark = "stale" } }));
        var row = Assert.Single(await Store.LoadAsync());
        Assert.Equal("os", row.ServerType);
        Assert.Equal("current", row.Remark);
        Assert.Empty(Read(Cn));
    }

    [Fact]
    public async Task OverlappingChangesReloadTheLatestFileAndPreserveUntouchedServer()
    {
        var jobs = Enumerable.Range(0, 6).Select(i => Store.AddAsync(Row("os", $"sdk-{i}")));
        await Task.WhenAll(jobs);
        Assert.Equal(6, Read(Os).Length);
        await Assert.ThrowsAsync<InvalidOperationException>(() => Store.AddAsync(Row("os", "sdk-2")));
        Assert.False(File.Exists(Cn));
    }

    public void Dispose() => _directory.Delete(recursive: true);
}
