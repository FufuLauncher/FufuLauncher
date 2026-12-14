/*
Copyright (c) FufuLauncher Dev Team. All rights reserved.
Licensed under the MIT License.
*/

using System.Text.Json;

namespace FufuLauncher.Helpers;

public readonly record struct PresetApplyResult(
    bool Applied,
    string PluginFolder,
    string PresetFilePath,
    string ConfigPath,
    string StateFilePath,
    string Reason);

public static class PluginInjectionResolver
{
    public const string MainPluginFolderName = "FuFuPlugin";
    public const string MainPluginDllName = "FufuLauncher.UnlockerIsland.dll";
    public const string LitePluginFolderName = "YuanShen-UnlockerLite";
    public const string LitePluginDllName = "YuanShen-UnlockerLite.dll";
    public const string LitePluginConfigName = "Config.ini";
    public const string FpsPluginFolderName = "FPS";

    public static bool ParseBoolSetting(string? raw, bool defaultValue = false)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return defaultValue;
        }

        var trimmed = raw.Trim().Trim('"');
        if (trimmed.Equals("true", StringComparison.OrdinalIgnoreCase) || trimmed == "1")
        {
            return true;
        }

        if (trimmed.Equals("false", StringComparison.OrdinalIgnoreCase) || trimmed == "0")
        {
            return false;
        }

        return defaultValue;
    }

    public static string ResolvePrimaryDllPath(
        string pluginsDir,
        bool isLightweightMode,
        string? defaultDllPath = null,
        Func<string, bool>? isPluginUsable = null)
    {
        var usable = isPluginUsable ?? (_ => true);
        var mainDllPath = Path.Combine(pluginsDir, MainPluginFolderName, MainPluginDllName);
        var liteDllPath = Path.Combine(pluginsDir, LitePluginFolderName, LitePluginDllName);

        var preferredDllPath = isLightweightMode ? liteDllPath : mainDllPath;
        if (IsUsableExistingDll(preferredDllPath, usable))
        {
            return preferredDllPath;
        }

        if (!string.IsNullOrWhiteSpace(defaultDllPath) && IsUsableExistingDll(defaultDllPath, usable))
        {
            return defaultDllPath;
        }

        var secondaryDllPath = isLightweightMode ? mainDllPath : liteDllPath;
        if (IsUsableExistingDll(secondaryDllPath, usable))
        {
            return secondaryDllPath;
        }

        try
        {
            if (Directory.Exists(pluginsDir))
            {
                var pluginDll = Directory.GetFiles(pluginsDir, "*.dll", SearchOption.AllDirectories)
                    .FirstOrDefault(file =>
                        !file.EndsWith(".disabled", StringComparison.OrdinalIgnoreCase) &&
                        usable(file));

                if (!string.IsNullOrEmpty(pluginDll))
                {
                    return pluginDll;
                }
            }
        }
        catch (Exception ex)
        {
            DebugLog.Info("PluginInjectionResolver", $"[PluginInjectionResolver] Failed to scan plugins directory: {ex.Message}");
        }

        return defaultDllPath ?? string.Empty;
    }

    public static string ResolvePluginConfigPath(string pluginDirectory, string pluginsDir)
    {
        if (string.IsNullOrEmpty(pluginDirectory) || !Directory.Exists(pluginDirectory))
        {
            return Path.Combine(pluginsDir, MainPluginFolderName, "config.ini");
        }

        var folderName = Path.GetFileName(Path.TrimEndingDirectorySeparator(pluginDirectory));
        if (folderName.Equals(LitePluginFolderName, StringComparison.OrdinalIgnoreCase))
        {
            var liteConfig = Path.Combine(pluginDirectory, LitePluginConfigName);
            if (File.Exists(liteConfig))
            {
                return liteConfig;
            }
        }

        var lowerCaseConfig = Path.Combine(pluginDirectory, "config.ini");
        if (File.Exists(lowerCaseConfig))
        {
            return lowerCaseConfig;
        }

        var upperCaseConfig = Path.Combine(pluginDirectory, LitePluginConfigName);
        if (File.Exists(upperCaseConfig))
        {
            return upperCaseConfig;
        }

        return lowerCaseConfig;
    }

    public static string ResolvePresetDirectory(string presetsRootDir, string pluginFolderName) =>
        pluginFolderName.Equals(MainPluginFolderName, StringComparison.OrdinalIgnoreCase)
            ? presetsRootDir
            : Path.Combine(presetsRootDir, pluginFolderName);

    public static PresetApplyResult TryApplyPreset(
        string presetId,
        string? preferredPluginDirectory,
        string pluginsDir,
        string presetsRootDir,
        string? fallbackPresetsRootDir,
        Action<string, Dictionary<string, Dictionary<string, string>>> applyConfigToIni)
    {
        var normalizedPresetId = presetId?.Trim() ?? string.Empty;
        if (string.IsNullOrEmpty(normalizedPresetId))
        {
            return new PresetApplyResult(false, string.Empty, string.Empty, string.Empty, string.Empty,
                "Preset ID is empty.");
        }

        try
        {
            var preferredFolder = string.IsNullOrWhiteSpace(preferredPluginDirectory)
                ? MainPluginFolderName
                : Path.GetFileName(Path.TrimEndingDirectorySeparator(preferredPluginDirectory));

            var match = FindPresetMatch(normalizedPresetId, preferredFolder, presetsRootDir, fallbackPresetsRootDir);
            if (match == null)
            {
                var reason =
                    $"Preset '{normalizedPresetId}' was not found (preferred folder: '{preferredFolder}', presets root: '{presetsRootDir}').";
                DebugLog.Info("PluginInjectionResolver", $"[Preset] {reason}");
                return new PresetApplyResult(false, preferredFolder, string.Empty, string.Empty, string.Empty, reason);
            }

            var targetPluginDir = Path.Combine(pluginsDir, match.PluginFolder);
            if (!Directory.Exists(targetPluginDir) &&
                !string.IsNullOrWhiteSpace(preferredPluginDirectory) &&
                Directory.Exists(preferredPluginDirectory) &&
                string.Equals(Path.GetFileName(Path.TrimEndingDirectorySeparator(preferredPluginDirectory)),
                    match.PluginFolder, StringComparison.OrdinalIgnoreCase))
            {
                targetPluginDir = preferredPluginDirectory;
            }

            var iniPath = ResolvePluginConfigPath(targetPluginDir, pluginsDir);
            var content = File.ReadAllText(match.PresetFilePath);
            using var doc = JsonDocument.Parse(content);

            if (!doc.RootElement.TryGetProperty("ConfigData", out var configData) ||
                configData.ValueKind != JsonValueKind.Object)
            {
                var reason = $"Preset file '{match.PresetFilePath}' does not contain a valid ConfigData object.";
                DebugLog.Info("PluginInjectionResolver", $"[Preset] {reason}");
                return new PresetApplyResult(false, match.PluginFolder, match.PresetFilePath, iniPath, string.Empty,
                    reason);
            }

            var rawDict = JsonSerializer.Deserialize<Dictionary<string, Dictionary<string, string>?>>(
                configData.GetRawText());
            if (rawDict == null)
            {
                var reason = $"Preset file '{match.PresetFilePath}' ConfigData deserialized to null.";
                DebugLog.Info("PluginInjectionResolver", $"[Preset] {reason}");
                return new PresetApplyResult(false, match.PluginFolder, match.PresetFilePath, iniPath, string.Empty,
                    reason);
            }

            var sanitized = new Dictionary<string, Dictionary<string, string>>(StringComparer.OrdinalIgnoreCase);
            foreach (var section in rawDict)
            {
                if (section.Key.Equals("General", StringComparison.OrdinalIgnoreCase) || section.Value == null)
                {
                    continue;
                }

                sanitized[section.Key] = new Dictionary<string, string>(section.Value, StringComparer.OrdinalIgnoreCase);
            }

            applyConfigToIni(iniPath, sanitized);

            var stateFile = Path.Combine(match.PresetsDirectory, "active_state.json");
            var stateDict = new Dictionary<string, string> { { "ActiveId", match.PresetId } };
            File.WriteAllText(stateFile, JsonSerializer.Serialize(stateDict));

            DebugLog.Info("PluginInjectionResolver",
                $"[Preset] Applied preset '{match.PresetId}' for folder '{match.PluginFolder}' -> '{iniPath}'");
            return new PresetApplyResult(true, match.PluginFolder, match.PresetFilePath, iniPath, stateFile,
                string.Empty);
        }
        catch (Exception ex)
        {
            var reason = $"Failed to apply preset '{normalizedPresetId}': {ex.Message}";
            DebugLog.Info("PluginInjectionResolver", $"[Preset] {reason}");
            return new PresetApplyResult(false, string.Empty, string.Empty, string.Empty, string.Empty, reason);
        }
    }

    private static bool IsUsableExistingDll(string path, Func<string, bool> isPluginUsable) =>
        !string.IsNullOrWhiteSpace(path) &&
        !path.EndsWith(".disabled", StringComparison.OrdinalIgnoreCase) &&
        File.Exists(path) &&
        isPluginUsable(path);

    private static PresetMatch? FindPresetMatch(
        string presetId,
        string preferredFolder,
        string presetsRootDir,
        string? fallbackPresetsRootDir)
    {
        var candidateFolders = new List<string>();
        AddUniqueFolder(candidateFolders, preferredFolder);
        AddUniqueFolder(candidateFolders, MainPluginFolderName);
        AddUniqueFolder(candidateFolders, LitePluginFolderName);
        AddUniqueFolder(candidateFolders, FpsPluginFolderName);

        var candidateRoots = new List<string>();
        if (!string.IsNullOrWhiteSpace(presetsRootDir))
        {
            candidateRoots.Add(presetsRootDir);
        }

        if (!string.IsNullOrWhiteSpace(fallbackPresetsRootDir) &&
            !string.Equals(presetsRootDir, fallbackPresetsRootDir, StringComparison.OrdinalIgnoreCase))
        {
            candidateRoots.Add(fallbackPresetsRootDir);
        }

        foreach (var folder in candidateFolders)
        {
            var includeLegacyMain = folder.Equals(MainPluginFolderName, StringComparison.OrdinalIgnoreCase);

            foreach (var root in candidateRoots)
            {
                var presetsDir = ResolvePresetDirectory(root, folder);
                var match = FindPresetInDirectory(presetId, folder, presetsDir, includeLegacyMain);
                if (match != null)
                {
                    return match;
                }
            }
        }

        return null;
    }

    private static PresetMatch? FindPresetInDirectory(
        string presetId,
        string folder,
        string presetsDir,
        bool includeLegacyMain)
    {
        foreach (var readDir in GetReadDirectories(presetsDir, includeLegacyMain))
        {
            if (!Directory.Exists(readDir))
            {
                continue;
            }

            foreach (var file in Directory.EnumerateFiles(readDir, "*.json"))
            {
                if (Path.GetFileName(file).Equals("active_state.json", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                try
                {
                    using var doc = JsonDocument.Parse(File.ReadAllText(file));
                    if (doc.RootElement.TryGetProperty("Id", out var idElement) &&
                        idElement.ValueKind == JsonValueKind.String)
                    {
                        var filePresetId = idElement.GetString()?.Trim();
                        if (!string.IsNullOrEmpty(filePresetId) &&
                            string.Equals(filePresetId, presetId, StringComparison.OrdinalIgnoreCase) &&
                            doc.RootElement.TryGetProperty("ConfigData", out var configElement) &&
                            configElement.ValueKind == JsonValueKind.Object)
                        {
                            return new PresetMatch(folder, presetsDir, file, filePresetId);
                        }
                    }
                }
                catch (Exception ex)
                {
                    DebugLog.Info("PluginInjectionResolver", $"[Preset] Failed to inspect preset file '{file}': {ex.Message}");
                }
            }
        }

        return null;
    }

    private static IEnumerable<string> GetReadDirectories(string directory, bool includeLegacyMain)
    {
        yield return directory;
        if (includeLegacyMain)
        {
            yield return Path.Combine(directory, MainPluginFolderName);
        }
    }

    private static void AddUniqueFolder(List<string> list, string? folder)
    {
        if (string.IsNullOrWhiteSpace(folder))
        {
            return;
        }

        if (!list.Any(existing => existing.Equals(folder, StringComparison.OrdinalIgnoreCase)))
        {
            list.Add(folder);
        }
    }

    private sealed record PresetMatch(
        string PluginFolder,
        string PresetsDirectory,
        string PresetFilePath,
        string PresetId);
}
