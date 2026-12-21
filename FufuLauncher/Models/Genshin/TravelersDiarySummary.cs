/*
Copyright (c) FufuLauncher Dev Team. All rights reserved.
Licensed under the MIT License.
*/

using System.Globalization;
using System.Text.Json.Serialization;

namespace FufuLauncher.Models.Genshin;

public abstract class TravelersDiaryData
{
    [JsonPropertyName("uid")]
    public long Uid
    {
        get;
        set;
    }

    [JsonPropertyName("region")]
    public string Region
    {
        get;
        set;
    } = "";

    [JsonPropertyName("account_id")]
    public long AccountId
    {
        get;
        set;
    }

    [JsonPropertyName("nickname")]
    public string Nickname
    {
        get;
        set;
    } = "";

    [JsonPropertyName("date")]
    public string Date
    {
        get;
        set;
    } = "";

    [JsonPropertyName("month")]
    public int Month
    {
        get;
        set;
    }

    [JsonPropertyName("data_month")]
    public int DataMonth
    {
        get;
        set;
    }

    [JsonPropertyName("optional_month")]
    public List<int> OptionalMonth
    {
        get;
        set;
    } = new();
}

public sealed class TravelersDiarySummary : TravelersDiaryData
{
    [JsonIgnore]
    public DateOnly ReportDate => DateOnly.ParseExact(Date, "yyyy-MM-dd", CultureInfo.InvariantCulture);

    [JsonIgnore]
    public string PreviousDate => ReportDate.AddDays(-1).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    [JsonIgnore]
    public DateOnly Period => GetPeriod(DataMonth);

    public DateOnly GetPeriod(int month)
    {
        var date = ReportDate;
        return new DateOnly(month > date.Month ? date.Year - 1 : date.Year, month, 1);
    }

    [JsonPropertyName("day_data")]
    public DayData DayData
    {
        get;
        set;
    } = new();

    [JsonRequired]
    [JsonPropertyName("month_data")]
    public MonthData MonthData
    {
        get;
        set;
    } = new();
}

public class DayData
{
    [JsonPropertyName("current_primogems")]
    public long CurrentPrimogems
    {
        get;
        set;
    }

    [JsonPropertyName("current_mora")]
    public long CurrentMora
    {
        get;
        set;
    }

    [JsonPropertyName("last_primogems")]
    public long LastPrimogems
    {
        get;
        set;
    }

    [JsonPropertyName("last_mora")]
    public long LastMora
    {
        get;
        set;
    }
}

public class MonthData
{
    [JsonRequired]
    [JsonPropertyName("current_primogems")]
    public long CurrentPrimogems
    {
        get;
        set;
    }

    [JsonRequired]
    [JsonPropertyName("current_mora")]
    public long CurrentMora
    {
        get;
        set;
    }

    [JsonPropertyName("last_primogems")]
    public long LastPrimogems
    {
        get;
        set;
    }

    [JsonPropertyName("last_mora")]
    public long LastMora
    {
        get;
        set;
    }

    [JsonPropertyName("current_primogems_level")]
    public int CurrentPrimogemsLevel
    {
        get;
        set;
    }

    [JsonPropertyName("primogems_rate")]
    public int PrimogemsRate
    {
        get;
        set;
    }

    [JsonPropertyName("primogem_rate")]
    public int PrimogemRate
    {
        set => PrimogemsRate = value;
    }

    [JsonPropertyName("mora_rate")]
    public int MoraRate
    {
        get;
        set;
    }

    [JsonPropertyName("group_by")]
    public List<IncomeSource> GroupBy
    {
        get;
        set;
    } = new();
}

public class IncomeSource
{
    [JsonPropertyName("action_id")]
    public int ActionId
    {
        get;
        set;
    }

    [JsonPropertyName("action")]
    public string Action
    {
        get;
        set;
    } = "";

    [JsonPropertyName("num")]
    public long Num
    {
        get;
        set;
    }

    [JsonPropertyName("percent")]
    public int Percent
    {
        get;
        set;
    }
}