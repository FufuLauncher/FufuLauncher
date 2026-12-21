using System.Globalization;

namespace FufuLauncher.Models.Genshin;

public sealed record TravelersDiaryMonth(
    TravelersDiarySummary Summary,
    List<TravelersDiaryEntry>? Primogems = null,
    List<TravelersDiaryEntry>? Mora = null)
{
    public bool HasDetails => Primogems != null && Mora != null;

    public IReadOnlyList<TravelersDiaryDay> GetDays()
    {
        if (Primogems == null || Mora == null) return [];

        var period = Summary.Period;
        var days = Summary.DataMonth == Summary.Month
            ? DateOnly.ParseExact(Summary.Date, "yyyy-MM-dd", CultureInfo.InvariantCulture).Day
            : DateTime.DaysInMonth(period.Year, period.Month);
        var primogems = Primogems.ToLookup(entry => entry.Timestamp.Day);
        var mora = Mora.ToLookup(entry => entry.Timestamp.Day);
        return Enumerable.Range(1, days)
            .Select(day => new TravelersDiaryDay(period.AddDays(day - 1),
                primogems[day].OrderByDescending(entry => entry.Time, StringComparer.Ordinal).ToList(),
                mora[day].OrderByDescending(entry => entry.Time, StringComparer.Ordinal).ToList()))
            .ToList();
    }
}

public sealed record TravelersDiaryDay(
    DateOnly Date,
    IReadOnlyList<TravelersDiaryEntry> PrimogemEntries,
    IReadOnlyList<TravelersDiaryEntry> MoraEntries)
{
    public long Primogems { get; } = PrimogemEntries.Sum(entry => entry.Num);
    public long Mora { get; } = MoraEntries.Sum(entry => entry.Num);
}
