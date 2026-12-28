using FinCore.Domain;
using Xunit;

namespace FinCore.Tests.Unit;

[Trait("Category", "Unit")]
public sealed class JournalEntryTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 28, 12, 0, 0, TimeSpan.Zero);

    private static (Account From, Account To, Account Fee) Accounts(long openingBalance = 20_000)
    {
        var from = Account.Open(Guid.CreateVersion7(), "ACC-EGP-1", "EGP");
        from.Credit(openingBalance);
        var to = Account.Open(Guid.CreateVersion7(), "ACC-EGP-2", "EGP");
        var fee = Account.OpenSystem("SYS-FEES-EGP", "EGP");
        return (from, to, fee);
    }

    private static JournalEntry Entry(JournalKind kind = JournalKind.Transfer) =>
        JournalEntry.Create(kind, Guid.CreateVersion7(), null, null, "test", "correlation", Now);

    [Fact]
    public void A_two_line_posting_moves_both_accounts_and_balances()
    {
        var (from, to, _) = Accounts();
        var entry = Entry();

        entry.Post(from, EntryDirection.Debit, 1_500);
        entry.Post(to, EntryDirection.Credit, 1_500);
        entry.EnsureBalanced();

        Assert.Equal(18_500, from.BalanceMinor);
        Assert.Equal(1_500, to.BalanceMinor);
        Assert.Equal(2, entry.Lines.Count);
        Assert.Equal(18_500, entry.Lines[0].BalanceAfterMinor);
        Assert.Equal(1_500, entry.Lines[1].BalanceAfterMinor);
    }

    [Fact]
    public void A_three_line_posting_with_a_fee_still_balances()
    {
        var (from, to, fee) = Accounts();
        var entry = Entry();

        entry.Post(from, EntryDirection.Debit, 10_250);
        entry.Post(to, EntryDirection.Credit, 10_000);
        entry.Post(fee, EntryDirection.Credit, 250);
        entry.EnsureBalanced();

        Assert.Equal(3, entry.Lines.Count);
        Assert.Equal(250, fee.BalanceMinor);
        Assert.Equal(-250, from.BalanceMinor - 10_000);
    }

    [Fact]
    public void An_unbalanced_posting_is_refused()
    {
        var (from, to, _) = Accounts();
        var entry = Entry();

        entry.Post(from, EntryDirection.Debit, 1_000);
        entry.Post(to, EntryDirection.Credit, 999);

        var error = Assert.Throws<UnbalancedJournalEntryException>(entry.EnsureBalanced);
        Assert.Equal(1_000, error.Debits);
        Assert.Equal(999, error.Credits);
    }

    [Fact]
    public void A_single_line_is_not_an_entry()
    {
        var (from, _, _) = Accounts();
        var entry = Entry();

        entry.Post(from, EntryDirection.Debit, 100);

        Assert.Throws<UnbalancedJournalEntryException>(entry.EnsureBalanced);
    }

    [Fact]
    public void A_line_carries_the_currency_of_the_account_it_moved()
    {
        var usd = Account.OpenSystem("SYS-FEES-USD", "USD");
        var entry = Entry();

        var line = entry.Post(usd, EntryDirection.Credit, 100);

        Assert.Equal("USD", line.Currency);
        Assert.Equal(100, line.BalanceAfterMinor);
        Assert.Equal(100, usd.BalanceMinor);
    }

    [Fact]
    public void Posting_more_than_the_balance_leaves_the_account_untouched()
    {
        var (from, to, _) = Accounts(openingBalance: 100);
        var entry = Entry();

        Assert.Throws<InsufficientFundsException>(() => entry.Post(from, EntryDirection.Debit, 101));

        Assert.Equal(100, from.BalanceMinor);
        Assert.Equal(0, to.BalanceMinor);
        Assert.Empty(entry.Lines);
    }

    [Theory]
    [InlineData(JournalKind.Transfer, "TRF")]
    [InlineData(JournalKind.Deposit, "DEP")]
    [InlineData(JournalKind.Withdrawal, "WDR")]
    [InlineData(JournalKind.Adjustment, "ADJ")]
    public void References_carry_the_kind_the_date_and_a_short_suffix(JournalKind kind, string prefix)
    {
        var entry = Entry(kind);

        Assert.StartsWith($"{prefix}-20261228-", entry.Reference);
        Assert.Equal(prefix.Length + 1 + 8 + 1 + 8, entry.Reference.Length);
    }

    [Fact]
    public void Two_entries_never_share_a_reference()
    {
        var references = Enumerable.Range(0, 200).Select(_ => Entry().Reference).ToHashSet();

        Assert.Equal(200, references.Count);
    }

    [Fact]
    public void Credited_total_is_what_the_entry_moved_not_what_it_charged()
    {
        var (from, to, fee) = Accounts();
        var entry = Entry();

        entry.Post(from, EntryDirection.Debit, 10_250);
        entry.Post(to, EntryDirection.Credit, 10_000);
        entry.Post(fee, EntryDirection.Credit, 250);

        Assert.Equal(10_250, entry.CreditedMinor);
    }

    [Fact]
    public void A_blank_description_is_stored_as_null_rather_than_an_empty_string()
    {
        var entry = JournalEntry.Create(JournalKind.Transfer, Guid.CreateVersion7(), null, null, "   ", null, Now);

        Assert.Null(entry.Description);
    }
}
