using FufuLauncher.ViewModels;
using Xunit;

namespace FufuLauncher.Tests;

public sealed class AgreementDocumentTests
{
    [Theory]
    [InlineData(0, true)]
    [InlineData(6, false)]
    [InlineData(1200, false)]
    public void TranslationReplacesOnlyAutomaticReadCreditAndKeepsOriginal(double height, bool fits)
    {
        var document = new AgreementDocument();
        document.ShowOriginal("original");
        Assert.Equal("original", document.Text);
        document.OnLayout(0);
        Assert.True(document.HasRead);

        document.TryShowTranslation("original", "translated");
        Assert.False(document.HasRead);
        Assert.True(document.HasTranslation);
        Assert.Equal("original", document.OriginalText);
        Assert.Equal("translated", document.Text);
        document.OnLayout(height);
        document.OnScroll(0, height);
        Assert.Equal(fits, document.HasRead);
        document.OnScroll(height, height);
        Assert.True(document.HasRead);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void NoAutomaticReplacementAfterReadingOrChecking(bool check, bool uncheck)
    {
        var document = new AgreementDocument();
        document.ShowOriginal("original");
        if (check)
        {
            document.OnLayout(0);
            document.IsChecked = true;
            if (uncheck) document.IsChecked = false;
        }
        else
        {
            document.OnScroll(95, 100);
        }

        document.TryShowTranslation("original", "translated");
        Assert.False(document.HasTranslation);
        Assert.True(document.HasRead);
        Assert.Equal(check && !uncheck, document.IsChecked);
        Assert.Equal("original", document.Text);
    }

    [Fact]
    public void EmptyOrStaleTranslationDoesNotAffectDisplayedAgreement()
    {
        var document = new AgreementDocument();
        document.ShowOriginal("current");
        document.OnLayout(0);
        document.TryShowTranslation("previous", "old");
        document.TryShowTranslation("current", " ");
        Assert.True(document.HasRead);
        Assert.False(document.HasTranslation);
        Assert.Equal("current", document.Text);
    }
}
