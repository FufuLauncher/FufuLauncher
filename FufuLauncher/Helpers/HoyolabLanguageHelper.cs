/*
Copyright (c) FufuLauncher Dev Team. All rights reserved.
Licensed under the MIT License.
*/

namespace FufuLauncher.Helpers;

public static class HoyolabLanguageHelper
{
    public static string GetLanguageCode(string? culture = null)
    {
        var raw = (culture ?? ResourceExtensions.CurrentCulture ?? "en-US").Trim().ToLowerInvariant();
        if (raw.StartsWith("zh-tw") || raw.StartsWith("zh-hk") || raw.StartsWith("zh-mo") || raw.StartsWith("zh-hant"))
            return "zh-tw";
        if (raw.StartsWith("zh"))
            return "zh-cn";
        if (raw.StartsWith("vi"))
            return "vi-vn";
        if (raw.StartsWith("ja"))
            return "ja-jp";
        if (raw.StartsWith("ko"))
            return "ko-kr";
        if (raw.StartsWith("fr"))
            return "fr-fr";
        if (raw.StartsWith("de"))
            return "de-de";
        if (raw.StartsWith("ru"))
            return "ru-ru";
        if (raw.StartsWith("es"))
            return "es-es";
        if (raw.StartsWith("it"))
            return "it-it";
        if (raw.StartsWith("id"))
            return "id-id";
        if (raw.StartsWith("pt"))
            return "pt-pt";
        return "en-us";
    }

    public static string GetAcceptLanguage(string? culture = null)
    {
        var code = GetLanguageCode(culture);
        return code == "en-us" ? "en-US,en;q=0.9" : $"{code},en-US;q=0.8,en;q=0.7";
    }
}
