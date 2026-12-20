using Updater;
using Xunit;

namespace UpdateFufuLauncher.Tests;

public sealed class StringsLanguageDetectionTests
{
    [Theory]
    [InlineData(new[] { "UpdateFufuLauncher.exe", "--lang=vi-VN" }, "en", "vi-VN")]
    [InlineData(new[] { "UpdateFufuLauncher.exe", "--lang", "vi-VN" }, "zh", "vi-VN")]
    [InlineData(new[] { "UpdateFufuLauncher.exe", "--lang=zh-CN" }, "vi", "zh-CN")]
    [InlineData(new[] { "UpdateFufuLauncher.exe", "--lang", "en-US" }, "vi", "en-US")]
    [InlineData(new[] { "UpdateFufuLauncher.exe", "--lang=fr-FR" }, "vi", "en-US")]
    [InlineData(new[] { "UpdateFufuLauncher.exe", "--lang", "ja-JP" }, "zh", "en-US")]
    [InlineData(new[] { "UpdateFufuLauncher.exe" }, "vi", "vi-VN")]
    [InlineData(new[] { "UpdateFufuLauncher.exe" }, "zh", "zh-CN")]
    [InlineData(new[] { "UpdateFufuLauncher.exe" }, "de", "en-US")]
    public void DetectLanguageHandlesExplicitFlagAndSystemFallback(string[] args, string systemIso, string expected)
    {
        Assert.Equal(expected, Strings.DetectLanguage(args, systemIso));
    }
}
