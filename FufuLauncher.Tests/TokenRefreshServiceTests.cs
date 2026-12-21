using System.Net;
using System.Text;
using System.Text.Json;
using CommunityToolkit.Mvvm.Messaging;
using FufuLauncher.Messages;
using FufuLauncher.Models.MiHoYo.Identity;
using FufuLauncher.Services;
using FufuLauncher.Services.MiHoYo.Passport;
using Xunit;

namespace FufuLauncher.Tests;

public sealed class TokenRefreshServiceTests
{
    private const string Stoken = "v2_TEST_STOKEN";
    private const string Mid = "TEST_MID";
    private const string Aid = "123456";

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task OverseasRefreshUsesOnlyOverseasHostsAndPreservesOriginalCredentials(bool forceRefresh)
    {
        var cnRequests = 0;
        var deviceRequests = 0;
        var osRequests = new List<string>();
        using var cnClient = Client((_, _) =>
        {
            cnRequests++;
            return Task.FromResult(Json("""{"retcode":-100}"""));
        });
        using var osClient = Client(async (request, token) =>
        {
            Assert.Equal("api-account-os.hoyoverse.com", request.RequestUri!.Host);
            Assert.Equal(HttpMethod.Post, request.Method);
            Assert.Empty(request.RequestUri.Query);
            Assert.Equal($"stoken={Stoken}; mid={Mid}; stuid={Aid}",
                Assert.Single(request.Headers.GetValues("Cookie")));
            using var body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(token));
            Assert.Equal(Stoken, body.RootElement.GetProperty("stoken").GetString());
            Assert.Equal(Aid, body.RootElement.GetProperty("uid").GetString());
            osRequests.Add(request.RequestUri.AbsolutePath);
            return Json(request.RequestUri.AbsolutePath.EndsWith("getCookieAccountInfoBySToken")
                ? """{"retcode":0,"data":{"cookie_token":"v2_new_cookie","uid":"123456"}}"""
                : """{"retcode":0,"data":{"ltoken":"v2_new_ltoken"}}""");
        });
        var cnPassport = new PassportClient(cnClient, _ =>
        {
            deviceRequests++;
            throw new InvalidOperationException("Overseas refresh must not register a CN device.");
        });
        using var service = Service(cnClient, cnPassport, osClient);
        var cookies = Cookies();
        var original = new Dictionary<string, string>(cookies);

        var refreshed = await service.RefreshCookieAsync(cookies, ServerType.Os,
            isManual: !forceRefresh, forceRefresh: forceRefresh);

