using System.Text.Json;
using FufuLauncher.Models.Genshin;
using FufuLauncher.ViewModels;
using Xunit;

namespace FufuLauncher.Tests;

public sealed class TravelersDiaryDisplayTests
{
    [Theory]
    [InlineData("2026-01-01", "2025-12-31")]
    [InlineData("2024-03-01", "2024-02-29")]
    [InlineData("2025-03-01", "2025-02-28")]
    public void DayHeadingsFollowTheReportDate(string date, string previous)
    {
        var summary = new TravelersDiarySummary { Date = date };
        Assert.Equal(previous, summary.PreviousDate);
    }

    [Fact]
    public void HistoryCombinesServerMonthsWithSavedYearsWithoutMixingThem()
    {
        var older = new TravelersDiarySummary { Date = "2024-12-25", Month = 12, DataMonth = 12 };
        var current = new TravelersDiarySummary
        {
            Date = "2026-01-03", Month = 1, DataMonth = 1, OptionalMonth = [1, 12, 12, 0, 13, 11]
        };

        var options = DiaryMonthOption.Create([older, current], current);
        Assert.Equal(["2026-01", "2025-12", "2025-11", "2024-12"], options.Select(item => item.Title));
        Assert.True(options[0].HasSummary);
        Assert.True(options[1].IsAvailable);
        Assert.False(options[1].HasSummary);
        Assert.True(options[3].IsLocal);
        Assert.All(DiaryMonthOption.Create([older, current], null), option => Assert.True(option.IsLocal));
    }

    [Fact]
    public void IncomeIsSortedByAmountAndEachCurrencyUsesItsOwnDailyScale()
    {
        var summary = new TravelersDiarySummary
        {
            Date = "2026-01-03",
            Month = 1,
            DataMonth = 1,
            MonthData = new MonthData
            {
                CurrentPrimogems = 30,
                CurrentMora = 5000,
                GroupBy =
                [
                    new IncomeSource { Action = "Mail", Num = 10, Percent = 33 },
                    new IncomeSource { Action = "None", Num = 0 },
                    new IncomeSource { Action = "Event", Num = 20, Percent = 67 }
                ]
            }
        };
        var report = new DiaryReportViewModel(new TravelersDiaryMonth(summary,
            [new() { Time = "2026-01-01 09:00:00", Num = 10 }, new() { Time = "2026-01-02 09:00:00", Num = 20 }],
            [new() { Time = "2026-01-01 01:00:00", Num = 4000 }, new() { Time = "2026-01-02 02:00:00", Num = 1000 }]));

        Assert.Equal(["Event", "Mail"], report.Sources.Select(item => item.Action));
        Assert.Equal("67%", report.Sources[0].Share);
        Assert.Equal(["01-03", "01-02", "01-01"], report.Days.Select(item => item.Date));
        Assert.False(report.Days[0].HasIncome);
        Assert.Equal(1, report.Days[1].PrimogemsProgress);
        Assert.Equal(0.25, report.Days[1].MoraProgress);
        Assert.Equal(0.5, report.Days[2].PrimogemsProgress);
        Assert.Equal(1, report.Days[2].MoraProgress);
        Assert.Equal("02:00:00", Assert.Single(report.Days[1].MoraEntries).Time);
    }

    [Theory]
    [InlineData("""{"current_primogems":1250,"current_mora":0}""")]
    [InlineData("""{"current_primogems":1250,"current_mora":0,"group_by":[]}""")]
    [InlineData("""{"current_primogems":1250,"current_mora":0,"group_by":null}""")]
    public void MissingSourceBreakdownKeepsPrimogemIncomeVisible(string json)
    {
        var summary = new TravelersDiarySummary
        {
            Date = "2026-01-03",
            Month = 1,
            DataMonth = 1,
            MonthData = JsonSerializer.Deserialize<MonthData>(json)!
        };
        var report = new DiaryReportViewModel(new TravelersDiaryMonth(summary,
            [new() { Time = "2026-01-02 12:00:00", Num = 1250 }], []));

        Assert.Equal(1250L.ToString("N0"), report.Primogems);
        Assert.Equal("0", report.Mora);
        Assert.False(report.HasSources);
        Assert.True(report.HasDetails);
        Assert.False(report.NoEntries);
    }

    [Fact]
    public void EmptyAndNotYetDownloadedMonthsHaveSeparateStates()
    {
        var summary = new TravelersDiarySummary { Date = "2026-01-03", Month = 1, DataMonth = 1 };
        var pending = new DiaryReportViewModel(new TravelersDiaryMonth(summary));
        Assert.False(pending.NoEntries);
        Assert.False(pending.HasDetails);
        Assert.Empty(pending.Days);

        var empty = new DiaryReportViewModel(new TravelersDiaryMonth(summary, [], []));
        Assert.True(empty.NoEntries);
        Assert.True(empty.HasDetails);
        Assert.False(empty.HasSources);
        Assert.All(empty.Days, day => Assert.Equal(0, day.MoraProgress));
    }
}
