using System.Globalization;
using System.Text.Json;
using FufuLauncher.Helpers;
using FufuLauncher.Models.Genshin;
using Microsoft.Data.Sqlite;

namespace FufuLauncher.Data.Repositories;

public sealed class TravelersDiaryRepository(string dbPath)
{
    private sealed record Details(List<TravelersDiaryEntry> Primogems, List<TravelersDiaryEntry> Mora);

    private readonly object _initLock = new();
    private string? _connectionString;

    private SqliteConnection CreateConnection()
    {
        lock (_initLock)
        {
            _connectionString ??= Initialize(dbPath);
        }

        return new SqliteConnection(_connectionString);
    }

    private static string Initialize(string dbPath)
    {
        var folder = Path.GetDirectoryName(dbPath);
        if (!string.IsNullOrEmpty(folder))
        {
            Directory.CreateDirectory(folder);
        }

        var connectionString = SqlitePaths.BuildConnectionString(dbPath);
        using var connection = new SqliteConnection(connectionString);
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            CREATE TABLE IF NOT EXISTS TravelersDiary
            (
                AccountId TEXT NOT NULL,
                Region TEXT NOT NULL,
                Uid TEXT NOT NULL,
                Period TEXT NOT NULL,
                Primogems INTEGER NOT NULL,
                Mora INTEGER NOT NULL,
                Summary TEXT NOT NULL,
                Details TEXT,
                PRIMARY KEY (AccountId, Region, Uid, Period)
            );
            """;
        command.ExecuteNonQuery();
        return connectionString;
    }

    private static SqliteCommand CreateCommand(SqliteConnection connection, string accountId, string region, string uid)
    {
        connection.Open();
        var command = connection.CreateCommand();
        command.Parameters.AddWithValue("$account", accountId);
        command.Parameters.AddWithValue("$region", region);
        command.Parameters.AddWithValue("$uid", uid);
        return command;
    }

    public IReadOnlyList<TravelersDiarySummary> GetSummaries(string accountId, string region, string uid)
    {
        using var connection = CreateConnection();
        using var command = CreateCommand(connection, accountId, region, uid);
        command.CommandText = """
            SELECT Summary FROM TravelersDiary
            WHERE AccountId = $account AND Region = $region AND Uid = $uid
            ORDER BY Period DESC;
            """;
        using var reader = command.ExecuteReader();
        var summaries = new List<TravelersDiarySummary>();
        while (reader.Read())
        {
            summaries.Add(ReadSummary(reader));
        }
        return summaries;
    }

    public TravelersDiaryMonth? GetMonth(string accountId, string region, string uid, DateOnly month)
    {
        using var connection = CreateConnection();
        using var command = CreateCommand(connection, accountId, region, uid);
        command.CommandText = """
            SELECT Summary, Details FROM TravelersDiary
            WHERE AccountId = $account AND Region = $region AND Uid = $uid AND Period = $period;
            """;
        command.Parameters.AddWithValue("$period", new DateOnly(month.Year, month.Month, 1));
        using var reader = command.ExecuteReader();
        if (!reader.Read()) return null;

        var details = reader.IsDBNull(1) ? null : JsonSerializer.Deserialize<Details>(reader.GetString(1));
        return new TravelersDiaryMonth(ReadSummary(reader), details?.Primogems, details?.Mora);
    }

    private static TravelersDiarySummary ReadSummary(SqliteDataReader reader) =>
        JsonSerializer.Deserialize<TravelersDiarySummary>(reader.GetString(0)) ?? throw new JsonException();

    public void Save(string accountId, TravelersDiaryMonth month)
    {
        var summary = month.Summary;
        var totals = summary.MonthData;
        object details = DBNull.Value;
        if (month.Primogems != null || month.Mora != null)
        {
            if (month.Primogems?.Sum(entry => entry.Num) != totals.CurrentPrimogems ||
                month.Mora?.Sum(entry => entry.Num) != totals.CurrentMora)
            {
                throw new InvalidDataException("GenshinData_Incomplete".GetLocalized());
            }
            details = JsonSerializer.Serialize(new Details(month.Primogems, month.Mora));
        }

        using var connection = CreateConnection();
        using var command = CreateCommand(connection, accountId, summary.Region,
            summary.Uid.ToString(CultureInfo.InvariantCulture));
        command.CommandText = """
            INSERT INTO TravelersDiary (AccountId, Region, Uid, Period, Primogems, Mora, Summary, Details)
            VALUES ($account, $region, $uid, $period, $primogems, $mora, $summary, $details)
            ON CONFLICT (AccountId, Region, Uid, Period) DO UPDATE SET
                Summary = excluded.Summary,
                Primogems = excluded.Primogems,
                Mora = excluded.Mora,
                Details = CASE
                    WHEN excluded.Details IS NOT NULL THEN excluded.Details
                    WHEN Primogems = excluded.Primogems AND Mora = excluded.Mora THEN Details
                END;
            """;
        command.Parameters.AddWithValue("$period", summary.Period);
        command.Parameters.AddWithValue("$primogems", totals.CurrentPrimogems);
        command.Parameters.AddWithValue("$mora", totals.CurrentMora);
        command.Parameters.AddWithValue("$summary", JsonSerializer.Serialize(summary));
        command.Parameters.AddWithValue("$details", details);
        command.ExecuteNonQuery();
    }
}