        Assert.NotNull(refreshed);
        Assert.Equal(0, cnRequests);
        Assert.Equal(0, deviceRequests);
        Assert.Equal(new[]
        {
            "/account/auth/api/getCookieAccountInfoBySToken",
            "/account/auth/api/getLTokenBySToken",
        }, osRequests);
        Assert.Equal("v2_new_cookie", refreshed["cookie_token_v2"]);
        Assert.Equal("v2_new_ltoken", refreshed["ltoken_v2"]);
        Assert.Equal(Aid, refreshed["account_id_v2"]);
        Assert.Equal(Aid, refreshed["ltuid_v2"]);
        Assert.Equal(Mid, refreshed["account_mid_v2"]);
        Assert.Equal(Mid, refreshed["ltmid_v2"]);
        Assert.Equal(Stoken, refreshed["stoken"]);
        Assert.Equal("keep", refreshed["unrelated"]);
        Assert.False(refreshed.ContainsKey("cookie_token"));
        Assert.Equal(original.OrderBy(pair => pair.Key), cookies.OrderBy(pair => pair.Key));

    }

    [Fact]
    public async Task CnRefreshKeepsSessionExchangeAndNeverCallsOverseasHost()
    {
        var requests = 0;
        var osRequests = 0;
        using var cnClient = Client(async (request, token) =>
        {
            requests++;
            Assert.Equal("https://passport-api.mihoyo.com/account/ma-cn-session/app/exchange",
                request.RequestUri!.ToString());
            using var body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(token));
            var type = body.RootElement.GetProperty("dst_token_type").GetInt32();
            return Json(JsonSerializer.Serialize(new
            {
                retcode = 0,
                data = new
                {
                    token = new
                    {
                        token_type = type,
                        token = type == 4 ? "v2_new_cookie" : "v2_new_ltoken",
                    },
                },
            }));
        });
        using var osClient = Client((_, _) =>
        {
            osRequests++;
            return Task.FromResult(Json("""{"retcode":-100}"""));
        });
        var cnPassport = new PassportClient(cnClient, _ => Task.FromResult(
            new DeviceIdentity("device", "bbs", "fp", "Test", "12", "Test", DateTimeOffset.UnixEpoch)));
        using var service = Service(cnClient, cnPassport, osClient);

        var refreshed = await service.RefreshCookieAsync(Cookies(), ServerType.Cn, isManual: true);

        Assert.NotNull(refreshed);
        Assert.Equal("v2_new_cookie", refreshed["cookie_token_v2"]);
        Assert.Equal(2, requests);
        Assert.Equal(0, osRequests);
    }

    [Theory]
    [InlineData("{\"retcode\":-100}")]
    [InlineData("{\"retcode\":-464}")]
    [InlineData("{\"retcode\":0,\"data\":{\"ltoken\":\"\"}}")]
    [InlineData("{\"data\":{\"ltoken\":\"v2_missing_retcode\"}}")]
    [InlineData("{\"retcode\":0,\"data\":null}")]
    [InlineData("not json")]
    public async Task FailedSecondExchangeCannotReplaceExistingCookies(string secondResponse)
    {
        var requests = 0;
        var cnRequests = 0;
        var deviceRequests = 0;
        using var cnClient = Client((_, _) =>
        {
            cnRequests++;
            throw new InvalidOperationException("Wrong region.");
        });
        using var osClient = Client((_, _) => Task.FromResult(Json(++requests == 1
            ? """{"retcode":0,"data":{"cookie_token":"v2_new_cookie","uid":"123456"}}"""
            : secondResponse)));
        var cnPassport = new PassportClient(cnClient, _ =>
        {
            deviceRequests++;
            throw new InvalidOperationException("Wrong region.");
        });
        using var service = Service(cnClient, cnPassport, osClient);
        var cookies = Cookies();
        var original = new Dictionary<string, string>(cookies);

        Assert.Null(await service.RefreshCookieAsync(cookies, ServerType.Os, isManual: true));
        Assert.Equal(0, cnRequests);
        Assert.Equal(0, deviceRequests);
        Assert.Equal(2, requests);
        Assert.Equal(original.OrderBy(pair => pair.Key), cookies.OrderBy(pair => pair.Key));
    }

    [Theory]
    [InlineData(HttpStatusCode.Forbidden, "")]
    [InlineData(HttpStatusCode.OK, "x-rpc-aigis")]
    [InlineData(HttpStatusCode.OK, "x-rpc-verify")]
    public async Task HttpOrVerificationFailureStopsWithoutCallingCn(HttpStatusCode status, string header)
    {
        var requests = 0;
        var cnRequests = 0;
        var deviceRequests = 0;
        using var cnClient = Client((_, _) =>
        {
            cnRequests++;
            throw new InvalidOperationException("Wrong region.");
        });
        using var osClient = Client((_, _) =>
        {
            requests++;
            var response = Json("""{"retcode":0,"data":{"cookie_token":"v2_cookie","uid":"123456"}}""");
            response.StatusCode = status;
            if (header.Length > 0)
            {
                response.Headers.Add(header, "SECRET_CHALLENGE");
            }
            return Task.FromResult(response);
        });
        var cnPassport = new PassportClient(cnClient, _ =>
        {
            deviceRequests++;
            throw new InvalidOperationException("Wrong region.");
        });
        using var service = Service(cnClient, cnPassport, osClient);

        Assert.Null(await service.RefreshCookieAsync(Cookies(), ServerType.Os, isManual: true));
        Assert.Equal(0, cnRequests);
        Assert.Equal(0, deviceRequests);
        Assert.Equal(1, requests);
    }

    [Fact]
    public async Task AccountMismatchStopsBeforeFetchingLtoken()
    {
        var requests = 0;
        var cnRequests = 0;
        var deviceRequests = 0;
        using var cnClient = Client((_, _) =>
        {
            cnRequests++;
            throw new InvalidOperationException("Wrong region.");
        });
        using var osClient = Client((_, _) =>
        {
            requests++;
            return Task.FromResult(Json("""{"retcode":0,"data":{"cookie_token":"v2_cookie","uid":"other"}}"""));
        });
        var cnPassport = new PassportClient(cnClient, _ =>
        {
            deviceRequests++;
            throw new InvalidOperationException("Wrong region.");
        });
        using var service = Service(cnClient, cnPassport, osClient);

        Assert.Null(await service.RefreshCookieAsync(Cookies(), ServerType.Os, isManual: true));
        Assert.Equal(0, cnRequests);
        Assert.Equal(0, deviceRequests);
        Assert.Equal(1, requests);
    }

    [Theory]
    [InlineData(true, "{\"retcode\":0,\"data\":{\"cookie_token\":\"v2_cookie\",\"uid\":\"123456\"}}", "v2_cookie")]
    [InlineData(false, "{\"retcode\":0,\"data\":{\"ltoken\":\"v2_ltoken\"}}", "v2_ltoken")]
    [InlineData(true, "{\"data\":{\"cookie_token\":\"v2_cookie\"}}", "")]
    [InlineData(false, "{\"data\":{\"ltoken\":\"v2_ltoken\"}}", "")]
    [InlineData(true, "{\"retcode\":0,\"data\":{\"cookie_token\":\"v2_cookie\",\"uid\":\"other\"}}", "")]
    public async Task OverseasLoginExchangeValidatesCredentials(bool cookieToken, string response, string expected)
    {
        using var client = Client((_, _) => Task.FromResult(Json(response)));
        var passport = new OverseaPassportClient(client);

        var result = cookieToken
            ? await passport.GetCookieAccountInfoBySTokenAsync(Stoken, Mid, Aid)
            : await passport.GetLTokenBySTokenAsync(Stoken, Mid, Aid);

        Assert.Equal(expected, result);
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(false, true)]
    [InlineData(null, true)]
    [InlineData(true, false)]
    [InlineData(false, false)]
    public async Task RefreshReportsSuccessOnlyAfterCommitAndKeepsConcurrentReload(bool? commitAccepted, bool manual)
    {
        using var cnClient = Client((_, _) => Task.FromResult(Json("""{"retcode":-100}""")));
        using var osClient = Client((request, _) =>
            Task.FromResult(Json(request.RequestUri!.AbsolutePath.EndsWith("getCookieAccountInfoBySToken")
                ? """{"retcode":0,"data":{"cookie_token":"v2_new_cookie","uid":"123456"}}"""
                : """{"retcode":0,"data":{"ltoken":"v2_new_ltoken"}}""")));
        var cnPassport = new PassportClient(cnClient, _ => throw new InvalidOperationException("Not used"));
        using var service = Service(cnClient, cnPassport, osClient);

        var initial = Cookies();
        var concurrentReplacement = new Dictionary<string, string>(initial) { ["cookie_token_v2"] = "v2_concurrent" };
        int loadCount = 0;

        var messages = new List<NotificationMessage>();
        WeakReferenceMessenger.Default.Register<NotificationMessage>(messages, (_, message) => messages.Add(message));
        try
        {
            bool notifiedBeforeCommit = false;
            var result = await service.RefreshAccountCookiesWithStatusAsync(
                "os_test_status",
                () => Task.FromResult<Dictionary<string, string>?>(++loadCount == 1 ? initial : concurrentReplacement),
                (_, _) =>
                {
                    notifiedBeforeCommit = messages.Any(m => m.Type == NotificationType.Success);
                    return Task.FromResult(commitAccepted ?? throw new IOException("storage failure"));
                },
                ServerType.Os, isManual: manual, forceRefresh: true);

            Assert.False(notifiedBeforeCommit);
            Assert.Equal(commitAccepted == true, result.Saved);
            if (commitAccepted == null)
                Assert.Null(result.Cookies);
            else
                Assert.Equal(commitAccepted.Value ? "v2_new_cookie" : "v2_concurrent", result.Cookies!["cookie_token_v2"]);

            if (!manual)
            {
                Assert.Empty(messages);
                return;
            }
            var terminal = Assert.Single(messages, m => m.Type != NotificationType.Warning);
            Assert.Equal(commitAccepted == true ? NotificationType.Success : NotificationType.Error, terminal.Type);
        }
        finally
        {
            WeakReferenceMessenger.Default.UnregisterAll(messages);
        }
    }

    private static TokenRefreshService Service(HttpClient cnClient, PassportClient cnPassport, HttpClient osClient) =>
        new(cnClient, cnPassport, new OverseaPassportClient(osClient));

    private static Dictionary<string, string> Cookies() => new()
    {
        ["stoken"] = Stoken,
        ["mid"] = Mid,
        ["stuid"] = Aid,
        ["cookie_token"] = "old_cookie",
        ["account_id"] = Aid,
        ["ltoken_v2"] = "old_ltoken",
        ["ltuid_v2"] = Aid,
        ["unrelated"] = "keep",
    };

    private static HttpResponseMessage Json(string body) => new(HttpStatusCode.OK)
    {
        Content = new StringContent(body, Encoding.UTF8, "application/json"),
    };

    private static HttpClient Client(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send) =>
        new(new Handler(send));

    private sealed class Handler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> _send;

        public Handler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send)
        {
            _send = send;
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,
            CancellationToken cancellationToken) => _send(request, cancellationToken);
    }

}
