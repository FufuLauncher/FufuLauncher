using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using System.Web;
using FufuLauncher.Helpers;
using FufuLauncher.Models.Genshin;
using FufuLauncher.Services;
using Xunit;

namespace FufuLauncher.Tests;

public sealed class TravelersDiaryTests
{
    private const string Uid = "100000001";
    private const string Cookie = "ltoken=TEST_TOKEN";
    private const string Region = "cn_gf01";

    [Theory]
    [InlineData(Region, 0, DiaryCurrency.Primogems)]
    [InlineData("cn_qd01", 12, DiaryCurrency.Mora)]
    [InlineData("os_asia", 12, DiaryCurrency.Primogems)]
    [InlineData("os_usa", 0, DiaryCurrency.Mora)]
    public async Task SummaryAndDetailsUseTheSelectedRegionAndServerMonth(string region, int month, DiaryCurrency currency)
    {
        bool overseas = region.StartsWith("os_", StringComparison.Ordinal);
        int dataMonth = month == 0 ? 1 : month;
        int requests = 0;
        using var http = Client((request, _) =>
        {
            bool detail = ++requests == 2;
            var uri = request.RequestUri!;
            var query = HttpUtility.ParseQueryString(uri.Query);
            Assert.Equal(HttpMethod.Get, request.Method);
            Assert.Equal("https", uri.Scheme);
            Assert.Equal(Cookie, Assert.Single(request.Headers.GetValues("Cookie")));
            Assert.Equal(Uid, query[overseas ? "uid" : "bind_uid"]);
            Assert.Equal(region, query[overseas ? "region" : "bind_region"]);
            Assert.Equal((detail ? dataMonth : month).ToString(), query["month"]);
            if (overseas)
            {
                Assert.Equal("sg-hk4e-api.hoyolab.com", uri.Host);
                Assert.Equal(detail ? "/event/ysledgeros/month_detail" : "/event/ysledgeros/month_info", uri.AbsolutePath);
                if (detail) Assert.Equal("100", query["page_size"]);
                Assert.Equal("vi-vn", query["lang"]);
                Assert.Equal("vi-vn", Assert.Single(request.Headers.GetValues("x-rpc-language")));
            }
            else
            {
                Assert.Equal("hk4e-api.mihoyo.com", uri.Host);
                Assert.Equal(detail ? "/event/ys_ledger/monthDetail" : "/event/ys_ledger/monthInfo", uri.AbsolutePath);
                if (detail) Assert.Equal("100", query["limit"]);
            }

            if (!detail) return Json(Summary(region, dataMonth));
            Assert.Equal("2", query[overseas ? "current_page" : "page"]);
            Assert.Equal(currency == DiaryCurrency.Primogems ? "1" : "2", query["type"]);
            return Json(Detail(region, dataMonth));
        });

        var service = new GenshinService(new GenshinApiClient(http));
        ResourceExtensions.CurrentCulture = "vi-VN";
        try
        {
            var summary = await service.GetTravelersDiarySummaryAsync(Uid, Cookie, region, month);
            Assert.Equal(1, summary.Month);
            Assert.Equal(dataMonth, summary.DataMonth);
            Assert.Contains(12, summary.OptionalMonth);
            Assert.Equal(3_000_000_001L, summary.AccountId);
            Assert.Equal(4_000_000_000L, summary.MonthData.CurrentMora);
            Assert.Equal(-25, summary.MonthData.PrimogemsRate);

            var detail = await service.GetTravelersDiaryDetailAsync(summary, Cookie, currency, 2);
            Assert.Equal(2, detail.Page);
            var entry = Assert.Single(detail.List);
            Assert.Equal("Event", entry.Action);
            Assert.Equal(15, entry.Num);
            Assert.Equal(dataMonth == 1 ? "2026-01-02 12:00:00" : "2025-12-31 12:00:00", entry.Time);
            Assert.Equal(2, requests);
        }
        finally
        {
            ResourceExtensions.CurrentCulture = null;
        }
    }

