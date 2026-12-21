/*
Copyright (c) FufuLauncher Dev Team. All rights reserved.
Licensed under the MIT License.
*/

using System.Text.Json;
using FufuLauncher.Constants;
using FufuLauncher.Constants.MiHoYo;
using FufuLauncher.Helpers;
using FufuLauncher.Services.MiHoYo.Networking;
using FufuLauncher.Services.MiHoYo.Transport;

namespace FufuLauncher.Services.MiHoYo.DailyNote;

public sealed class OverseaGameRecordClient
{
    private static readonly HttpClient _httpClient = new(new HttpClientHandler { UseCookies = false })
    {
        Timeout = TimeSpan.FromSeconds(15),
    };

    private static readonly string[] CandidateBases =
    [
        ApiEndpoints.OverseaEventGameRecordApiBase,
        ApiEndpoints.OverseaGameRecordApiBase,
    ];

    private readonly string _deviceId = Guid.NewGuid().ToString("D");

    public async Task<string> GetDailyNoteRawAsync(
        string uid, string region, IReadOnlyDictionary<string, string> cookies, CancellationToken token = default)
    {
        string roleQuery = $"role_id={Uri.EscapeDataString(uid)}&server={Uri.EscapeDataString(region)}";
        string lastJson = string.Empty;

        for (int i = 0; i < CandidateBases.Length; i++)
        {
            string baseUrl = CandidateBases[i];
            bool hasNext = i + 1 < CandidateBases.Length;
            try
            {
                await GetAsync($"{baseUrl}/index?{roleQuery}", cookies, token).ConfigureAwait(false);
                lastJson = await GetAsync($"{baseUrl}/dailyNote?{roleQuery}", cookies, token).ConfigureAwait(false);
            }
            catch (HttpRequestException) when (hasNext)
            {
                continue;
            }
            catch (TaskCanceledException) when (hasNext && !token.IsCancellationRequested)
            {
                continue;
            }

            int retcode = ReadRetcode(lastJson);
            if (retcode == 0 || retcode is -100 or 10001 or 1034 or -110)
            {
                return lastJson;
            }
        }

        return lastJson;
    }

    public async Task<DailyNoteCardData> GetDailyNoteAsync(
        string uid, string region, IReadOnlyDictionary<string, string> cookies, CancellationToken token = default)
    {
        string json = await GetDailyNoteRawAsync(uid, region, cookies, token).ConfigureAwait(false);
        return DailyNoteParser.Parse(json);
    }

    private async Task<string> GetAsync(
        string url, IReadOnlyDictionary<string, string> cookies, CancellationToken token)
    {
        string cookieStr = BbsRequestBuilder.BuildCookieString(cookies, BbsRequestBuilder.CookieMode.Cookie);

        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        MiHoYoHeaderFactory.ApplyHoyolabWebHeaders(
            request,
            cookieStr,
            _deviceId,
            includeDs: true,
            language: HoyolabLanguageHelper.GetLanguageCode());

        using HttpResponseMessage response = await _httpClient.SendAsync(request, token).ConfigureAwait(false);
        return await response.Content.ReadAsStringAsync(token).ConfigureAwait(false);
    }

    private static int ReadRetcode(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("retcode", out var rc))
                return -1;

            if (rc.ValueKind == JsonValueKind.Number && rc.TryGetInt32(out int code))
                return code;

            if (rc.ValueKind == JsonValueKind.String && int.TryParse(rc.GetString(), out int parsed))
                return parsed;

            return -1;
        }
        catch (JsonException)
        {
            return -1;
        }
    }
}