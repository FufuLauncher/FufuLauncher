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
