/*
Copyright (c) FufuLauncher Dev Team. All rights reserved.
Licensed under the MIT License.
*/

using FufuLauncher.ViewModels;

namespace FufuLauncher.Helpers;

public static class LanguagePreferenceResolver
{
    public const string FallbackCulture = "zh-CN";

    public static bool IsVietnamese(string? culture) =>
        string.Equals(culture, "vi-VN", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(culture, "vi", StringComparison.OrdinalIgnoreCase);

    internal static string AnnouncementFont(string? culture) =>
        IsVietnamese(culture) ? "zh-cn-l.ttf" : "zh-cn.ttf";

    internal static (string First, string Second) ResourceFallbacks(string? culture) =>
        IsVietnamese(culture) ? ("en-US", "zh-CN") : ("zh-CN", "en-US");

    private static readonly IReadOnlyDictionary<AppLanguage, string> ExplicitCultures =
        new Dictionary<AppLanguage, string>
        {
            [AppLanguage.zhCN] = "zh-CN", [AppLanguage.zhTW] = "zh-TW",
            [AppLanguage.enUS] = "en-US", [AppLanguage.fr] = "fr-FR",
            [AppLanguage.de] = "de-DE", [AppLanguage.ru] = "ru-RU",
            [AppLanguage.ja] = "ja-JP", [AppLanguage.es] = "es-ES",
            [AppLanguage.esMX] = "es-MX", [AppLanguage.ko] = "ko-KR",
            [AppLanguage.it] = "it-IT", [AppLanguage.id] = "id-ID",
            [AppLanguage.pt] = "pt-BR", [AppLanguage.hi] = "hi-IN",
            [AppLanguage.vi] = "vi-VN"
        };

    private static readonly string[] SupportedCultures =
    [
        "zh-CN", "zh-TW", "en-US", "fr-FR", "de-DE", "ru-RU", "ja-JP",
        "es-ES", "es-MX", "ko-KR", "it-IT", "id-ID", "pt-BR", "hi-IN", "vi-VN"
    ];

    public static string Resolve(AppLanguage language, IEnumerable<string>? systemLanguagePreferences)
    {
        return ExplicitCultures.TryGetValue(language, out var culture)
            ? culture
            : ResolveSystemCulture(systemLanguagePreferences);
    }

    public static string ResolveSystemCulture(IEnumerable<string>? systemLanguagePreferences)
    {
        if (systemLanguagePreferences == null)
            return FallbackCulture;

        foreach (var preferredCulture in systemLanguagePreferences)
        {
            if (string.IsNullOrWhiteSpace(preferredCulture))
                continue;

            var exactMatch = SupportedCultures.FirstOrDefault(culture =>
                string.Equals(culture, preferredCulture, StringComparison.OrdinalIgnoreCase));
            if (exactMatch != null)
                return exactMatch;

            var languageCode = preferredCulture.Trim().Split(['-', '_'], 2)[0];
            var languageMatch = SupportedCultures.FirstOrDefault(culture =>
                culture.StartsWith($"{languageCode}-", StringComparison.OrdinalIgnoreCase));
            if (languageMatch != null)
                return languageMatch;
        }

        return FallbackCulture;
    }
}