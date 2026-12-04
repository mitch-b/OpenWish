using System.Globalization;
using OpenWish.Shared.Localization;
using Xunit;

namespace OpenWish.Shared.Tests.Localization;

public sealed class UiTextTests
{
    [Theory]
    [InlineData(0, "0 подарунків")]
    [InlineData(1, "1 подарунок")]
    [InlineData(2, "2 подарунки")]
    [InlineData(5, "5 подарунків")]
    [InlineData(11, "11 подарунків")]
    [InlineData(14, "14 подарунків")]
    [InlineData(21, "21 подарунок")]
    [InlineData(24, "24 подарунки")]
    public void UkrainianCountsUseTheExpectedPluralForm(int count, string expected)
    {
        using var culture = new CultureScope("uk-UA");
        Assert.Equal(expected, UiText.Plural("Count.Gifts", count));
    }

    [Fact]
    public void ChangingTheLanguageKeepsPricesInDollars()
    {
        using (new CultureScope("en-US"))
        {
            Assert.Equal("$1,234.50", UiText.Money(1234.50m));
        }

        using (new CultureScope("uk-UA"))
        {
            Assert.Equal("1\u00a0234,50 $", UiText.Money(1234.50m));
        }
    }

    private sealed class CultureScope : IDisposable
    {
        private readonly CultureInfo _culture = CultureInfo.CurrentCulture;
        private readonly CultureInfo _uiCulture = CultureInfo.CurrentUICulture;

        public CultureScope(string culture)
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo(culture);
            CultureInfo.CurrentUICulture = CultureInfo.CurrentCulture;
        }

        public void Dispose()
        {
            CultureInfo.CurrentCulture = _culture;
            CultureInfo.CurrentUICulture = _uiCulture;
        }
    }
}