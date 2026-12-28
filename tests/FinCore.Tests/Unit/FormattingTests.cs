using FinCore.Api.Application;
using Xunit;

namespace FinCore.Tests.Unit;

[Trait("Category", "Unit")]
public sealed class FormattingTests
{
    [Theory]
    [InlineData(0, "0.00")]
    [InlineData(5, "0.05")]
    [InlineData(50, "0.50")]
    [InlineData(1_250, "12.50")]
    [InlineData(2_500_000, "25000.00")]
    [InlineData(123_456_789, "1234567.89")]
    public void Minor_units_are_shown_with_two_decimals(long minor, string expected)
    {
        Assert.Equal(expected, AccountService.FormatMinor(minor));
    }
}
