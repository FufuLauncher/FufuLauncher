using FufuLauncher.Data.Repositories;
using FufuLauncher.Helpers;
using FufuLauncher.Models.Genshin;
using Microsoft.Data.Sqlite;
using Xunit;

namespace FufuLauncher.Tests;

public sealed class TravelersDiaryRepositoryTests : IDisposable
{
    private const string Account = "cn_123";
    private const string Region = "cn_gf01";
    private const string Uid = "100000001";
    private static readonly DateOnly December = new(2025, 12, 1);
    private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("FufuLauncher-diary-");
    private string DatabasePath => Path.Combine(_directory.FullName, "data", "travelers_diary.db");
    private TravelersDiaryRepository Store => new(DatabasePath);

    [Fact]
    public void SameRepositoryRecoversAfterTemporaryInitializationFailure()
    {
        var store = Store;
        var folder = Path.GetDirectoryName(DatabasePath)!;
        File.WriteAllText(folder, string.Empty);
        try
        {
            Assert.ThrowsAny<IOException>(() => store.GetSummaries(Account, Region, Uid));
        }
        finally
        {
            File.Delete(folder);
        }

        Assert.Empty(store.GetSummaries(Account, Region, Uid));
        store.Save(Account, new TravelersDiaryMonth(Summary()));
        Assert.Equal(December, Assert.Single(store.GetSummaries(Account, Region, Uid)).Period);
    }

    [Fact]
    public void ConcurrentFirstWritesPreserveEveryMonth()
    {
        var store = Store;
        Parallel.For(9, 13, month =>
        {
            var summary = Summary();
            summary.DataMonth = month;
            store.Save(Account, new TravelersDiaryMonth(summary));
        });

        Assert.Equal([12, 11, 10, 9], store.GetSummaries(Account, Region, Uid).Select(item => item.DataMonth));
    }

    [Fact]
    public void ReopeningKeepsMonthsAcrossYearsAndPreservesRepeatedAwards()
    {
        var store = Store;
        store.Save(Account, new TravelersDiaryMonth(Summary(), [Entry(15), Entry(15)], [Entry(4_000_000_000)]));
        var older = Summary();
        older.Date = "2025-01-20";
        store.Save(Account, new TravelersDiaryMonth(older));
        var january = Summary();
        january.DataMonth = 1;
        store.Save(Account, new TravelersDiaryMonth(january));

        var reopened = Store;
        var periods = reopened.GetSummaries(Account, Region, Uid).Select(s => s.Period);
        Assert.Equal([new DateOnly(2026, 1, 1), December, new DateOnly(2024, 12, 1)], periods);
        var saved = reopened.GetMonth(Account, Region, Uid, December)!;
        Assert.Equal([15L, 15L], saved.Primogems!.Select(entry => entry.Num));
        var mora = Assert.Single(saved.Mora!);
        Assert.Equal(4_000_000_000L, mora.Num);
        Assert.Equal("2025-12-31 12:00:00", mora.Time);
        Assert.Equal("Event", mora.Action);
    }

    [Theory]
    [InlineData("cn_456", Region, Uid)]
    [InlineData(Account, "cn_qd01", Uid)]
    [InlineData(Account, Region, "100000002")]
    public void IsolatesAccountsRegionsAndRoles(string account, string region, string uid)
    {
        var store = Store;
        store.Save(Account, new TravelersDiaryMonth(Summary()));

        Assert.Empty(store.GetSummaries(account, region, uid));
        Assert.Null(store.GetMonth(account, region, uid, December));
    }

    [Fact]
    public void EmptyDownloadedListsAreDifferentFromMissingDetails()
    {
        var summary = Summary(0, 0);
        Store.Save(Account, new TravelersDiaryMonth(summary));
        var missing = Store.GetMonth(Account, Region, Uid, December)!;
        Assert.Null(missing.Primogems);
        Assert.Null(missing.Mora);

        Store.Save(Account, new TravelersDiaryMonth(summary, [], []));
        var downloaded = Store.GetMonth(Account, Region, Uid, December)!;
        Assert.Empty(downloaded.Primogems!);
        Assert.Empty(downloaded.Mora!);
    }

    [Theory]
    [InlineData(31L, 4_000_000_000L)]
    [InlineData(30L, 4_000_000_001L)]
    public void SummaryRefreshRetainsDetailsOnlyWhileBothTotalsMatch(long primogems, long mora)
    {
        var store = Store;
        store.Save(Account, new TravelersDiaryMonth(Summary(), [Entry(30)], [Entry(4_000_000_000)]));
        var fresh = Summary();
        fresh.Date = "2026-01-21";
        store.Save(Account, new TravelersDiaryMonth(fresh));
        var saved = store.GetMonth(Account, Region, Uid, December)!;
        Assert.Equal(fresh.Date, saved.Summary.Date);
        Assert.Single(saved.Primogems!);
        Assert.Single(saved.Mora!);

        store.Save(Account, new TravelersDiaryMonth(Summary(primogems, mora)));
        var updated = store.GetMonth(Account, Region, Uid, December)!;
        Assert.Null(updated.Primogems);
        Assert.Null(updated.Mora);
        Assert.Single(store.GetSummaries(Account, Region, Uid));
    }

    [Fact]
    public void IncompleteDetailsCannotReplaceTheLastCompleteMonth()
    {
        var store = Store;
        store.Save(Account, new TravelersDiaryMonth(Summary(30, 50), [Entry(30)], [Entry(50)]));
        var next = Summary(35, 60);
        Assert.Throws<InvalidDataException>(() =>
            store.Save(Account, new TravelersDiaryMonth(next, [Entry(35)])));
        Assert.Throws<InvalidDataException>(() =>
            store.Save(Account, new TravelersDiaryMonth(next, [Entry(35)], [Entry(59)])));

        var saved = store.GetMonth(Account, Region, Uid, December)!;
        Assert.Equal(30, saved.Summary.MonthData.CurrentPrimogems);
        Assert.Equal(30, Assert.Single(saved.Primogems!).Num);
        Assert.Equal(50, Assert.Single(saved.Mora!).Num);

        store.Save(Account, new TravelersDiaryMonth(next, [Entry(35)], [Entry(60)]));
        var updated = store.GetMonth(Account, Region, Uid, December)!;
        Assert.Equal(35, Assert.Single(updated.Primogems!).Num);
        Assert.Equal(60, Assert.Single(updated.Mora!).Num);
    }

    private static TravelersDiarySummary Summary(long primogems = 30, long mora = 4_000_000_000) => new()
    {
        Uid = 100000001,
        AccountId = 123,
        Region = Region,
        Date = "2026-01-20",
        Month = 1,
        DataMonth = 12,
        MonthData = new MonthData { CurrentPrimogems = primogems, CurrentMora = mora }
    };

    private static TravelersDiaryEntry Entry(long amount) => new()
    {
        ActionId = 3,
        Action = "Event",
        Time = "2025-12-31 12:00:00",
        Num = amount
    };

    public void Dispose()
    {
        using (var connection = new SqliteConnection(SqlitePaths.BuildConnectionString(DatabasePath)))
        {
            SqliteConnection.ClearPool(connection);
        }
        _directory.Delete(recursive: true);
    }
}
