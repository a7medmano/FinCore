using System.Net;
using FinCore.Api.Contracts;
using Xunit;

namespace FinCore.Tests.Integration;

/// <summary>
/// A refund is the one operation a customer asks for when something went wrong, so it is tested
/// the way it will be used: end to end, against a real database, with the same HTTP pipeline a
/// client would hit.
/// </summary>
[Collection(PostgresCollection.Name)]
[Trait("Category", "Integration")]
public sealed class ReversalIntegrationTests(ApiHost host) : IClassFixture<ApiHost>
{
    private const long Fee = 250;

    private async Task<(Session Sender, AccountResponse SenderWallet, Session Receiver, AccountResponse ReceiverWallet, string Reference)>
        TransferAsync(long openingBalance = 100_000, long amountMinor = 10_000)
    {
        var sender = await host.RegisterAsync();
        var receiver = await host.RegisterAsync();
        var senderWallet = await host.OpenWalletAsync(sender, "EGP");
        var receiverWallet = await host.OpenWalletAsync(receiver, "EGP");
        await host.DepositAsync(sender, senderWallet.Id, openingBalance);

        var created = await host.TransferRawAsync(
            sender, senderWallet.Id, receiverWallet.Id, amountMinor, "EGP", Guid.NewGuid().ToString("N"));
        created.EnsureSuccessStatusCode();

        var transfer = await created.Content.ReadFromJsonAsync<TransferResponse>(ApiHost.Json);
        return (sender, senderWallet, receiver, receiverWallet, transfer!.Reference);
    }

    [SkippableFact]
    public async Task A_reversal_puts_the_amount_and_the_fee_back_and_marks_the_original()
    {
        Skip.IfNot(host.Postgres.IsAvailable, "TEST_DATABASE_CONNECTION is not set");

        var (sender, senderWallet, receiver, receiverWallet, reference) = await TransferAsync();

        var response = await host.ReverseRawAsync(sender, reference, Guid.NewGuid().ToString("N"));
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);

        var reversal = await response.Content.ReadFromJsonAsync<ReversalResponse>(ApiHost.Json);
        Assert.NotNull(reversal);
        Assert.StartsWith("REV-", reversal!.Reference);
        Assert.Equal(reference, reversal.Reverses);
        Assert.Equal(10_000 + Fee, reversal.AmountMinor);
        Assert.False(reversal.Replayed);

        Assert.Equal(100_000, (await host.GetAccountAsync(sender, senderWallet.Id)).BalanceMinor);
        Assert.Equal(0, (await host.GetAccountAsync(receiver, receiverWallet.Id)).BalanceMinor);

        var original = await host.GetPostingAsync(sender, reference);
        Assert.Equal("Reversed", original.Status);
        Assert.Equal(reversal.Reference, original.ReversedBy);

