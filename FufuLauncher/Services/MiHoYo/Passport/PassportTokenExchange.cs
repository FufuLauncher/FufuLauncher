/*
Copyright (c) FufuLauncher Dev Team. All rights reserved.
Licensed under the MIT License.
*/

using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using FufuLauncher.Constants;
using FufuLauncher.Constants.MiHoYo;
using FufuLauncher.Helpers;
using FufuLauncher.Models.MiHoYo.Identity;
using FufuLauncher.Models.MiHoYo.Passport;
using FufuLauncher.Services.MiHoYo.Networking;

namespace FufuLauncher.Services.MiHoYo.Passport;

// Shared by QR login, manual refresh and game-record credential renewal.
internal sealed class PassportTokenExchange
{
    private const int LTokenType = 2;
    private const int CookieTokenType = 4;
    private readonly HttpClient _httpClient;
    private readonly string _lifecycleId = Convert.ToHexString(RandomNumberGenerator.GetBytes(5)).ToLowerInvariant();

    internal PassportTokenExchange(HttpClient httpClient)
    {
        _httpClient = httpClient;
    }

    internal async Task<Dictionary<string, string>?> ExchangeWebCookiesAsync(string stoken, string mid, string aid,
        DeviceIdentity device, CancellationToken token = default)
    {
        var cookieToken = await GetCookieTokenAsync(stoken, mid, aid, device, token)
            .ConfigureAwait(false);
        if (cookieToken.Length == 0)
        {
            return null;
        }

        var ltoken = await GetLTokenAsync(stoken, mid, aid, device, token).ConfigureAwait(false);
        if (ltoken.Length == 0)
        {
            return null;
        }

        var cookies = new Dictionary<string, string>();
        AddToken(ltoken, "ltoken", "ltuid", "ltmid_v2");
        AddToken(cookieToken, "cookie_token", "account_id", "account_mid_v2");
        return cookies;

        void AddToken(string value, string tokenName, string uidName, string midName)
        {
            var suffix = value.StartsWith("v2_", StringComparison.Ordinal) ? "_v2" : "";
            cookies[tokenName + suffix] = value;
            cookies[uidName + suffix] = aid;
            if (suffix.Length > 0)
            {
                cookies[midName] = mid;
            }
        }
    }

    internal async Task<string> GetLTokenAsync(string stoken, string mid, string aid, DeviceIdentity device,
        CancellationToken token = default)
    {
        if (stoken.StartsWith("v2_", StringComparison.Ordinal))
        {
            return await ExchangeSessionTokenAsync(stoken, mid, aid, LTokenType, device, token)
                .ConfigureAwait(false);
        }

        const string step = "getLTokenBySToken";
        using var request = CreateLegacyRequest(ApiEndpoints.GetLTokenBySTokenUrl, stoken, mid, aid, device);
        var login = await SendAsync<LTokenWrapper>(request, step, token).ConfigureAwait(false);
        if (login != null && string.IsNullOrEmpty(login.LToken))
        {
            DebugLog.Info("PassportTokenExchange", $"{step}: missing ltoken");
        }
        return login?.LToken ?? string.Empty;
    }

    internal async Task<string> GetCookieTokenAsync(string stoken, string mid, string aid, DeviceIdentity device,
        CancellationToken token = default)
    {
        if (stoken.StartsWith("v2_", StringComparison.Ordinal))
        {
            return await ExchangeSessionTokenAsync(stoken, mid, aid, CookieTokenType, device, token)
                .ConfigureAwait(false);
        }

        const string step = "getCookieAccountInfoBySToken";
        using var request = CreateLegacyRequest(ApiEndpoints.GetCookieAccountInfoBySTokenUrl, stoken, mid, aid, device);
        var account = await SendAsync<UidCookieToken>(request, step, token).ConfigureAwait(false);
        if (account == null)
        {
            return string.Empty;
        }
        if (!string.IsNullOrEmpty(account.Uid) && account.Uid != aid)
        {
            DebugLog.Info("PassportTokenExchange", $"{step}: account mismatch");
            return string.Empty;
        }
        if (string.IsNullOrEmpty(account.CookieToken))
        {
            DebugLog.Info("PassportTokenExchange", $"{step}: missing cookie token");
        }
        return account.CookieToken ?? string.Empty;
    }

