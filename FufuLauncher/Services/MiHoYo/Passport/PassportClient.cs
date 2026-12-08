/*
Copyright (c) FufuLauncher Dev Team. All rights reserved.
Licensed under the MIT License.
*/

using System.Text;
using System.Text.Json;
using FufuLauncher.Constants;
using FufuLauncher.Models.MiHoYo.Identity;
using FufuLauncher.Models.MiHoYo.Passport;
using FufuLauncher.Services.MiHoYo.Networking;

namespace FufuLauncher.Services.MiHoYo.Passport;

public sealed class PassportClient
{
    private const string AigisHeader = "X-Rpc-Aigis";

    private static readonly HttpClient SharedHttpClient = new(new HttpClientHandler { UseCookies = false })
    {
        Timeout = TimeSpan.FromSeconds(30),
    };

    private readonly HttpClient _httpClient;
    private readonly PassportTokenExchange _tokenExchange;
    private readonly Func<CancellationToken, Task<DeviceIdentity>> _getDevice;

    public PassportClient(AccountIdentityService identity) : this(SharedHttpClient, identity.GetDeviceAsync)
    {
    }

    internal PassportClient(HttpClient httpClient, Func<CancellationToken, Task<DeviceIdentity>> getDevice)
    {
        _httpClient = httpClient;
        _tokenExchange = new(httpClient);
        _getDevice = getDevice;
    }

    internal Task<DeviceIdentity> GetDeviceAsync(CancellationToken token = default) => _getDevice(token);

    public async Task<(string? Aigis, PassportResponse<MobileCaptcha> Response)> CreateLoginCaptchaAsync(
        string mobile, string? aigis, CancellationToken token = default)
    {
        var data = new Dictionary<string, string>
        {
            ["area_code"] = PassportRsaCrypto.EncryptCn("+86"),
            ["mobile"] = PassportRsaCrypto.EncryptCn(mobile),
        };

        using var request = CreateCnJsonRequest(HttpMethod.Post, ApiEndpoints.AccountCreateLoginCaptchaUrl, data,
            aigis, await GetDeviceAsync(token).ConfigureAwait(false));
        using HttpResponseMessage response = await _httpClient.SendAsync(request, token).ConfigureAwait(false);
        PassportResponse<MobileCaptcha> body =
            await PassportHttpUtil.DeserializeAsync<MobileCaptcha>(response, token).ConfigureAwait(false);
        return (PassportHttpUtil.GetSingleHeader(response, AigisHeader), body);
    }

    public async Task<PassportResponse<LoginResult>> LoginByMobileCaptchaAsync(
        string actionType, string mobile, string captcha, string? aigis, CancellationToken token = default)
    {
        var data = new Dictionary<string, string>
        {
            ["area_code"] = PassportRsaCrypto.EncryptCn("+86"),
            ["action_type"] = actionType,
            ["captcha"] = captcha,
            ["mobile"] = PassportRsaCrypto.EncryptCn(mobile),
        };

        using var request = CreateCnJsonRequest(HttpMethod.Post, ApiEndpoints.AccountLoginByMobileCaptchaUrl, data,
            aigis, await GetDeviceAsync(token).ConfigureAwait(false));
        using HttpResponseMessage response = await _httpClient.SendAsync(request, token).ConfigureAwait(false);
        return await PassportHttpUtil.DeserializeAsync<LoginResult>(response, token).ConfigureAwait(false);
    }

    public async Task<string> GetLTokenBySTokenAsync(string stoken, string mid, string aid,
        CancellationToken token = default)
    {
        var device = await GetDeviceAsync(token).ConfigureAwait(false);
        return await _tokenExchange.GetLTokenAsync(stoken, mid, aid, device, token).ConfigureAwait(false);
    }

    public async Task<string> GetCookieAccountInfoBySTokenAsync(string stoken, string mid, string aid,
        CancellationToken token = default)
    {
        var device = await GetDeviceAsync(token).ConfigureAwait(false);
        return await _tokenExchange.GetCookieTokenAsync(stoken, mid, aid, device, token).ConfigureAwait(false);
    }

    internal Task<Dictionary<string, string>?> ExchangeWebCookiesAsync(string stoken, string mid, string aid,
        DeviceIdentity device, CancellationToken token = default)
        => _tokenExchange.ExchangeWebCookiesAsync(stoken, mid, aid, device, token);

    private static HttpRequestMessage CreateCnJsonRequest(HttpMethod method, string url, Dictionary<string, string> data,
        string? aigis, DeviceIdentity device)
    {
        string body = JsonSerializer.Serialize(data);
        var request = new HttpRequestMessage(method, url);
        request.Content = new StringContent(body, Encoding.UTF8, "application/json");
        MiHoYoHeaderFactory.ApplyCnPassportHeaders(request, body, aigis, cookie: null, device);
        return request;
    }
}
