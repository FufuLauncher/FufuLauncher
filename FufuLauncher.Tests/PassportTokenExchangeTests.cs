using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using FufuLauncher.Models.MiHoYo.Identity;
using FufuLauncher.Services.MiHoYo.Passport;
using Xunit;

namespace FufuLauncher.Tests;

public sealed class PassportTokenExchangeTests
{
    private static readonly DeviceIdentity Device = new("test-device", "test-bbs-device", "test-fp",
        "Test Device", "12", "Test Model", DateTimeOffset.UnixEpoch);
    private const string Stoken = "v2_TEST_STOKEN";
    private const string Mid = "TEST_MID";
    private const string Aid = "123456";

    [Fact]
    public async Task V2RefreshUsesSessionExchangeAndSignsTheExactBody()
    {
        var types = new List<int>();
        var lifecycles = new List<string>();
        using var client = Client(async (request, _) =>
        {
            // The legacy endpoint is the regression trigger observed in issue #422.
            if (request.RequestUri!.AbsolutePath.Contains("/auth/api/"))
            {
                return Json("""{"retcode":-464,"message":"use newer product"}""");
            }
            Assert.Equal(HttpMethod.Post, request.Method);
            Assert.Equal("https://passport-api.mihoyo.com/account/ma-cn-session/app/exchange",
                request.RequestUri.ToString());
            Assert.Empty(request.RequestUri.Query);
            Assert.False(request.Headers.Contains("Cookie"));
            Assert.Equal("application/json", request.Content!.Headers.ContentType!.MediaType);
            var body = await request.Content.ReadAsStringAsync();
            using var json = JsonDocument.Parse(body);
            Assert.Equal(1, json.RootElement.GetProperty("src_token").GetProperty("token_type").GetInt32());
            Assert.Equal(Stoken, json.RootElement.GetProperty("src_token").GetProperty("token").GetString());
            Assert.Equal(Mid, json.RootElement.GetProperty("mid").GetString());
            var type = json.RootElement.GetProperty("dst_token_type").GetInt32();
            types.Add(type);

            Assert.Equal("bll8iq97cem8", Header(request, "x-rpc-app_id"));
            Assert.Equal("2", Header(request, "x-rpc-client_type"));
            Assert.Equal("2.106.2", Header(request, "x-rpc-app_version"));
            Assert.Contains("miHoYoBBS/2.106.2", request.Headers.UserAgent.ToString());
            Assert.Equal("2.44.0", Header(request, "x-rpc-sdk_version"));
            Assert.Equal("2.44.0", Header(request, "x-rpc-account_version"));
            Assert.Equal(Device.DeviceId, Header(request, "x-rpc-device_id"));
            Assert.Equal(Device.DeviceFp, Header(request, "x-rpc-device_fp"));
            lifecycles.Add(Header(request, "x-rpc-lifecycle_id"));

            var ds = Header(request, "DS").Split(',');
            Assert.Equal(3, ds.Length);
            Assert.InRange(int.Parse(ds[1]), 100000, 999999);
            var signed = $"salt=JwYDpKvLj6MrMqqYU6jTKF17KNO2PXoS&t={ds[0]}&r={ds[1]}&b={body}&q=";
            Assert.Equal(Convert.ToHexString(MD5.HashData(Encoding.UTF8.GetBytes(signed))).ToLowerInvariant(), ds[2]);
            return Json(Success(type));
        });

        var cookies = await new PassportTokenExchange(client).ExchangeWebCookiesAsync(Stoken, Mid, Aid, Device);

        Assert.NotNull(cookies);
        Assert.Equal(new[] { 4, 2 }, types);
        Assert.Single(lifecycles.Distinct());
        Assert.Equal(6, cookies.Count);
        Assert.Equal("v2_cookie", cookies["cookie_token_v2"]);
        Assert.Equal("v2_ltoken", cookies["ltoken_v2"]);
        Assert.Equal(Aid, cookies["account_id_v2"]);
        Assert.Equal(Aid, cookies["ltuid_v2"]);
        Assert.Equal(Mid, cookies["account_mid_v2"]);
        Assert.Equal(Mid, cookies["ltmid_v2"]);
    }

    [Theory]
    [InlineData("{\"retcode\":-464}")]
    [InlineData("{\"retcode\":-100}")]
    [InlineData("{\"retcode\":0,\"data\":null}")]
    [InlineData("{\"retcode\":0,\"data\":{}}")]
    [InlineData("{\"retcode\":0,\"data\":{\"token\":{\"token_type\":4,\"token\":\"\"}}}")]
    [InlineData("{\"retcode\":0,\"data\":{\"token\":{\"token_type\":2,\"token\":\"v2_wrong_type\"}}}")]
    [InlineData("{\"retcode\":0,\"data\":{\"token\":{\"token_type\":4,\"token\":\"v1_wrong_format\"}}}")]
    [InlineData("{\"data\":{\"token\":{\"token_type\":4,\"token\":\"v2_missing_retcode\"}}}")]
    [InlineData("not json")]
    [InlineData("null")]
    public async Task InvalidExchangeReturnsNoReplacementAndDoesNotRetryLegacy(string response)
    {
        var requests = 0;
        using var client = Client((_, _) =>
        {
            requests++;
            return Task.FromResult(Json(response));
        });
        var cookies = await new PassportTokenExchange(client).ExchangeWebCookiesAsync(Stoken, Mid, Aid, Device);
        Assert.Null(cookies);
        Assert.Equal(1, requests);
    }

