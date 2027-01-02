using FinCore.Domain;
using Xunit;

namespace FinCore.Tests.Unit;

/// <summary>
/// A reversal is the only way money comes back, so these tests are about the two properties that
/// make it safe: it is the exact mirror of what it undoes, and nothing can be undone twice.
/// </summary>
[Trait("Category", "Unit")]
public sealed class ReversalTests
{
    private static readonly DateTimeOffset Now = new(2027, 1, 2, 12, 0, 0, TimeSpan.Zero);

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

    private static JournalEntry Transfer(Account from, Account to, Account fee, long amountMinor, long feeMinor)
    {
        var entry = Entry();
        entry.Post(from, EntryDirection.Debit, amountMinor + feeMinor);
        entry.Post(to, EntryDirection.Credit, amountMinor);

        if (feeMinor > 0)
        {
            entry.Post(fee, EntryDirection.Credit, feeMinor);
        }

        entry.EnsureBalanced();
        return entry;
    }

    [Fact]
    public void A_new_posting_is_posted_and_points_at_nothing()
    {
        var entry = Entry();

        Assert.Equal(JournalStatus.Posted, entry.Status);
        Assert.Null(entry.ReversalOfEntryId);
        Assert.Null(entry.ReversedByEntryId);
    }

    [Fact]
    public void Reversing_marks_the_original_and_links_both_directions()
    {
        var (from, to, fee) = Accounts();
        var original = Transfer(from, to, fee, 10_000, 250);
        var reversal = JournalEntry.Create(
            JournalKind.Reversal, original.UserId, "key", "hash", "refund", "correlation", Now, original.Id);

        original.MarkReversed(reversal.Id);

        Assert.Equal(JournalStatus.Reversed, original.Status);
        Assert.Equal(reversal.Id, original.ReversedByEntryId);
        Assert.Equal(original.Id, reversal.ReversalOfEntryId);
        Assert.Equal(JournalStatus.Posted, reversal.Status);
    }

    [Fact]
    public void The_mirror_of_a_three_line_posting_puts_every_balance_back()
    {
        var (from, to, fee) = Accounts(openingBalance: 100_000);
        var original = Transfer(from, to, fee, 10_000, 250);

        Assert.Equal(89_750, from.BalanceMinor);
        Assert.Equal(10_000, to.BalanceMinor);
        Assert.Equal(250, fee.BalanceMinor);

        var reversal = JournalEntry.Create(
            JournalKind.Reversal, original.UserId, null, null, "refund", null, Now, original.Id);

        foreach (var line in original.Lines.OrderBy(line => line.Id))
        {
            var account = line.AccountId == from.Id ? from : line.AccountId == to.Id ? to : fee;
            var direction = line.Direction == EntryDirection.Debit ? EntryDirection.Credit : EntryDirection.Debit;
            reversal.Post(account, direction, line.AmountMinor);
        }

        reversal.EnsureBalanced();

        Assert.Equal(100_000, from.BalanceMinor);
        Assert.Equal(0, to.BalanceMinor);
        Assert.Equal(0, fee.BalanceMinor);
        Assert.Equal(original.CreditedMinor, reversal.Lines.Sum(line => line.AmountMinor) / 2);
    }

    [Fact]
    public void A_reversal_cannot_be_reversed()
    {
        var reversal = Entry(JournalKind.Reversal);

        var error = Assert.Throws<EntryNotReversibleException>(reversal.EnsureReversible);
        Assert.Contains("itself a reversal", error.Reason, StringComparison.Ordinal);
    }

    [Fact]
    public void An_already_reversed_posting_cannot_be_reversed_again()
    {
        var (from, to, fee) = Accounts();
        var original = Transfer(from, to, fee, 1_000, 0);
        original.MarkReversed(Guid.CreateVersion7());

        var error = Assert.Throws<EntryNotReversibleException>(original.EnsureReversible);
        Assert.Contains("already reversed", error.Reason, StringComparison.Ordinal);
    }

    [Fact]
    public void Marking_an_already_reversed_posting_is_refused_rather_than_overwritten()
    {
        var (from, to, fee) = Accounts();
        var original = Transfer(from, to, fee, 1_000, 0);
        var first = Guid.CreateVersion7();
        original.MarkReversed(first);

        Assert.Throws<EntryNotReversibleException>(() => original.MarkReversed(Guid.CreateVersion7()));
        Assert.Equal(first, original.ReversedByEntryId);
    }

    [Fact]
    public void A_reversal_reference_is_prefixed_rev_and_dated()
    {
        var entry = JournalEntry.Create(
            JournalKind.Reversal, Guid.CreateVersion7(), null, null, "refund", null, Now, Guid.CreateVersion7());

        Assert.StartsWith("REV-20270102-", entry.Reference);
    }

    [Fact]
    public void A_two_line_posting_mirrors_back_to_its_starting_balances()
    {
        // The mirror of a two-line posting is two lines, which is the minimum an entry can have.
        var (from, to, _) = Accounts();
        var entry = Entry(JournalKind.Deposit);
        entry.Post(from, EntryDirection.Debit, 500);
        entry.Post(to, EntryDirection.Credit, 500);

        var reversal = Entry(JournalKind.Reversal);
        reversal.Post(from, EntryDirection.Credit, 500);
        reversal.Post(to, EntryDirection.Debit, 500);
        reversal.EnsureBalanced();

        Assert.Equal(2, reversal.Lines.Count);
        Assert.Equal(20_000, from.BalanceMinor);
        Assert.Equal(0, to.BalanceMinor);
    }
}
