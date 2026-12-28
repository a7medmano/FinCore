using FinCore.Domain;
using Xunit;

namespace FinCore.Tests.Unit;

[Trait("Category", "Unit")]
public sealed class AccountTests
{
    private static readonly Guid Owner = Guid.CreateVersion7();

    [Fact]
    public void A_new_account_starts_empty_and_active()
    {
        var account = Account.Open(Owner, "acc-egp-1", "egp");

        Assert.Equal(0, account.BalanceMinor);
        Assert.Equal(AccountStatus.Active, account.Status);
        Assert.Equal("EGP", account.Currency);
        Assert.Equal("ACC-EGP-1", account.Code);
        Assert.False(account.IsSystem);
        Assert.NotEqual(Guid.Empty, account.Id);
    }

    [Fact]
    public void A_system_account_may_go_negative_because_it_is_the_outside_world()
    {
        var settlement = Account.OpenSystem("SYS-SETTLEMENT-EGP", "EGP");

        Assert.Equal(-1_000, settlement.Debit(1_000));
    }

    [Fact]
    public void A_customer_account_may_not_go_negative_even_by_one_unit()
    {
        var account = Account.Open(Owner, "ACC-EGP-1", "EGP");
        account.Credit(100);

        Assert.Throws<InsufficientFundsException>(() => account.Debit(101));
    }

    [Fact]
    public void A_system_account_has_no_owner()
    {
        var account = Account.OpenSystem("SYS-SETTLEMENT-EGP", "EGP");

        Assert.Null(account.UserId);
        Assert.True(account.IsSystem);
    }

    [Fact]
    public void Credit_returns_the_new_balance_and_bumps_the_version()
    {
        var account = Account.Open(Owner, "ACC-EGP-1", "EGP");

        Assert.Equal(500, account.Credit(500));
        Assert.Equal(700, account.Credit(200));
        Assert.Equal(700, account.BalanceMinor);
        Assert.Equal(2, account.Version);
    }

    [Fact]
    public void Debit_takes_money_out()
    {
        var account = Account.Open(Owner, "ACC-EGP-1", "EGP");
        account.Credit(1000);

        Assert.Equal(400, account.Debit(600));
    }

    [Fact]
    public void Debit_refuses_to_cross_zero_and_says_how_much_was_there()
    {
        var account = Account.Open(Owner, "ACC-EGP-1", "EGP");
        account.Credit(300);

        var error = Assert.Throws<InsufficientFundsException>(() => account.Debit(301));

        Assert.Equal(300, error.AvailableMinor);
        Assert.Equal(301, error.RequestedMinor);
        Assert.Equal(300, account.BalanceMinor);
    }

    [Fact]
    public void Debiting_exactly_the_balance_is_allowed()
    {
        var account = Account.Open(Owner, "ACC-EGP-1", "EGP");
        account.Credit(300);

        Assert.Equal(0, account.Debit(300));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void A_posting_of_zero_or_less_is_not_an_amount(long amount)
    {
        var account = Account.Open(Owner, "ACC-EGP-1", "EGP");

        Assert.Throws<InvalidAmountException>(() => account.Credit(amount));
        Assert.Throws<InvalidAmountException>(() => account.Debit(amount));
    }

    [Fact]
    public void A_frozen_account_cannot_move_money_in_either_direction()
    {
        var account = Account.Open(Owner, "ACC-EGP-1", "EGP");
        account.Credit(500);
        account.Freeze();

        Assert.Equal(AccountStatus.Frozen, account.Status);
        Assert.Throws<AccountNotActiveException>(() => account.Debit(100));
        Assert.Throws<AccountNotActiveException>(() => account.Credit(100));
    }

    [Fact]
    public void Unfreezing_lets_it_move_again()
    {
        var account = Account.Open(Owner, "ACC-EGP-1", "EGP");
        account.Freeze();
        account.Unfreeze();

        Assert.Equal(AccountStatus.Active, account.Status);
        Assert.Equal(100, account.Credit(100));
    }

    [Fact]
    public void A_closed_account_cannot_be_reopened_by_unfreezing()
    {
        var account = Account.Open(Owner, "ACC-EGP-1", "EGP");
        account.Freeze();

        // Closed is reachable through the domain only via Freeze + Close, which the API does not
        // expose; the rule under test is that Unfreeze refuses a Closed account.
        typeof(Account).GetProperty(nameof(Account.Status))!
            .SetValue(account, AccountStatus.Closed);

        Assert.Throws<AccountNotActiveException>(() => account.Unfreeze());
    }

    [Fact]
    public void Reconcile_sets_the_balance_the_integrity_check_computed()
    {
        var account = Account.Open(Owner, "ACC-EGP-1", "EGP");

        account.Reconcile(1234);

        Assert.Equal(1234, account.BalanceMinor);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void An_account_needs_a_code(string code)
    {
        Assert.Throws<DomainValidationException>(() => Account.Open(Owner, code, "EGP"));
    }

    [Fact]
    public void A_code_longer_than_the_column_is_refused_before_the_database_sees_it()
    {
        Assert.Throws<DomainValidationException>(() => Account.Open(Owner, new string('A', 41), "EGP"));
    }
}
