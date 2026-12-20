/*
Copyright (c) FufuLauncher Dev Team. All rights reserved.
Licensed under the MIT License.
*/

using System.Text.Json;
using System.Text.Json.Serialization;

namespace FufuLauncher.Contracts.Services;

public sealed class StringDictionaryJsonConverter : JsonConverter<Dictionary<string, string>>
{
    public override Dictionary<string, string> Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        var result = new Dictionary<string, string>();
        if (reader.TokenType != JsonTokenType.StartObject)
        {
            reader.Skip();
            return result;
        }

        while (reader.Read())
        {
            if (reader.TokenType == JsonTokenType.EndObject)
                return result;

            if (reader.TokenType != JsonTokenType.PropertyName)
                continue;

            var key = reader.GetString() ?? string.Empty;
            reader.Read();
            result[key] = reader.TokenType switch
            {
                JsonTokenType.String => reader.GetString() ?? string.Empty,
                JsonTokenType.Number => reader.TryGetInt64(out var l)
                    ? l.ToString(System.Globalization.CultureInfo.InvariantCulture)
                    : reader.GetDouble().ToString(System.Globalization.CultureInfo.InvariantCulture),
                JsonTokenType.True => "true",
                JsonTokenType.False => "false",
                JsonTokenType.Null => string.Empty,
                _ => ReadRawJsonValue(ref reader)
            };
        }

        return result;
    }

    private static string ReadRawJsonValue(ref Utf8JsonReader reader)
    {
        using var doc = JsonDocument.ParseValue(ref reader);
        return doc.RootElement.GetRawText();
    }

    public override void Write(Utf8JsonWriter writer, Dictionary<string, string> value, JsonSerializerOptions options)
    {
        writer.WriteStartObject();
        foreach (var kv in value)
            writer.WriteString(kv.Key, kv.Value);
        writer.WriteEndObject();
    }
}

public record GameRoleInfo(
    string game_biz,
    string region,
    string game_uid,
    string nickname,
    int level,
    string region_name
);

public record GameRolesData(List<GameRoleInfo> list);

public record GameRolesResponse(int retcode, string message, GameRolesData? data);

public record UserInfo(
    string uid,
    string nickname,
    string introduce,
    string avatar_url,
    int gender,
    string ip_region,
    [property: JsonConverter(typeof(StringDictionaryJsonConverter))] Dictionary<string, string>? achieve,
    string? pendant = null
);

public record UserFullInfoData(UserInfo user_info);

public record UserFullInfoResponse(int retcode, string message, UserFullInfoData? data);

public record GameDataItem(string name, int type, string value);

public record GameRecordCardInfo(
    string game_role_id,
    string nickname,
    string region_name,
    int level,
    List<GameDataItem> data,
    int game_id = 0,
    string? region = null
);

public record GameRecordCardData(List<GameRecordCardInfo> list);

public record GameRecordCardResponse(int retcode, string message, GameRecordCardData? data);

public interface IUserInfoService
{
    Task<GameRolesResponse> GetUserGameRolesAsync(string cookie, string serverType);
    Task<UserFullInfoResponse> GetUserFullInfoAsync(string cookie, string serverType);
    Task<GameRecordCardResponse> GetGameRecordCardAsync(string stuid, string cookie);
}