    [Theory]
    [InlineData("other-account", Mid)]
    [InlineData(Aid, "other-mid")]
    public async Task TokensForAnotherAccountAreRejected(string aid, string mid)
    {
        using var client = Client((_, _) => Task.FromResult(Json(Success(4, aid, mid))));
        Assert.Null(await new PassportTokenExchange(client).ExchangeWebCookiesAsync(Stoken, Mid, Aid, Device));
    }

    [Fact]
    public async Task FailureOfTheSecondExchangeDoesNotReturnPartialCookies()
    {
        var requests = 0;
        using var client = Client((_, _) => Task.FromResult(Json(++requests == 1 ? Success(4) : "{\"retcode\":-100}")));
        Assert.Null(await new PassportTokenExchange(client).ExchangeWebCookiesAsync(Stoken, Mid, Aid, Device));
        Assert.Equal(2, requests);
    }

    [Theory]
    [InlineData(2)]
    [InlineData(4)]
    public async Task SingleTokenExchangeAcceptsAResponseWithoutOptionalUserInfo(int type)
    {
        using var client = Client((_, _) => Task.FromResult(Json(JsonSerializer.Serialize(new
        {
            retcode = 0,
            data = new
            {
                token = new
                {
                    token_type = type,
                    token = "v2_valid_token"
                }
            },
        }))));
        var exchange = new PassportTokenExchange(client);
        var value = type == 2
            ? await exchange.GetLTokenAsync(Stoken, Mid, Aid, Device)
            : await exchange.GetCookieTokenAsync(Stoken, Mid, Aid, Device);
        Assert.Equal("v2_valid_token", value);
    }

    [Theory]
    [InlineData(HttpStatusCode.Forbidden, false)]
    [InlineData(HttpStatusCode.OK, true)]
    public async Task HttpRejectionOrVerificationCannotBeTreatedAsSuccess(HttpStatusCode status, bool aigis)
    {
        using var client = Client((_, _) =>
        {
            var response = Json(Success(4));
            response.StatusCode = status;
            if (aigis)
            {
                response.Headers.Add("x-rpc-aigis", "TEST_CHALLENGE_SECRET");
            }
            return Task.FromResult(response);
        });
        Assert.Null(await new PassportTokenExchange(client).ExchangeWebCookiesAsync(Stoken, Mid, Aid, Device));
    }

    [Fact]
    public async Task LegacyStokenKeepsExistingGetExchangeAndCookieMapping()
    {
        var requests = 0;
        using var client = Client((request, _) =>
        {
            requests++;
            Assert.Equal(HttpMethod.Get, request.Method);
            Assert.Equal($"mid={Mid}; stoken=legacy-stoken; stuid={Aid}", Header(request, "Cookie"));
            Assert.Contains("/account/auth/api/", request.RequestUri!.AbsolutePath);
            return Task.FromResult(Json(request.RequestUri.AbsolutePath.EndsWith("getCookieAccountInfoBySToken")
                ? "{\"retcode\":0,\"data\":{\"cookie_token\":\"legacy-cookie\",\"uid\":\"123456\"}}"
                : "{\"retcode\":0,\"data\":{\"ltoken\":\"legacy-ltoken\"}}"));
        });
        var cookies = await new PassportTokenExchange(client).ExchangeWebCookiesAsync("legacy-stoken", Mid, Aid, Device);
        Assert.NotNull(cookies);
        Assert.Equal(2, requests);
        Assert.Equal("legacy-cookie", cookies["cookie_token"]);
        Assert.Equal("legacy-ltoken", cookies["ltoken"]);
        Assert.Equal(Aid, cookies["account_id"]);
        Assert.Equal(Aid, cookies["ltuid"]);
    }

    [Fact]
    public async Task CancellationPropagatesWithoutRetrying()
    {
        using var cancellation = new CancellationTokenSource();
        var requests = 0;
        using var client = Client((_, token) =>
        {
            requests++;
            cancellation.Cancel();
            token.ThrowIfCancellationRequested();
            return Task.FromResult(Json(Success(4)));
        });
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            new PassportTokenExchange(client).ExchangeWebCookiesAsync(Stoken, Mid, Aid, Device, cancellation.Token));
        Assert.Equal(1, requests);
    }

    private static string Header(HttpRequestMessage request, string name) =>
        Assert.Single(request.Headers.GetValues(name));

    private static string Success(int type, string aid = Aid, string mid = Mid) => JsonSerializer.Serialize(new
    {
        retcode = 0,
        data = new
        {
            token = new
            {
                token_type = type,
                token = type == 4 ? "v2_cookie" : "v2_ltoken"
            },
            user_info = new
            {
                aid,
                mid
            },
        },
    });

    private static HttpResponseMessage Json(string body) => new(HttpStatusCode.OK)
    {
        Content = new StringContent(body, Encoding.UTF8, "application/json"),
    };

    private static HttpClient Client(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send)
        => new(new Handler(send));

    private sealed class Handler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> _send;

        public Handler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send)
        {
            _send = send;
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,
            CancellationToken cancellationToken)
            => _send(request, cancellationToken);
    }
}
