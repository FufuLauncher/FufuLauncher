/*
Copyright (c) FufuLauncher Dev Team. All rights reserved.
Licensed under the MIT License.
*/

using System.Globalization;
using FufuLauncher.Helpers;
using FufuLauncher.Models.Genshin;
using FufuLauncher.Models.MiHoYo;

namespace FufuLauncher.Services;

public interface IGenshinService
{
    Task<TravelersDiarySummary> GetTravelersDiarySummaryAsync(string uid, string cookie, string region, int month = 0,
        CancellationToken cancellationToken = default);

    Task<TravelersDiaryMonth> GetTravelersDiaryMonthAsync(TravelersDiarySummary summary, string cookie,
        IProgress<(DiaryCurrency Currency, int Page)>? progress = null, CancellationToken cancellationToken = default);
}

public class GenshinService(GenshinApiClient client) : IGenshinService
{
    public async Task<TravelersDiarySummary> GetTravelersDiarySummaryAsync(string uid, string cookie, string region,
        int month = 0, CancellationToken cancellationToken = default)
    {
        var summary = await client.GetTravelersDiarySummaryAsync(uid, cookie, region, month, cancellationToken);
        if (summary.Uid.ToString(CultureInfo.InvariantCulture) != uid || summary.Region != region)
            throw new InvalidOperationException("GenshinData_DiaryRoleMismatch".GetLocalized());

        if (!DateOnly.TryParseExact(summary.Date, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None,
                out var date) || date.Month != summary.Month ||
            summary.DataMonth != (month == 0 ? summary.Month : month) || summary.DataMonth is < 1 or > 12)
            throw new InvalidOperationException("GenshinData_DiaryMonthMismatch".GetLocalized());

        if (summary.MonthData == null || summary.DayData == null || summary.MonthData.CurrentPrimogems < 0 ||
            summary.MonthData.CurrentMora < 0)
            throw new InvalidOperationException("Status_RequestFailed".GetLocalized());

        return summary;
    }

    public async Task<TravelersDiaryDetail> GetTravelersDiaryDetailAsync(TravelersDiarySummary summary,
        string cookie, DiaryCurrency currency, int page, CancellationToken cancellationToken = default)
    {
        var detail = await client.GetTravelersDiaryDetailAsync(summary, cookie, currency, page, cancellationToken);
        if (detail.Uid != summary.Uid || detail.Region != summary.Region || detail.AccountId != summary.AccountId)
            throw new InvalidOperationException("GenshinData_DiaryRoleMismatch".GetLocalized());

        var overseas = ServerRegion.IsOversea(summary.Region);
        var matchesMonth = detail.Month == summary.DataMonth && detail.DataMonth == summary.Month ||
                           overseas && detail.Month == summary.Month && detail.DataMonth == summary.DataMonth;
        if (!matchesMonth || detail.Date != summary.Date)
            throw new InvalidOperationException("GenshinData_DiaryMonthMismatch".GetLocalized());

        if (overseas) detail.Page ??= detail.CurrentPage;
        var matchesPage = detail.Page == page && (!overseas || detail.CurrentPage == null || detail.CurrentPage == page);
        var period = summary.Period;
        var asOf = summary.ReportDate;
        if (!matchesPage || detail.List == null || detail.List.Count > GenshinApiClient.DiaryPageSize ||
            detail.List.Any(entry => entry == null || entry.Num <= 0 ||
                !DateTime.TryParseExact(entry.Time, "yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture,
                    DateTimeStyles.None, out var time) || time.Year != period.Year || time.Month != period.Month ||
                DateOnly.FromDateTime(time) > asOf))
            throw new InvalidOperationException("GenshinData_Incomplete".GetLocalized());

        return detail;
    }

    public async Task<TravelersDiaryMonth> GetTravelersDiaryMonthAsync(TravelersDiarySummary summary, string cookie,
        IProgress<(DiaryCurrency Currency, int Page)>? progress = null, CancellationToken cancellationToken = default)
    {
        var overseas = ServerRegion.IsOversea(summary.Region);
        var primogems = await ReadEntriesAsync(DiaryCurrency.Primogems, summary.MonthData.CurrentPrimogems);
        var mora = await ReadEntriesAsync(DiaryCurrency.Mora, summary.MonthData.CurrentMora);
        return new TravelersDiaryMonth(summary, primogems, mora);

        async Task<List<TravelersDiaryEntry>> ReadEntriesAsync(DiaryCurrency currency, long expected)
        {
            var entries = new List<TravelersDiaryEntry>();
            long total = 0;
            for (var page = 1; page <= 1000; page++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                progress?.Report((currency, page));
                var detail = await GetTravelersDiaryDetailAsync(summary, cookie, currency, page, cancellationToken)
                    .ConfigureAwait(false);
                foreach (var entry in detail.List)
                {
                    if (entry.Num > expected - total)
                        throw new InvalidOperationException("GenshinData_Incomplete".GetLocalized());

                    total += entry.Num;
                    entries.Add(entry);
                }

                if (detail.List.Count == GenshinApiClient.DiaryPageSize) continue;
                if (total == expected) return entries;
                if (!overseas || detail.List.Count == 0) break;
            }

            throw new InvalidOperationException("GenshinData_Incomplete".GetLocalized());
        }
    }
}
