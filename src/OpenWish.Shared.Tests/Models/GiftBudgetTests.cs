using OpenWish.Shared.Models;
using Xunit;

namespace OpenWish.Shared.Tests.Models;

public class GiftBudgetTests
{
    [Theory]
    [InlineData("75", "75")]
    [InlineData("75.50", "75.50")]
    [InlineData("0", "0")]
    [InlineData("50000000", "50000000")]
    [InlineData("999999999.9999", "999999999.9999")]
    public void Parse_AcceptsInvariantNonNegativeAmountsWithinTheLimit(string input, string expected)
    {
        Assert.Equal(decimal.Parse(expected, System.Globalization.CultureInfo.InvariantCulture), GiftBudget.Parse(input));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("not-a-number")]
    [InlineData("75,50")]
    [InlineData("-1")]
    [InlineData("1000000000")]
    public void Parse_RejectsMalformedOrOutOfRangeAmounts(string? input)
    {
        Assert.Null(GiftBudget.Parse(input));
    }
}