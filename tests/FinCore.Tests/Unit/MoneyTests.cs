using FinCore.Domain;
using Xunit;

namespace FinCore.Tests.Unit;

[Trait("Category", "Unit")]
public sealed class MoneyTests
{
    [Fact]
    public void Normalise_uppercases_a_three_letter_code()
    {
        Assert.Equal("EGP", Money.Normalise("egp"));
    }

    [Theory]
    [InlineData("")]
    [InlineData("  ")]
    [InlineData("EG")]
    [InlineData("EGPT")]
    [InlineData("E1P")]
    public void Normalise_rejects_anything_that_is_not_a_three_letter_code(string code)
    {
        Assert.Throws<DomainValidationException>(() => Money.Normalise(code));
    }

    [Fact]
    public void Addition_keeps_the_currency()
    {
        var sum = Money.Of(1250, "EGP") + Money.Of(750, "EGP");

        Assert.Equal(2000, sum.Minor);
        Assert.Equal("EGP", sum.Currency);
    }

    [Fact]
    public void Adding_two_currencies_throws_instead_of_adding_apples_to_oranges()
    {
        Assert.Throws<CurrencyMismatchException>(() => Money.Of(100, "EGP") + Money.Of(100, "USD"));
    }

    [Fact]
    public void Subtraction_can_go_negative_so_a_caller_can_see_an_overdraft_before_refusing_it()
    {
        var result = Money.Of(500, "EGP") - Money.Of(800, "EGP");

        Assert.Equal(-300, result.Minor);
    }

    [Fact]
    public void ToString_shows_two_decimals()
    {
        Assert.Equal("12.50 EGP", Money.Of(1250, "EGP").ToString());
        Assert.Equal("0.00 USD", Money.Zero("usd").ToString());
    }

    [Fact]
    public void Comparison_uses_the_minor_units()
    {
        Assert.True(Money.Of(100, "EGP").CompareTo(Money.Of(99, "EGP")) > 0);
        Assert.Throws<CurrencyMismatchException>(() => Money.Of(100, "EGP").CompareTo(Money.Of(100, "USD")));
    }

    [Fact]
    public void Integer_arithmetic_does_not_drift_the_way_floating_point_does()
    {
        // 0.1 + 0.2 in double is 0.30000000000000004; in minor units it is exactly 30.
        var total = Money.Of(10, "EGP") + Money.Of(20, "EGP");

        Assert.Equal(30, total.Minor);
        Assert.Equal("0.30 EGP", total.ToString());
    }
}