    [Theory]
    [InlineData("uid", "100000002")]
    [InlineData("region", "cn_qd01")]
    [InlineData("data_month", "1")]
    public async Task RejectsSummaryForAnotherRoleOrMonth(string key, string value)
    {
        var summary = Summary();
        summary[key] = value;
        using var http = Client((_, _) => Json(summary));
        var service = new GenshinService(new GenshinApiClient(http));
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.GetTravelersDiarySummaryAsync(Uid, Cookie, Region, 12));
    }

    [Theory]
    [InlineData("uid", "100000002")]
    [InlineData("region", "cn_qd01")]
    [InlineData("month", "11")]
    [InlineData("page", "1")]
    public async Task RejectsDetailsNotMatchingTheSummaryOrRequestedPage(string key, string value)
    {
        var detail = Detail();
        detail[key] = value;
        int requests = 0;
        using var http = Client((_, _) => Json(++requests == 1 ? Summary() : detail));
        var service = new GenshinService(new GenshinApiClient(http));
        var summary = await service.GetTravelersDiarySummaryAsync(Uid, Cookie, Region, 12);
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.GetTravelersDiaryDetailAsync(summary, Cookie, DiaryCurrency.Primogems, 2));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task OverseasDetailsAcceptCurrentPageWithOrWithoutPage(bool includePage)
    {
        const string region = "os_asia";
        var detail = Detail(region);
        if (!includePage) detail.Remove("page");
        detail["current_page"] = "2";
        int requests = 0;
        using var http = Client((_, _) => Json(++requests == 1 ? Summary(region) : detail));
        var service = new GenshinService(new GenshinApiClient(http));
        var summary = await service.GetTravelersDiarySummaryAsync(Uid, Cookie, region, 12);
        var result = await service.GetTravelersDiaryDetailAsync(summary, Cookie, DiaryCurrency.Primogems, 2);
        Assert.Equal(2, result.Page);
    }

    [Theory]
    [InlineData("os_asia", null, null)]
    [InlineData("os_asia", null, 1)]
    [InlineData("os_asia", 2, 1)]
    [InlineData("os_asia", 1, 2)]
    [InlineData("os_asia", 0, 2)]
    [InlineData("os_asia", 2, 0)]
    [InlineData(Region, null, 2)]
    public async Task RejectsMissingOrConflictingDetailPages(string region, int? page, int? currentPage)
    {
        var detail = Detail(region);
        if (page == null) detail.Remove("page");
        else detail["page"] = page.Value;
        if (currentPage != null) detail["current_page"] = currentPage.Value;
        int requests = 0;
        using var http = Client((_, _) => Json(++requests == 1 ? Summary(region) : detail));
        var service = new GenshinService(new GenshinApiClient(http));
        var summary = await service.GetTravelersDiarySummaryAsync(Uid, Cookie, region, 12);
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.GetTravelersDiaryDetailAsync(summary, Cookie, DiaryCurrency.Primogems, 2));
    }

    [Theory]
    [InlineData(Region)]
    [InlineData("os_asia")]
    public async Task WholeMonthReadsPastFullPagesAndPreservesRepeatedAwards(string region)
    {
        var summaryData = Summary(region);
        summaryData["month_data"]!["current_primogems"] = 1500;
        summaryData["month_data"]!["group_by"]![0]!["num"] = 1500;
        summaryData["month_data"]!["current_mora"] = 4_000_000_025L;
        var pages = new List<(string Type, int Page)>();
        using var http = Client((request, _) =>
        {
            var query = HttpUtility.ParseQueryString(request.RequestUri!.Query);
            if (query["type"] is not { } type) return Json(summaryData);
            int page = int.Parse((query["page"] ?? query["current_page"])!);
            Assert.InRange(page, 1, 2);
            pages.Add((type, page));

            var detail = Detail(region);
            detail["page"] = page;
            var rows = detail["list"]!.AsArray();
            var award = rows[0]!;
            rows.Clear();
            if (page == 1)
            {
                award["num"] = type == "1" ? 15 : 40_000_000;
                for (int i = 0; i < 100; i++) rows.Add(award.DeepClone());
            }
            else if (type == "2")
            {
                award["num"] = 25;
                award["time"] = "2025-12-29 12:00:00";
                rows.Add(award);
            }
            return Json(detail);
        });

        var service = new GenshinService(new GenshinApiClient(http));
        var summary = await service.GetTravelersDiarySummaryAsync(Uid, Cookie, region, 12);
        var month = await service.GetTravelersDiaryMonthAsync(summary, Cookie);
        Assert.Equal([1, 2], pages.Where(p => p.Type == "1").Select(p => p.Page));
        Assert.Equal([1, 2], pages.Where(p => p.Type == "2").Select(p => p.Page));
        Assert.Equal(100, month.Primogems!.Count);
        Assert.Equal(101, month.Mora!.Count);

        var days = month.GetDays();
        Assert.Equal(31, days.Count);
        Assert.Equal(new DateOnly(2025, 12, 1), days[0].Date);
        Assert.Equal(25, days.Single(day => day.Date.Day == 29).Mora);
        Assert.Equal(0, days.Single(day => day.Date.Day == 30).Mora);
        Assert.Equal(new DateOnly(2025, 12, 31), days[^1].Date);
        Assert.Equal(1500, days[^1].Primogems);
        Assert.Equal(4_000_000_000L, days[^1].Mora);
    }

    [Theory]
    [InlineData(20, 25)]
    [InlineData(5, 15)]
    [InlineData(20, 0)]
    public async Task OverseasDetailsFollowShortPagesUntilEachCurrencyMatchesItsTotal(int pageSize, int primogemCount)
    {
        const string region = "os_asia";
        var data = Summary(region);
        data["month_data"]!["current_primogems"] = primogemCount * 15;
        data["month_data"]!["group_by"]![0]!["num"] = primogemCount * 15;
        data["month_data"]!["current_mora"] = 81;
        var pages = new List<(string Type, int Page)>();
        using var http = Client((request, _) =>
        {
            var query = HttpUtility.ParseQueryString(request.RequestUri!.Query);
            if (query["type"] is not { } type) return Json(data);
            int page = int.Parse(query["current_page"]!);
            pages.Add((type, page));

            var detail = Detail(region);
            detail.Remove("page");
            detail["current_page"] = page;
            var rows = detail["list"]!.AsArray();
            var award = rows[0]!;
            rows.Clear();
            award["num"] = type == "1" ? 15 : 3;
            int count = type == "1" ? primogemCount : 27;
            int remaining = count - (page - 1) * pageSize;
            for (int i = 0; i < Math.Min(pageSize, remaining); i++) rows.Add(award.DeepClone());
            return Json(detail);
        });

        var service = new GenshinService(new GenshinApiClient(http));
        var summary = await service.GetTravelersDiarySummaryAsync(Uid, Cookie, region, 12);
        var month = await service.GetTravelersDiaryMonthAsync(summary, Cookie);
        Assert.Equal(primogemCount, month.Primogems!.Count);
        Assert.Equal(27, month.Mora!.Count);
        Assert.Equal(Enumerable.Range(1, Math.Max(1, (primogemCount + pageSize - 1) / pageSize)),
            pages.Where(p => p.Type == "1").Select(p => p.Page));
        Assert.Equal(Enumerable.Range(1, (27 + pageSize - 1) / pageSize),
            pages.Where(p => p.Type == "2").Select(p => p.Page));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(16)]
    public async Task OverseasShortPagesRejectAnEmptyOrExcessFinalPage(int finalAmount)
    {
        const string region = "os_usa";
        int pages = 0;
        using var http = Client((request, _) =>
        {
            var query = HttpUtility.ParseQueryString(request.RequestUri!.Query);
            if (query["type"] == null) return Json(Summary(region));
            Assert.Equal("1", query["type"]);
            var detail = Detail(region);
            detail["page"] = ++pages;
            if (pages == 2)
            {
                if (finalAmount == 0) detail["list"]!.AsArray().Clear();
                else detail["list"]![0]!["num"] = finalAmount;
            }
            return Json(detail);
        });

        var service = new GenshinService(new GenshinApiClient(http));
        var summary = await service.GetTravelersDiarySummaryAsync(Uid, Cookie, region, 12);
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.GetTravelersDiaryMonthAsync(summary, Cookie));
        Assert.Equal(2, pages);
    }

    [Theory]
    [InlineData("2026-01-10", 1, 1, 10)]
    [InlineData("2024-03-05", 3, 2, 29)]
    [InlineData("2025-03-05", 3, 2, 28)]
    public void OnlyDownloadedMonthsIncludeZeroIncomeDaysThroughTheServerDate(
        string date, int current, int month, int count)
    {
        var summary = new TravelersDiarySummary { Date = date, Month = current, DataMonth = month };
        Assert.Empty(new TravelersDiaryMonth(summary).GetDays());

        var days = new TravelersDiaryMonth(summary, [], []).GetDays();
        Assert.Equal(Enumerable.Range(0, count).Select(summary.Period.AddDays), days.Select(day => day.Date));
        Assert.All(days, day =>
        {
            Assert.Equal(0, day.Primogems);
            Assert.Equal(0, day.Mora);
        });
    }

    [Theory]
    [InlineData("1", 29L, "2026-01-02 12:00:00")]
    [InlineData("2", 4_000_000_001L, "2026-01-02 12:00:00")]
    [InlineData("2", 4_000_000_000L, "2025-12-31 23:59:59")]
    [InlineData("1", 30L, "2026-01-11 00:00:00")]
    public async Task InvalidTotalsOrTimesInOneCurrencyRejectTheWholeMonth(string brokenType, long amount, string time)
    {
        using var http = Client((request, _) =>
        {
            var query = HttpUtility.ParseQueryString(request.RequestUri!.Query);
            if (query["type"] is not { } type) return Json(Summary(month: 1));
            var detail = Detail(month: 1);
            detail["page"] = 1;
            var award = detail["list"]![0]!;
            award["num"] = type == "1" ? 30L : 4_000_000_000L;
            if (type == brokenType)
            {
                award["num"] = amount;
                award["time"] = time;
            }
            return Json(detail);
        });

        var service = new GenshinService(new GenshinApiClient(http));
        var summary = await service.GetTravelersDiarySummaryAsync(Uid, Cookie, Region);
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.GetTravelersDiaryMonthAsync(summary, Cookie));
    }

    [Theory]
    [InlineData("current_primogems")]
    [InlineData("current_mora")]
    public async Task MissingTotalsCannotBeTreatedAsZeroIncome(string key)
    {
        var summary = Summary();
        summary["month_data"]!.AsObject().Remove(key);
        using var http = Client((_, _) => Json(summary));
        var service = new GenshinService(new GenshinApiClient(http));
        await Assert.ThrowsAsync<System.Text.Json.JsonException>(() =>
            service.GetTravelersDiarySummaryAsync(Uid, Cookie, Region, 12));
    }

    [Fact]
    public async Task BusinessErrorIsNotAnEmptyDiary()
    {
        using var http = Client((_, _) => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = JsonContent.Create(new { retcode = "-100", message = "login required", data = Summary() })
        });
        var service = new GenshinService(new GenshinApiClient(http));
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.GetTravelersDiarySummaryAsync(Uid, Cookie, Region, 12));
    }

    [Fact]
    public async Task HttpErrorTakesPrecedenceOverValidResponseBody()
    {
        using var http = Client((_, _) =>
        {
            var response = Json(Summary());
            response.StatusCode = HttpStatusCode.Forbidden;
            return response;
        });
        var service = new GenshinService(new GenshinApiClient(http));
        await Assert.ThrowsAsync<HttpRequestException>(() =>
            service.GetTravelersDiarySummaryAsync(Uid, Cookie, Region, 12));
    }

    [Fact]
    public async Task CancellationReachesTheRequest()
    {
        using var cancellation = new CancellationTokenSource();
        using var http = Client((_, token) =>
        {
            cancellation.Cancel();
            token.ThrowIfCancellationRequested();
            return Json(Summary());
        });
        var service = new GenshinService(new GenshinApiClient(http));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            service.GetTravelersDiarySummaryAsync(Uid, Cookie, Region, 12, cancellation.Token));
    }

    private static JsonObject Header(string region, int month) => new()
    {
        ["uid"] = Uid, ["region"] = region, ["account_id"] = "3000000001", ["nickname"] = "Traveler",
        ["date"] = "2026-01-10", ["month"] = 1, ["data_month"] = month, ["optional_month"] = new JsonArray(1, 12)
    };

    private static JsonObject Summary(string region = Region, int month = 12)
    {
        var data = Header(region, month);
        data["day_data"] = new JsonObject();
        data["month_data"] = new JsonObject
        {
            ["current_primogems"] = 30, ["last_primogems"] = 40, ["current_mora"] = "4000000000",
            [region.StartsWith("os_", StringComparison.Ordinal) ? "primogem_rate" : "primogems_rate"] = "-25",
            ["group_by"] = new JsonArray(new JsonObject
            {
                ["action_id"] = 3, ["action"] = "Event", ["num"] = 30, ["percent"] = 100
            })
        };
        return data;
    }

    private static JsonObject Detail(string region = Region, int month = 12)
    {
        var data = Header(region, month);
        if (!region.StartsWith("os_", StringComparison.Ordinal))
        {
            data["month"] = month;
            data["data_month"] = 1;
        }
        data["page"] = "2";
        data["list"] = new JsonArray(new JsonObject
        {
            ["action_id"] = 3, ["action"] = "Event", ["num"] = "15",
            ["time"] = month == 1 ? "2026-01-02 12:00:00" : "2025-12-31 12:00:00"
        });
        return data;
    }

    private static HttpResponseMessage Json(JsonObject data) => new(HttpStatusCode.OK)
    {
        Content = JsonContent.Create(new { retcode = 0, message = "OK", data })
    };

    private static HttpClient Client(Func<HttpRequestMessage, CancellationToken, HttpResponseMessage> send)
        => new(new Handler(send));

    private sealed class Handler(Func<HttpRequestMessage, CancellationToken, HttpResponseMessage> send) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => Task.FromResult(send(request, cancellationToken));
    }
}
