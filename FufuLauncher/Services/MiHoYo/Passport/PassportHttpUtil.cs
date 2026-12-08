/*
Copyright (c) FufuLauncher Dev Team. All rights reserved.
Licensed under the MIT License.
*/

using System.Text.Json;
using System.Text.Json.Serialization;
using FufuLauncher.Helpers;
using FufuLauncher.Models.MiHoYo.Passport;

namespace FufuLauncher.Services.MiHoYo.Passport;

internal static class PassportHttpUtil
{
    public static string? GetSingleHeader(HttpResponseMessage response, string headerName)
    {
        return response.Headers.TryGetValues(headerName, out IEnumerable<string>? values)
            ? values.FirstOrDefault()
            : null;
    }

    public static async Task<PassportResponse<TData>> DeserializeAsync<TData>(HttpResponseMessage response,
        CancellationToken token)
    {
        string json = await response.Content.ReadAsStringAsync(token).ConfigureAwait(false);
        try
        {
            return JsonSerializer.Deserialize<PassportResponse<TData>>(json)
                   ?? CreateFailure<TData>("Passport_ParseResponseFailed".GetLocalized());
        }
        catch (JsonException ex)
        {
            DebugLog.Info("PassportHttpUtil", $"[Passport] Failed to parse response: {ex.Message}");
            return CreateFailure<TData>(string.Format("Passport_ParseResponseFailedDetail_Format".GetLocalized(), ex.Message));
        }
    }

    public static async Task<PassportResponse> DeserializeAsync(HttpResponseMessage response, CancellationToken token)
    {
        string json = await response.Content.ReadAsStringAsync(token).ConfigureAwait(false);
        try
        {
            return JsonSerializer.Deserialize<PassportResponse>(json) ?? CreateFailure("Passport_ParseResponseFailed".GetLocalized());
        }
        catch (JsonException ex)
        {
            DebugLog.Info("PassportHttpUtil", $"[Passport] Failed to parse response: {ex.Message}");
            return CreateFailure(string.Format("Passport_ParseResponseFailedDetail_Format".GetLocalized(), ex.Message));
        }
    }

    internal static async Task<TData?> DeserializeExchangeAsync<TData>(HttpResponseMessage response,
        CancellationToken token) where TData : class
    {
        var json = await response.Content.ReadAsStringAsync(token).ConfigureAwait(false);
        try
        {
            var body = JsonSerializer.Deserialize<ExchangeResponse<TData>>(json);
            DebugLog.Info("PassportHttpUtil",
                $"Token exchange: retcode={body?.RetCode}, hasData={body?.Data != null}");
            return body?.RetCode == 0 ? body.Data : null;
        }
        catch (JsonException)
        {
            DebugLog.Info("PassportHttpUtil", "Invalid token exchange response");
            return null;
        }
    }

    private sealed class ExchangeResponse<TData>
    {
        // A missing retcode must not be treated as a successful token exchange.
        [JsonPropertyName("retcode")]
        public int? RetCode
        {
            get;
            set;
        }

        [JsonPropertyName("data")]
        public TData? Data
        {
            get;
            set;
        }
    }

    private static PassportResponse<TData> CreateFailure<TData>(string message) => new() { Message = message };

    private static PassportResponse CreateFailure(string message) => new() { Message = message };
}