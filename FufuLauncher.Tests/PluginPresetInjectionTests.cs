using System.Text.Json;
using FufuLauncher.Helpers;
using Xunit;

namespace FufuLauncher.Tests;

public sealed class PluginPresetInjectionTests : IDisposable
{
    private readonly string _tempRoot;

    public PluginPresetInjectionTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), $"FufuPresetTests_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempRoot);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempRoot))
            {
                Directory.Delete(_tempRoot, recursive: true);
            }
        }
        catch
        {
        }
    }

    [Fact]
    public void ResolvePrimaryDllPath_PrefersMainPluginOverAlphabeticallyEarlierPlugins()
    {
        var pluginsDir = Path.Combine(_tempRoot, "Plugins");
        var fpsDll = CreateFile(Path.Combine(pluginsDir, "FPS", "FPS.dll"), "fps");
        CreateFile(Path.Combine(pluginsDir, "AutoMod", "AutoMod.dll"), "auto");
        var mainDll = CreateFile(
            Path.Combine(pluginsDir, PluginInjectionResolver.MainPluginFolderName, PluginInjectionResolver.MainPluginDllName),
            "main");

        var resolved = PluginInjectionResolver.ResolvePrimaryDllPath(
            pluginsDir,
            isLightweightMode: false,
            defaultDllPath: string.Empty);

        Assert.Equal(mainDll, resolved);
        Assert.NotEqual(fpsDll, resolved);
    }

    [Fact]
    public void ResolvePrimaryDllPath_RespectsLightweightModeOverOtherPrimaryPlugin()
    {
        var pluginsDir = Path.Combine(_tempRoot, "Plugins");
        var mainDll = CreateFile(
            Path.Combine(pluginsDir, PluginInjectionResolver.MainPluginFolderName, PluginInjectionResolver.MainPluginDllName),
            "main");
        var liteDll = CreateFile(
            Path.Combine(pluginsDir, PluginInjectionResolver.LitePluginFolderName, PluginInjectionResolver.LitePluginDllName),
            "lite");

        var standardResolved = PluginInjectionResolver.ResolvePrimaryDllPath(
            pluginsDir,
            isLightweightMode: false,
            defaultDllPath: string.Empty);
        var liteResolved = PluginInjectionResolver.ResolvePrimaryDllPath(
            pluginsDir,
            isLightweightMode: true,
            defaultDllPath: string.Empty);

        Assert.Equal(mainDll, standardResolved);
        Assert.Equal(liteDll, liteResolved);
    }

    [Fact]
    public void TryApplyPreset_FindsMainPresetAndWritesMainConfigEvenIfPreferredDirIsAnotherPlugin()
    {
        var pluginsDir = Path.Combine(_tempRoot, "Plugins");
        var fpsDir = Path.Combine(pluginsDir, "FPS");
        var mainDir = Path.Combine(pluginsDir, PluginInjectionResolver.MainPluginFolderName);
        CreateFile(Path.Combine(fpsDir, "config.ini"), "[General]\nFile = FPS.dll\n");
        var mainIni = CreateFile(Path.Combine(mainDir, "config.ini"),
            "[General]\nFile = FufuLauncher.UnlockerIsland.dll\n[TouchScreen]\nValue = 0\n");

        var presetsRoot = Path.Combine(_tempRoot, "Data", "PluginPresets");
        var presetId = "0f1a77e0-8e52-409b-8fc6-71161b4305b0";
        WritePresetJson(Path.Combine(presetsRoot, $"{presetId}.json"), presetId, "MobileUI", new Dictionary<string, Dictionary<string, string>>
        {
            ["general"] = new() { ["File"] = "should-be-stripped.dll" },
            ["TouchScreen"] = new() { ["Value"] = "1" },
            ["RemoveTeamAnim"] = new() { ["Value"] = "0" }
        });

        string? writtenIniPath = null;
        Dictionary<string, Dictionary<string, string>>? writtenConfig = null;

        var result = PluginInjectionResolver.TryApplyPreset(
            presetId,
            fpsDir,
            pluginsDir,
            presetsRoot,
            fallbackPresetsRootDir: null,
            (iniPath, dict) =>
            {
                writtenIniPath = iniPath;
                writtenConfig = dict;
            });

        Assert.True(result.Applied);
        Assert.Equal(PluginInjectionResolver.MainPluginFolderName, result.PluginFolder);
        Assert.Equal(mainIni, writtenIniPath);
        Assert.NotNull(writtenConfig);
        Assert.False(writtenConfig!.ContainsKey("General"));
        Assert.Equal("1", writtenConfig["TouchScreen"]["Value"]);
        Assert.Equal("0", writtenConfig["RemoveTeamAnim"]["Value"]);

        var activeStatePath = Path.Combine(presetsRoot, "active_state.json");
        Assert.True(File.Exists(activeStatePath));
        var activeState = JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(activeStatePath));
        Assert.Equal(presetId, activeState?["ActiveId"]);
    }

    [Fact]
    public void TryApplyPreset_AppliesLightweightPresetToLiteConfigAndState()
    {
        var pluginsDir = Path.Combine(_tempRoot, "Plugins");
        var liteDir = Path.Combine(pluginsDir, PluginInjectionResolver.LitePluginFolderName);
        var liteIni = CreateFile(Path.Combine(liteDir, PluginInjectionResolver.LitePluginConfigName),
            "[FPS]\nValue = 60\n");

        var presetsRoot = Path.Combine(_tempRoot, "Data", "PluginPresets");
        var litePresetsDir = Path.Combine(presetsRoot, PluginInjectionResolver.LitePluginFolderName);
        var presetId = "11111111-2222-3333-4444-555555555555";
        WritePresetJson(Path.Combine(litePresetsDir, $"{presetId}.json"), presetId, "Lite120", new Dictionary<string, Dictionary<string, string>>
        {
            ["FPS"] = new() { ["Value"] = "120" }
        });

        string? writtenIniPath = null;
        var result = PluginInjectionResolver.TryApplyPreset(
            presetId,
            liteDir,
            pluginsDir,
            presetsRoot,
            fallbackPresetsRootDir: null,
            (iniPath, _) => writtenIniPath = iniPath);

        Assert.True(result.Applied);
        Assert.Equal(PluginInjectionResolver.LitePluginFolderName, result.PluginFolder);
        Assert.Equal(liteIni, writtenIniPath);
        Assert.True(File.Exists(Path.Combine(litePresetsDir, "active_state.json")));
    }

    [Fact]
    public void TryApplyPreset_UsesFallbackPresetDirectoryWhenPrimaryHasNoMatch()
    {
        var pluginsDir = Path.Combine(_tempRoot, "Plugins");
        var mainDir = Path.Combine(pluginsDir, PluginInjectionResolver.MainPluginFolderName);
        var mainIni = CreateFile(Path.Combine(mainDir, "config.ini"), "[TouchScreen]\nValue = 0\n");

        var primaryPresetsRoot = Path.Combine(_tempRoot, "CustomData", "PluginPresets");
        var fallbackPresetsRoot = Path.Combine(_tempRoot, "FallbackData", "PluginPresets");
        Directory.CreateDirectory(primaryPresetsRoot);

        var presetId = "aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee";
        WritePresetJson(Path.Combine(fallbackPresetsRoot, $"{presetId}.json"), presetId, "FallbackPreset",
            new Dictionary<string, Dictionary<string, string>>
            {
                ["TouchScreen"] = new() { ["Value"] = "1" }
            });

        string? writtenIniPath = null;
        var result = PluginInjectionResolver.TryApplyPreset(
            presetId,
            mainDir,
            pluginsDir,
            primaryPresetsRoot,
            fallbackPresetsRoot,
            (iniPath, _) => writtenIniPath = iniPath);

        Assert.True(result.Applied);
        Assert.Equal(mainIni, writtenIniPath);
        Assert.Equal(Path.Combine(fallbackPresetsRoot, "active_state.json"), result.StateFilePath);
    }

    [Theory]
    [InlineData("true", true)]
    [InlineData("\"true\"", true)]
    [InlineData("1", true)]
    [InlineData("false", false)]
    [InlineData("\"false\"", false)]
    [InlineData("0", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void ParseBoolSetting_ParsesStoredFormats(string? raw, bool expected)
    {
        Assert.Equal(expected, PluginInjectionResolver.ParseBoolSetting(raw));
    }

    private static string CreateFile(string path, string content)
    {
        var dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir))
        {
            Directory.CreateDirectory(dir);
        }

        File.WriteAllText(path, content);
        return path;
    }

    private static void WritePresetJson(string path, string id, string name,
        Dictionary<string, Dictionary<string, string>> configData)
    {
        var payload = new
        {
            Id = id,
            Name = name,
            DllHash = string.Empty,
            ConfigData = configData
        };
        CreateFile(path, JsonSerializer.Serialize(payload));
    }
}
