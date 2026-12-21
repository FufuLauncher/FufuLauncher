/*
Copyright (c) FufuLauncher Dev Team. All rights reserved.
Licensed under the MIT License.
*/

using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using FufuLauncher.Constants;
using FufuLauncher.Constants.MiHoYo;
using FufuLauncher.Helpers;
using FufuLauncher.Models.Genshin;
using FufuLauncher.Services.MiHoYo.Networking;
using MihoyoBBS;

namespace FufuLauncher.Services;

public class GenshinApiClient
{
    private const string CnUserAgent =
        "Mozilla/5.0 (Linux; Android 13; Pixel 5 Build/TQ3A.230901.001; wv) AppleWebKit/537.36 (KHTML, like Gecko) Version/4.0 Chrome/118.0.0.0 Mobile Safari/537.36 miHoYoBBS/" + HeaderVersions.PcWebCn;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        NumberHandling = JsonNumberHandling.AllowReadingFromString
    };

    private readonly string _deviceId = Guid.NewGuid().ToString("D");
    private readonly HttpClient _httpClient;

    public GenshinApiClient(HttpClient? httpClient = null)
    {
        _httpClient = httpClient ?? new HttpClient(new HttpClientHandler
        {
            UseCookies = false,
            AllowAutoRedirect = false
        });
    }

    public Task<TravelersDiarySummary> GetTravelersDiarySummaryAsync(string uid, string cookie, string region,
        int month = 0, CancellationToken cancellationToken = default)
    {
        var url = region.StartsWith("os_", StringComparison.Ordinal)
            ? $"{ApiEndpoints.TravelersDiaryMonthInfoOsUrl}?month={month}"
            : $"{ApiEndpoints.TravelersDiaryMonthInfoUrl}?month={month}";
        return SendAsync<TravelersDiarySummary>(url, uid, cookie, region, cancellationToken);
    }

    internal const int DiaryPageSize = 100;

    public Task<TravelersDiaryDetail> GetTravelersDiaryDetailAsync(TravelersDiarySummary summary, string cookie,
        DiaryCurrency currency, int page, CancellationToken cancellationToken = default)
    {
        var month = summary.DataMonth;
        var url = summary.Region.StartsWith("os_", StringComparison.Ordinal)
            ? $"{ApiEndpoints.TravelersDiaryMonthDetailOsUrl}?month={month}&current_page={page}&type={(int)currency}"
            : $"{ApiEndpoints.TravelersDiaryMonthDetailUrl}?page={page}&month={month}&limit={DiaryPageSize}&type={(int)currency}";
        return SendAsync<TravelersDiaryDetail>(url, summary.Uid.ToString(), cookie, summary.Region, cancellationToken);
    }

    private HttpRequestMessage CreateRequest(string url, string uid, string cookie, string region)
    {
        if (region.StartsWith("os_", StringComparison.Ordinal))
        {
            var language = HoyolabLanguageHelper.GetLanguageCode();
            var request = new HttpRequestMessage(HttpMethod.Get, $"{url}&region={region}&uid={uid}&lang={language}");
            MiHoYoHeaderFactory.ApplyHoyolabWebHeaders(request, cookie, _deviceId, language: language);
            return request;
        }

        url += $"&bind_uid={uid}&bind_region={region}&bbs_presentation_style=fullscreen&bbs_auth_required=true&utm_source=bbs&utm_medium=mys&utm_campaign=icon";
        var cnRequest = new HttpRequestMessage(HttpMethod.Get, url);
        var query = cnRequest.RequestUri!.Query.TrimStart('?');
        var sortedQuery = string.Join("&", query.Split('&').Order(StringComparer.Ordinal));
        cnRequest.Headers.Add(HeaderNames.Cookie, cookie);
        cnRequest.Headers.Add(HeaderNames.RpcAppVersion, HeaderVersions.PcWebCn);
        cnRequest.Headers.Add(HeaderNames.RpcClientType, ClientTypes.PcWeb);
        cnRequest.Headers.Add(HeaderNames.RpcDeviceId, _deviceId);
        cnRequest.Headers.Add(HeaderNames.DS, MiHoYoHeaderFactory.CalculateDs2(HeaderSalts.CnX4, sortedQuery));
        cnRequest.Headers.Add(HeaderNames.Referer, ApiEndpoints.WebstaticRefererUrl + "/");
        cnRequest.Headers.Add("X-Requested-With", "com.mihoyo.hyperion");
        cnRequest.Headers.UserAgent.ParseAdd(CnUserAgent);
        return cnRequest;
    }

    private async Task<T> SendAsync<T>(string url, string uid, string cookie, string region,
        CancellationToken cancellationToken) where T : class
    {
        using var request = CreateRequest(url, uid, cookie, region);
        using var response = await _httpClient.SendAsync(request, cancellationToken).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        var result = await response.Content.ReadFromJsonAsync<ApiResponse<T>>(JsonOptions, cancellationToken)
            .ConfigureAwait(false);
        if (result == null)
            throw new InvalidOperationException("Status_RequestFailed".GetLocalized());
        if (result.RetCode != 0)
            throw new InvalidOperationException(string.Format("GenshinData_DiaryRequestFailed_Format".GetLocalized(),
                result.RetCode, result.Message));

        return result.Data ?? throw new InvalidOperationException("Status_RequestFailed".GetLocalized());
    }
}
