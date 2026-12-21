/*
Copyright (c) FufuLauncher Dev Team. All rights reserved.
Licensed under the MIT License.
*/

using System.Globalization;
using FufuLauncher.Helpers;
using FufuLauncher.Models.Genshin;

namespace FufuLauncher.Services;

public interface IGenshinService
{
    Task<TravelersDiarySummary> GetTravelersDiarySummaryAsync(string uid, string cookie, string region, int month = 0,
        CancellationToken cancellationToken = default);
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
}
