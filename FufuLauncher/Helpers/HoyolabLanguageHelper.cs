/*
Copyright (c) FufuLauncher Dev Team. All rights reserved.
Licensed under the MIT License.
*/

namespace FufuLauncher.Helpers;

public static class HoyolabLanguageHelper
{
    public static string GetLanguageCode(string? culture = null)
    {
        var raw = (culture ?? ResourceExtensions.CurrentCulture ?? string.Empty).Trim();
        return raw.StartsWith("vi", StringComparison.OrdinalIgnoreCase) ? "vi-vn" : "zh-cn";
    }

    public static string GetAcceptLanguage(string? culture = null)
    {
        return GetLanguageCode(culture) == "vi-vn"
            ? "vi-vn,en-US;q=0.8,en;q=0.7"
            : "zh-CN,en-US;q=0.8";
    }
}
