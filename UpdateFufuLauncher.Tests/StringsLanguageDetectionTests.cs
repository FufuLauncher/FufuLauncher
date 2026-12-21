using Updater;
using Xunit;

namespace UpdateFufuLauncher.Tests;

public sealed class StringsLanguageDetectionTests
{
    [Theory]
    [InlineData(new[] { "UpdateFufuLauncher.exe", "--lang=vi-VN" }, "en", "vi-VN")]
    [InlineData(new[] { "UpdateFufuLauncher.exe", "--lang", "vi-VN" }, "zh", "vi-VN")]
    [InlineData(new[] { "UpdateFufuLauncher.exe", "--lang=zh-CN" }, "zh", "zh-CN")]
    [InlineData(new[] { "UpdateFufuLauncher.exe", "--lang=zh-CN" }, "en", "en-US")]
    [InlineData(new[] { "UpdateFufuLauncher.exe", "--lang=en-US" }, "zh", "zh-CN")]
    [InlineData(new[] { "UpdateFufuLauncher.exe", "--lang=fr-FR" }, "zh", "zh-CN")]
    [InlineData(new[] { "UpdateFufuLauncher.exe", "--lang=fr-FR" }, "de", "en-US")]
    [InlineData(new[] { "UpdateFufuLauncher.exe" }, "vi", "vi-VN")]
    [InlineData(new[] { "UpdateFufuLauncher.exe" }, "zh", "zh-CN")]
    [InlineData(new[] { "UpdateFufuLauncher.exe" }, "de", "en-US")]
    public void DetectLanguagePreservesNonVietnameseBehavior(string[] args, string systemIso, string expected)
    {
        Assert.Equal(expected, Strings.DetectLanguage(args, systemIso));
    }
}
