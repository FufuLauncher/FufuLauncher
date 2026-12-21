using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using FufuLauncher.Helpers;
using FufuLauncher.Models.Genshin;

namespace FufuLauncher.ViewModels;

public sealed class DiaryMonthOption(DateOnly period, bool available, TravelersDiarySummary? summary)
{
    public DateOnly Period => period;
    public string Title => period.ToString("yyyy-MM", CultureInfo.InvariantCulture);
    public bool IsAvailable => available;
    public bool IsLocal => !available;
    public bool HasSummary => summary != null;
    public string Primogems => summary?.MonthData.CurrentPrimogems.ToString("N0") ?? "";

    public static IReadOnlyList<DiaryMonthOption> Create(IEnumerable<TravelersDiarySummary> saved,
        TravelersDiarySummary? current)
    {
        var summaries = saved.ToDictionary(item => item.Period);
        var available = new HashSet<DateOnly>();
        if (current != null)
        {
            summaries[current.Period] = current;
            foreach (var month in current.OptionalMonth ?? [])
            {
                if (month is >= 1 and <= 12) available.Add(current.GetPeriod(month));
            }
        }

        return available.Union(summaries.Keys).OrderDescending()
            .Select(month => new DiaryMonthOption(month, available.Contains(month), summaries.GetValueOrDefault(month)))
            .ToList();
    }
}

public sealed class DiaryReportViewModel
{
    public DiaryReportViewModel(TravelersDiaryMonth month)
    {
        Summary = month.Summary;
        var totals = Summary.MonthData;
        Primogems = totals.CurrentPrimogems.ToString("N0");
        Mora = totals.CurrentMora.ToString("N0");
        PrimogemsChange = FormatChange(totals.PrimogemsRate, totals.LastPrimogems);
        MoraChange = FormatChange(totals.MoraRate, totals.LastMora);
        Sources = (totals.GroupBy ?? []).Where(source => source is { Num: > 0 })
            .OrderByDescending(source => source.Num)
            .Select(source => new DiarySourceViewModel(source)).ToList();

        HasDetails = month.HasDetails;
        var days = month.GetDays();
        if (days.Count == 0) return;

        var maxPrimogems = Math.Max(1, days.Max(day => day.Primogems));
        var maxMora = Math.Max(1, days.Max(day => day.Mora));
        Days = days.Reverse().Select(day => new DiaryDayViewModel(day, maxPrimogems, maxMora)).ToList();
    }

    public TravelersDiarySummary Summary { get; }
    public string Primogems { get; }
    public string Mora { get; }
    public string PrimogemsChange { get; }
    public string MoraChange { get; }
    public IReadOnlyList<DiarySourceViewModel> Sources { get; }
    public bool HasSources => Sources.Count > 0;
    public bool HasDetails { get; }
    public bool NoEntries => HasDetails && Summary.MonthData is { CurrentPrimogems: 0, CurrentMora: 0 };
    public IReadOnlyList<DiaryDayViewModel> Days { get; } = [];

    private static string FormatChange(int rate, long previous)
    {
        var change = "GenshinData_Mom".GetLocalized().Trim();
        var lastMonth = "GenshinData_LastMonth".GetLocalized().Trim().TrimStart('(', '（');
        return $"{change} {rate:+0;-0;0}%  ·  {lastMonth} {previous:N0}";
    }
}

public sealed class DiarySourceViewModel(IncomeSource source)
{
    public string Action => source.Action;
    public string Amount => source.Num.ToString("N0");
    public int Percent => source.Percent;
    public string Share => $"{source.Percent}%";
    public string Color => source.ActionId switch
    {
        1 => "#DC7374",
        2 => "#EC9957",
        3 => "#5795D9",
        4 => "#36AD88",
        5 => "#48B9C1",
        6 => "#DAAF45",
        7 => "#BA85C7",
        11 => "#9484DF",
        _ => "#8A97A6"
    };
}

public sealed partial class DiaryDayViewModel(TravelersDiaryDay day, long maxPrimogems, long maxMora) : ObservableObject
{
    [ObservableProperty] private bool _isExpanded;

    public string Date => day.Date.ToString("MM-dd", CultureInfo.InvariantCulture);
    public string Primogems => day.Primogems.ToString("N0");
    public string Mora => day.Mora.ToString("N0");
    public double PrimogemsProgress => (double)day.Primogems / maxPrimogems;
    public double MoraProgress => (double)day.Mora / maxMora;
    public bool HasIncome => day.Primogems > 0 || day.Mora > 0;
    public IEnumerable<DiaryEntryViewModel> PrimogemEntries =>
        day.PrimogemEntries.Select(entry => new DiaryEntryViewModel(entry));

    public IEnumerable<DiaryEntryViewModel> MoraEntries =>
        day.MoraEntries.Select(entry => new DiaryEntryViewModel(entry));
}

public sealed class DiaryEntryViewModel(TravelersDiaryEntry entry)
{
    public string Time => entry.Timestamp.ToString("HH:mm:ss", CultureInfo.InvariantCulture);
    public string Action => entry.Action;
    public string Amount => $"+{entry.Num:N0}";
}