    private async Task<string> ExchangeSessionTokenAsync(string stoken, string mid, string aid, int tokenType,
        DeviceIdentity device, CancellationToken token)
    {
        var step = tokenType == LTokenType ? "session_exchange_ltoken" : "session_exchange_cookie_token";
        var body = JsonSerializer.Serialize(new
        {
            dst_token_type = tokenType,
            src_token = new
            {
                token = stoken,
                token_type = 1,
            },
            mid,
        });
        using var request = new HttpRequestMessage(HttpMethod.Post, ApiEndpoints.PassportSessionExchangeUrl)
        {
            Content = new StringContent(body, Encoding.UTF8, "application/json"),
        };
        ApplySessionHeaders(request, body, device);

        var result = await SendAsync<LoginResult>(request, step, token).ConfigureAwait(false);
        if (result == null)
        {
            return string.Empty;
        }
        if (result.Token == null || string.IsNullOrWhiteSpace(result.Token.Token))
        {
            DebugLog.Info("PassportTokenExchange", $"{step}: missing token");
            return string.Empty;
        }
        if (result.Token.TokenType != tokenType || !result.Token.Token.StartsWith("v2_", StringComparison.Ordinal))
        {
            DebugLog.Info("PassportTokenExchange", $"{step}: unexpected token type");
            return string.Empty;
        }
        if (result.UserInfo != null
            && ((!string.IsNullOrEmpty(result.UserInfo.Aid) && result.UserInfo.Aid != aid)
                || (!string.IsNullOrEmpty(result.UserInfo.Mid) && result.UserInfo.Mid != mid)))
        {
            DebugLog.Info("PassportTokenExchange", $"{step}: account mismatch");
            return string.Empty;
        }
        return result.Token.Token;
    }

    private void ApplySessionHeaders(HttpRequestMessage request, string body, DeviceIdentity device)
    {
        request.Headers.TryAddWithoutValidation(HeaderNames.Accept, "application/json");
        request.Headers.TryAddWithoutValidation(HeaderNames.UserAgent, UserAgents.PassportExchange);
        request.Headers.TryAddWithoutValidation(HeaderNames.RpcAppId, AppIds.Passport);
        request.Headers.TryAddWithoutValidation(HeaderNames.RpcAppVersion, HeaderVersions.PassportExchangeAppVersion);
        request.Headers.TryAddWithoutValidation(HeaderNames.RpcClientType, ClientTypes.AndroidApp);
        request.Headers.TryAddWithoutValidation(HeaderNames.RpcGameBiz, GameBizValues.BbsCn);
        request.Headers.TryAddWithoutValidation(HeaderNames.RpcSdkVersion, HeaderVersions.PassportExchangeSdkVersion);
        request.Headers.TryAddWithoutValidation(HeaderNames.RpcAccountVersion, HeaderVersions.PassportExchangeSdkVersion);
        request.Headers.TryAddWithoutValidation(HeaderNames.RpcLifecycleId, _lifecycleId);
        MiHoYoHeaderFactory.ApplyDeviceIdentityHeaders(request, device, device.DeviceId);
        // Sign the exact JSON bytes sent above, using the session endpoint's numeric DS nonce.
        request.Headers.TryAddWithoutValidation(HeaderNames.DS,
            MiHoYoHeaderFactory.CalculateDs2(HeaderSalts.PassportProd, body: body));
    }

    private static HttpRequestMessage CreateLegacyRequest(string url, string stoken, string mid, string aid,
        DeviceIdentity device)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, url);
        MiHoYoHeaderFactory.ApplyCnPassportHeaders(request, string.Empty, aigis: null,
            $"mid={mid}; stoken={stoken}; stuid={aid}", device);
        return request;
    }

    private async Task<T?> SendAsync<T>(HttpRequestMessage request, string step, CancellationToken token)
        where T : class
    {
        using var response = await _httpClient.SendAsync(request, token).ConfigureAwait(false);
        var aigis = response.Headers.Contains(HeaderNames.RpcAigis);
        DebugLog.Info("PassportTokenExchange", $"{step}: HTTP={(int)response.StatusCode}, aigis={aigis}");
        if (!response.IsSuccessStatusCode || aigis)
        {
            return null;
        }
        return await PassportHttpUtil.DeserializeExchangeAsync<T>(response, token).ConfigureAwait(false);
    }
}
