/*
Copyright (c) FufuLauncher Dev Team. All rights reserved.
Licensed under the MIT License.
*/

using System.Text.Json;

namespace FufuLauncher.Helpers;

public static class GameLocalizationOverlay
{
    public sealed record AchievementText(string Title, string Description);

    private sealed record RawAchievementOverlay(
        Dictionary<string, string>? categories,
        Dictionary<string, RawAchievementEntry>? items);

    private sealed record RawAchievementEntry(string? t, string? d);

    private sealed record RawEntityOverlay(
        Dictionary<string, string>? byId,
        Dictionary<string, string>? byCnName);

    private static readonly object LockObj = new();
    private static string? _loadedCulture;
    private static Dictionary<string, string> _achCategories = new();
    private static Dictionary<int, AchievementText> _achItems = new();
    private static Dictionary<string, string> _entityById = new();
    private static Dictionary<string, string> _entityByCn = new();

    private static void EnsureLoaded()
    {
        string culture = ResourceExtensions.CurrentCulture ?? "zh-CN";
        lock (LockObj)
        {
            if (string.Equals(_loadedCulture, culture, StringComparison.OrdinalIgnoreCase))
                return;

            _loadedCulture = culture;
            _achCategories = new();
            _achItems = new();
            _entityById = new();
            _entityByCn = new();

            if (culture.StartsWith("zh", StringComparison.OrdinalIgnoreCase))
                return;

            string locDir = Path.Combine(AppContext.BaseDirectory, "Assets", "Localization");
            if (!culture.Equals("en-US", StringComparison.OrdinalIgnoreCase))
            {
                TryLoadAchievements(Path.Combine(locDir, "achievements.en-US.json"));
                TryLoadEntities(Path.Combine(locDir, "game-entities.en-US.json"));
            }

            TryLoadAchievements(Path.Combine(locDir, $"achievements.{culture}.json"));
            TryLoadEntities(Path.Combine(locDir, $"game-entities.{culture}.json"));
        }
    }

    private static void TryLoadAchievements(string path)
    {
        try
        {
            if (!File.Exists(path)) return;
            var raw = JsonSerializer.Deserialize<RawAchievementOverlay>(File.ReadAllText(path));
            if (raw?.categories != null)
            {
                foreach (var (k, v) in raw.categories)
                {
                    if (!string.IsNullOrEmpty(v))
                        _achCategories[k] = v;
                }
            }

            if (raw?.items != null)
            {
                foreach (var (k, v) in raw.items)
                {
                    if (int.TryParse(k, out int id) && v != null)
                    {
                        _achItems[id] = new AchievementText(v.t ?? string.Empty, v.d ?? string.Empty);
                    }
                }
            }
        }
        catch (Exception ex)
        {
            DebugLog.Info("GameLocalizationOverlay", $"Failed to load achievement overlay {path}: {ex.Message}");
        }
    }

    private static void TryLoadEntities(string path)
    {
        try
        {
            if (!File.Exists(path)) return;
            var raw = JsonSerializer.Deserialize<RawEntityOverlay>(File.ReadAllText(path));
            if (raw?.byId != null)
            {
                foreach (var (k, v) in raw.byId)
                {
                    if (!string.IsNullOrEmpty(v))
                        _entityById[k] = v;
                }
            }

            if (raw?.byCnName != null)
            {
                foreach (var (k, v) in raw.byCnName)
                {
                    if (!string.IsNullOrEmpty(v))
                        _entityByCn[k] = v;
                }
            }
        }
        catch (Exception ex)
        {
            DebugLog.Info("GameLocalizationOverlay", $"Failed to load entity overlay {path}: {ex.Message}");
        }
    }

    public static string TranslateAchievementCategory(string cnName)
    {
        if (string.IsNullOrEmpty(cnName)) return cnName;
        EnsureLoaded();
        return _achCategories.TryGetValue(cnName, out var localized) && !string.IsNullOrEmpty(localized)
            ? localized
            : cnName;
    }

    public static AchievementText? GetAchievementText(int id)
    {
        EnsureLoaded();
        return _achItems.TryGetValue(id, out var text) ? text : null;
    }

    public static string TranslateEntityName(string? name, string? id = null)
    {
        EnsureLoaded();
        if (!string.IsNullOrEmpty(id) && _entityById.TryGetValue(id, out var byId) && !string.IsNullOrEmpty(byId))
            return byId;
        if (!string.IsNullOrEmpty(name) && _entityByCn.TryGetValue(name, out var byCn) && !string.IsNullOrEmpty(byCn))
            return byCn;
        return name ?? string.Empty;
    }
}
