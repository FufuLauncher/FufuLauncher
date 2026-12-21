/*
Copyright (c) FufuLauncher Dev Team. All rights reserved.
Licensed under the MIT License.
*/

using System.Text;
using System.Text.Json;
using FufuLauncher.Helpers;

namespace FufuLauncher.Services;

internal sealed class GameAccountStore(string cnPath)
{
    private static readonly SemaphoreSlim Gate = new(1, 1);
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };

    private string PathFor(string server) => server switch
    {
        "cn" => cnPath,
        "os" => Path.Combine(Path.GetDirectoryName(cnPath)!, "game_accounts_os.json"),
        _ => throw new ArgumentException("AdvancedServerSwitch_UnknownCurrent".GetLocalized())
    };

    private static (Guid Id, string Sdk) Key(GameAccountData row) => (row.Id, row.SdkData);

    public async Task<List<GameAccountData>> LoadAsync()
    {
        await Gate.WaitAsync();
        try
        {
            var cn = await TryReadAsync("cn");
            var os = await TryReadAsync("os");
            if (cn != null && os != null)
            {
                // Older launchers dropped the region when saving a mixed file after a partial migration.
                var osKeys = os.Where(a => a.ServerType == "os").Select(Key).ToHashSet();
                foreach (var row in cn.Where(a => a.ServerType == "" && a.Id != Guid.Empty && osKeys.Contains(Key(a))))
                    row.ServerType = "os";
                await MigrateAsync(cn, "cn", os, "os");
                await MigrateAsync(os, "os", cn, "cn");
            }

            var accounts = new List<(GameAccountData Row, bool Pending)>();
            foreach (var (rows, server) in new[] { (cn, "cn"), (os, "os") })
            {
                if (rows == null) continue;
                foreach (var row in rows)
                {
                    if (row.ServerType == "") row.ServerType = server;
                    accounts.Add((row, row.ServerType != server));
                }
            }

            // Prefer the destination after an interrupted cleanup. Never collapse IDs across regions.
            return accounts.GroupBy(a => (a.Row.ServerType, Key(a.Row))).Select(group =>
            {
                var account = group.FirstOrDefault(a => !a.Pending).Row ?? group.First().Row;
                account.MigrationPending = group.Any(a => a.Pending);
                return account;
            }).ToList();
        }
        finally
        {
            Gate.Release();
        }
    }

    private async Task MigrateAsync(List<GameAccountData> source, string from, List<GameAccountData> destination, string to)
    {
        var moving = source.Where(a => a.ServerType == to).ToList();
        if (moving.Count == 0) return;

        var existing = destination.Where(a => a.ServerType == to || a.ServerType == "").Select(Key).ToHashSet();
        var missing = moving.Where(a => existing.Add(Key(a))).ToList();
        try
        {
            // Keep the source intact until every record has a durable destination.
            if (missing.Count != 0)
            {
                await WriteAtomicAsync(to, [.. destination, .. missing]);
                destination.AddRange(missing);
            }

            await WriteAtomicAsync(from, source.Where(a => a.ServerType != to).ToList());
            source.RemoveAll(a => a.ServerType == to);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            DebugLog.Warn(nameof(GameAccountStore), $"Migration {from} -> {to} pending: {ex.Message}");
        }
    }

    public Task AddAsync(GameAccountData account) => ChangeAsync(account, rows =>
    {
        if (rows.Any(a => a.SdkData == account.SdkData && (a.ServerType == "" || a.ServerType == account.ServerType)))
            throw new InvalidOperationException("Err_AccountAlreadySaved".GetLocalized());
        rows.Add(account);
    });

    public Task UpdateAsync(GameAccountData account, Action<GameAccountData> update) =>
        ChangeAsync(account, rows => update(Find(rows, account)));

    public Task DeleteAsync(GameAccountData account) =>
        ChangeAsync(account, rows => rows.Remove(Find(rows, account)));

    private static GameAccountData Find(List<GameAccountData> rows, GameAccountData account) =>
        rows.Single(a => (a.ServerType == "" || a.ServerType == account.ServerType) && Key(a) == Key(account));

    private async Task ChangeAsync(GameAccountData account, Action<List<GameAccountData>> change)
    {
        if (account.MigrationPending)
            throw new InvalidOperationException("Err_ReadConfigFailed".GetLocalized());

        await Gate.WaitAsync();
        try
        {
            // Re-read just this file under the lock, including any rows still awaiting migration.
            var rows = await ReadAsync(account.ServerType);
            change(rows);
            await WriteAtomicAsync(account.ServerType, rows);
        }
        finally
        {
            Gate.Release();
        }
    }

    private async Task<List<GameAccountData>?> TryReadAsync(string server)
    {
        try
        {
            return await ReadAsync(server);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            DebugLog.Warn(nameof(GameAccountStore), $"Cannot read {server} accounts: {ex.Message}");
            return null;
        }
    }

    private async Task<List<GameAccountData>> ReadAsync(string server)
    {
        string json;
        try
        {
            json = await File.ReadAllTextAsync(PathFor(server), Encoding.UTF8);
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return [];
        }

        var rows = JsonSerializer.Deserialize<List<GameAccountData>>(json, JsonOptions) ?? throw new JsonException();
        foreach (var row in rows)
        {
            if (row == null) throw new JsonException();
            // The previous GameSettingsViewModel stored camel-case innerId and mihoyoSDK.
            if (row.AdditionalFields != null)
            {
                foreach (var (name, value) in row.AdditionalFields)
                {
                    if (row.Id == Guid.Empty && name.Equals("innerId", StringComparison.OrdinalIgnoreCase)
                        && value.ValueKind == JsonValueKind.String && value.TryGetGuid(out var id))
                        row.Id = id;
                    if (string.IsNullOrEmpty(row.SdkData) && name.Equals("mihoyoSDK", StringComparison.OrdinalIgnoreCase)
                        && value.ValueKind == JsonValueKind.String)
                        row.SdkData = value.GetString()!;
                    if (string.IsNullOrWhiteSpace(row.ServerType) && name.Equals("type", StringComparison.OrdinalIgnoreCase)
                        && value.ValueKind == JsonValueKind.String)
                        row.ServerType = value.GetString() switch
                        {
                            "Oversea" => "os",
                            "ChineseOfficial" or "ChineseBilibili" => "cn",
                            _ => ""
                        };
                }
            }

            row.ServerType = row.ServerType?.Trim().ToLowerInvariant() ?? "";
            if (row.ServerType == "" && server == "os") row.ServerType = "os";
            if (row.ServerType is not ("" or "cn" or "os") || string.IsNullOrWhiteSpace(row.SdkData))
                throw new JsonException("Err_ReadConfigFailed".GetLocalized());
        }
        return rows;
    }

    private async Task WriteAtomicAsync(string server, List<GameAccountData> accounts)
    {
        string path = PathFor(server);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temp = $"{path}.{Guid.NewGuid():N}.tmp";
        try
        {
            await File.WriteAllTextAsync(temp, JsonSerializer.Serialize(accounts, JsonOptions), Encoding.UTF8);
            File.Move(temp, path, overwrite: true);
        }
        finally
        {
            if (File.Exists(temp)) File.Delete(temp);
        }
    }
}