        var written = await host.GetPostingAsync(sender, reversal.Reference);
        Assert.Equal("Reversal", written.Kind);
        Assert.Equal(reference, written.ReversalOf);
    }

    [SkippableFact]
    public async Task A_reversal_without_an_idempotency_key_is_refused()
    {
        Skip.IfNot(host.Postgres.IsAvailable, "TEST_DATABASE_CONNECTION is not set");

        var (sender, senderWallet, _, _, reference) = await TransferAsync();

        var response = await host.ReverseRawAsync(sender, reference, idempotencyKey: null);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("idempotency-key-required", await ApiHost.ProblemCodeAsync(response));
        Assert.Equal(100_000 - 10_000 - Fee, (await host.GetAccountAsync(sender, senderWallet.Id)).BalanceMinor);
    }

    [SkippableFact]
    public async Task Replaying_a_reversal_answers_200_and_moves_nothing_again()
    {
        Skip.IfNot(host.Postgres.IsAvailable, "TEST_DATABASE_CONNECTION is not set");

        var (sender, senderWallet, _, _, reference) = await TransferAsync();
        string key = Guid.NewGuid().ToString("N");

        var first = await host.ReverseRawAsync(sender, reference, key);
        Assert.Equal(HttpStatusCode.Created, first.StatusCode);

        var replay = await host.ReverseRawAsync(sender, reference, key);
        Assert.Equal(HttpStatusCode.OK, replay.StatusCode);

        var replayed = await replay.Content.ReadFromJsonAsync<ReversalResponse>(ApiHost.Json);
        Assert.True(replayed!.Replayed);
        Assert.Equal(100_000, (await host.GetAccountAsync(sender, senderWallet.Id)).BalanceMinor);
    }

    [SkippableFact]
    public async Task Reversing_the_same_posting_twice_is_refused()
    {
        Skip.IfNot(host.Postgres.IsAvailable, "TEST_DATABASE_CONNECTION is not set");

        var (sender, _, _, _, reference) = await TransferAsync();
        (await host.ReverseRawAsync(sender, reference, Guid.NewGuid().ToString("N"))).EnsureSuccessStatusCode();

        var second = await host.ReverseRawAsync(sender, reference, Guid.NewGuid().ToString("N"));

        Assert.Equal(HttpStatusCode.Conflict, second.StatusCode);
        Assert.Equal("entry-not-reversible", await ApiHost.ProblemCodeAsync(second));
    }

    [SkippableFact]
    public async Task Reversing_a_reversal_is_refused()
    {
        Skip.IfNot(host.Postgres.IsAvailable, "TEST_DATABASE_CONNECTION is not set");

        var (sender, _, _, _, reference) = await TransferAsync();
        var created = await host.ReverseRawAsync(sender, reference, Guid.NewGuid().ToString("N"));
        var reversal = await created.Content.ReadFromJsonAsync<ReversalResponse>(ApiHost.Json);

        var response = await host.ReverseRawAsync(sender, reversal!.Reference, Guid.NewGuid().ToString("N"));

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal("entry-not-reversible", await ApiHost.ProblemCodeAsync(response));
    }

    [SkippableFact]
    public async Task A_reversal_fails_when_the_receiver_already_spent_the_money()
    {
        Skip.IfNot(host.Postgres.IsAvailable, "TEST_DATABASE_CONNECTION is not set");

        var (sender, senderWallet, receiver, receiverWallet, reference) = await TransferAsync();

        // The receiver passes the money on, so there is nothing left to take back.
        var onward = await host.RegisterAsync();
        var onwardWallet = await host.OpenWalletAsync(onward, "EGP");
        (await host.TransferRawAsync(
            receiver, receiverWallet.Id, onwardWallet.Id, 9_750, "EGP", Guid.NewGuid().ToString("N")))
            .EnsureSuccessStatusCode();

        var response = await host.ReverseRawAsync(sender, reference, Guid.NewGuid().ToString("N"));

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal("insufficient-funds", await ApiHost.ProblemCodeAsync(response));

        // Nothing moved, and the original posting still stands.
        Assert.Equal(100_000 - 10_000 - Fee, (await host.GetAccountAsync(sender, senderWallet.Id)).BalanceMinor);
        Assert.Equal("Posted", (await host.GetPostingAsync(sender, reference)).Status);
    }

    [SkippableFact]
    public async Task Somebody_elses_posting_cannot_be_reversed()
    {
        Skip.IfNot(host.Postgres.IsAvailable, "TEST_DATABASE_CONNECTION is not set");

        var (_, _, receiver, _, reference) = await TransferAsync();
        var stranger = await host.RegisterAsync();

        var response = await host.ReverseRawAsync(stranger, reference, Guid.NewGuid().ToString("N"));

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [SkippableFact]
    public async Task The_transaction_feed_lists_postings_and_filters_by_status_and_kind()
    {
        Skip.IfNot(host.Postgres.IsAvailable, "TEST_DATABASE_CONNECTION is not set");

        var (sender, _, _, _, reference) = await TransferAsync();
        (await host.ReverseRawAsync(sender, reference, Guid.NewGuid().ToString("N"))).EnsureSuccessStatusCode();

        var all = await host.ListTransactionsAsync(sender);
        Assert.Equal(3, all.Items.Count); // deposit, transfer, reversal
        Assert.Equal(reference, all.Items.Single(item => item.Kind == "Transfer").Reference);
        Assert.Equal("Reversed", all.Items.Single(item => item.Kind == "Transfer").Status);
        Assert.Equal("Posted", all.Items.Single(item => item.Kind == "Reversal").Status);

        var reversed = await host.ListTransactionsAsync(sender, "?status=Reversed");
        Assert.Single(reversed.Items);
        Assert.Equal(reference, reversed.Items[0].Reference);
        Assert.NotNull(reversed.Items[0].ReversedBy);

        var reversals = await host.ListTransactionsAsync(sender, "?kind=Reversal");
        Assert.Single(reversals.Items);
        Assert.Equal(reference, reversals.Items[0].ReversalOf);

        var deposits = await host.ListTransactionsAsync(sender, "?kind=Deposit");
        Assert.Single(deposits.Items);
        Assert.Equal(100_000, deposits.Items[0].AmountMinor);
    }

    [SkippableFact]
    public async Task An_unknown_filter_value_is_a_400_rather_than_silently_ignored()
    {
        Skip.IfNot(host.Postgres.IsAvailable, "TEST_DATABASE_CONNECTION is not set");

        var session = await host.RegisterAsync();

        using var client = host.Authorized(session.Token);
        var response = await client.GetAsync("/api/v1/transactions?status=3");

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("validation-failed", await ApiHost.ProblemCodeAsync(response));
    }

    [SkippableFact]
    public async Task A_statement_line_carries_the_status_of_its_posting()
    {
        Skip.IfNot(host.Postgres.IsAvailable, "TEST_DATABASE_CONNECTION is not set");

        var (sender, senderWallet, _, _, reference) = await TransferAsync();
        (await host.ReverseRawAsync(sender, reference, Guid.NewGuid().ToString("N"))).EnsureSuccessStatusCode();

        using var client = host.Authorized(sender.Token);
        var statement = await client.GetFromJsonAsync<StatementResponse>(
            $"/api/v1/accounts/{senderWallet.Id}/statement", ApiHost.Json);

        Assert.NotNull(statement);
        var debit = statement!.Items.Single(item => item.Reference == reference);
        Assert.Equal("Reversed", debit.Status);
    }
}
