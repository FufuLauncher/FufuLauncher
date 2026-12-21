using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using FufuLauncher.Helpers;
using FufuLauncher.ViewModels;
using Xunit;

namespace FufuLauncher.Tests;

public sealed class LocalizationTests
{
    private static readonly Regex PlaceholderRegex = new(@"\{[0-9]+(?:[^}]*)\}", RegexOptions.Compiled);

    private static string RepoRoot
    {
        get
        {
            var dir = new DirectoryInfo(AppContext.BaseDirectory);
            while (dir != null && !File.Exists(Path.Combine(dir.FullName, "FufuLauncher.sln")))
            {
                dir = dir.Parent;
            }
            return dir?.FullName ?? throw new DirectoryNotFoundException("Could not locate FufuLauncher.sln");
        }
    }

    [Theory]
    [InlineData(AppLanguage.vi, "vi-VN")]
    [InlineData(AppLanguage.enUS, "en-US")]
    [InlineData(AppLanguage.zhCN, "zh-CN")]
    public void ExplicitLanguageResolvesCorrectCulture(AppLanguage language, string expected)
    {
        Assert.Equal(expected, LanguagePreferenceResolver.Resolve(language, ["en-US"]));
    }

    [Theory]
    [InlineData("vi", "vi-VN")]
    [InlineData("vi-VN", "vi-VN")]
    [InlineData("en-GB", "en-US")]
    [InlineData("zh-Hans-CN", "zh-CN")]
    public void SystemLanguageResolvesToSupportedCulture(string systemPreference, string expected)
    {
        Assert.Equal(expected, LanguagePreferenceResolver.Resolve(AppLanguage.Default, [systemPreference]));
    }

    [Theory]
    [InlineData("vi-VN", "vi-vn", "vi-vn,en-US;q=0.8,en;q=0.7")]
    [InlineData("vi", "vi-vn", "vi-vn,en-US;q=0.8,en;q=0.7")]
    [InlineData("en-US", "zh-cn", "zh-CN,en-US;q=0.8")]
    [InlineData("zh-CN", "zh-cn", "zh-CN,en-US;q=0.8")]
    [InlineData("ja-JP", "zh-cn", "zh-CN,en-US;q=0.8")]
    [InlineData(null, "zh-cn", "zh-CN,en-US;q=0.8")]
    public void HoyolabLanguageHelperUsesVietnameseOnlyForVietnamese(string? culture, string expectedLang, string expectedAccept)
    {
        Assert.Equal(expectedLang, HoyolabLanguageHelper.GetLanguageCode(culture));
        Assert.Equal(expectedAccept, HoyolabLanguageHelper.GetAcceptLanguage(culture));
    }

    [Fact]
    public void LauncherVietnameseReswMatchesEnUsKeysPlaceholdersAndNfc()
    {
        var en = LoadResw(Path.Combine(RepoRoot, "FufuLauncher", "Strings", "en-US", "Resources.resw"));
        var zh = LoadResw(Path.Combine(RepoRoot, "FufuLauncher", "Strings", "zh-CN", "Resources.resw"));
        var vi = LoadResw(Path.Combine(RepoRoot, "FufuLauncher", "Strings", "vi-VN", "Resources.resw"));

        Assert.Equal(en.Count, zh.Count);
        Assert.Equal(en.Count, vi.Count);

        foreach (var (key, enVal) in en)
        {
            Assert.True(vi.TryGetValue(key, out var viVal), $"Missing vi-VN key: {key}");
            Assert.True(viVal.IsNormalized(NormalizationForm.FormC), $"Non-NFC string in vi-VN key: {key}");

            var enPh = PlaceholderRegex.Matches(enVal).Select(m => m.Value).OrderBy(x => x, StringComparer.Ordinal).ToArray();
            var viPh = PlaceholderRegex.Matches(viVal).Select(m => m.Value).OrderBy(x => x, StringComparer.Ordinal).ToArray();
            Assert.Equal(enPh, viPh);
        }
    }

    [Fact]
    public void UpdaterVietnameseReswMatchesEnUsAndZhCnKeysAndPlaceholders()
    {
        var en = LoadResw(Path.Combine(RepoRoot, "UpdateFufuLauncher", "Strings", "en-US", "Resources.resw"));
        var zh = LoadResw(Path.Combine(RepoRoot, "UpdateFufuLauncher", "Strings", "zh-CN", "Resources.resw"));
        var vi = LoadResw(Path.Combine(RepoRoot, "UpdateFufuLauncher", "Strings", "vi-VN", "Resources.resw"));

        Assert.Equal(en.Count, zh.Count);
        Assert.Equal(en.Count, vi.Count);

        foreach (var (key, enVal) in en)
        {
            Assert.True(vi.TryGetValue(key, out var viVal), $"Missing updater vi-VN key: {key}");
            Assert.True(viVal.IsNormalized(NormalizationForm.FormC), $"Non-NFC string in updater vi-VN key: {key}");

            var enPh = PlaceholderRegex.Matches(enVal).Select(m => m.Value).OrderBy(x => x, StringComparer.Ordinal).ToArray();
            var viPh = PlaceholderRegex.Matches(viVal).Select(m => m.Value).OrderBy(x => x, StringComparer.Ordinal).ToArray();
            Assert.Equal(enPh, viPh);
        }
    }

    [Fact]
    public void VietnameseGameOverlaysExistAndAreValidJson()
    {
        string locDir = Path.Combine(RepoRoot, "FufuLauncher", "Assets", "Localization");
        string achPath = Path.Combine(locDir, "achievements.vi-VN.json");
        string entPath = Path.Combine(locDir, "game-entities.vi-VN.json");

        Assert.True(File.Exists(achPath));
        Assert.True(File.Exists(entPath));

        using var achDoc = JsonDocument.Parse(File.ReadAllText(achPath));
        Assert.True(achDoc.RootElement.GetProperty("categories").EnumerateObject().Count() >= 60);
        Assert.True(achDoc.RootElement.GetProperty("items").EnumerateObject().Count() >= 1500);

        using var entDoc = JsonDocument.Parse(File.ReadAllText(entPath));
        Assert.True(entDoc.RootElement.GetProperty("byId").EnumerateObject().Count() >= 300);
        Assert.True(entDoc.RootElement.GetProperty("byCnName").EnumerateObject().Count() >= 300);
    }

    private static Dictionary<string, string> LoadResw(string path)
    {
        var doc = XDocument.Load(path);
        var dict = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var el in doc.Root!.Elements("data"))
        {
            string? key = el.Attribute("name")?.Value;
            if (string.IsNullOrEmpty(key)) continue;
            string value = string.Join("\n", el.Elements("value").Select(v => v.Value));
            dict[key] = value;
        }
        return dict;
    }
}
