using System.Net;
using System.Net.Http.Json;
using FinCore.Api.Contracts;
using Xunit;

namespace FinCore.Tests.Integration;

[Collection(PostgresCollection.Name)]
[Trait("Category", "Integration")]
public sealed class TransferIntegrationTests(ApiHost host) : IClassFixture<ApiHost>
{
    private const long Fee = 250;

    private async Task<(Session Sender, AccountResponse SenderWallet, Session Receiver, AccountResponse ReceiverWallet)> PairAsync(long openingBalance = 100_000)
    {
        var sender = await host.RegisterAsync();
        var receiver = await host.RegisterAsync();
        var senderWallet = await host.OpenWalletAsync(sender, "EGP");
        var receiverWallet = await host.OpenWalletAsync(receiver, "EGP");
        await host.DepositAsync(sender, senderWallet.Id, openingBalance);
        return (sender, senderWallet, receiver, receiverWallet);
    }

    [SkippableFact]
    public async Task A_transfer_moves_the_amount_and_charges_the_fee_in_one_posting()
    {
        Skip.IfNot(host.Postgres.IsAvailable, "TEST_DATABASE_CONNECTION is not set");

        var (sender, senderWallet, receiver, receiverWallet) = await PairAsync();
        var key = Guid.NewGuid().ToString("N");

        var response = await host.TransferRawAsync(sender, senderWallet.Id, receiverWallet.Id, 10_000, "EGP", key);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);

        var transfer = await response.Content.ReadFromJsonAsync<TransferResponse>(ApiHost.Json);
        Assert.NotNull(transfer);
        Assert.StartsWith("TRF-", transfer!.Reference);
        Assert.Equal(Fee, transfer.FeeMinor);
        Assert.False(transfer.Replayed);

        Assert.Equal(100_000 - 10_000 - Fee, (await host.GetAccountAsync(sender, senderWallet.Id)).BalanceMinor);
        Assert.Equal(10_000, (await host.GetAccountAsync(receiver, receiverWallet.Id)).BalanceMinor);
    }

    [SkippableFact]
    public async Task The_posting_reads_back_with_every_line()
    {
        Skip.IfNot(host.Postgres.IsAvailable, "TEST_DATABASE_CONNECTION is not set");

        var (sender, senderWallet, _, receiverWallet) = await PairAsync();
        var created = await host.TransferRawAsync(sender, senderWallet.Id, receiverWallet.Id, 5_000, "EGP", Guid.NewGuid().ToString("N"));
        var transfer = await created.Content.ReadFromJsonAsync<TransferResponse>(ApiHost.Json);

        using var client = host.Authorized(sender.Token);
        var posting = await client.GetFromJsonAsync<PostingResponse>($"/api/v1/transfers/{transfer!.Reference}", ApiHost.Json);

        Assert.NotNull(posting);
        Assert.Equal(3, posting!.Lines.Count);
        Assert.Equal(5_250, posting.Lines.Single(line => line.Direction == "Debit").AmountMinor);
        Assert.Equal(5_000, posting.Lines.Single(line => line.AccountId == receiverWallet.Id).AmountMinor);
    }

    [SkippableFact]
    public async Task Replaying_the_same_key_answers_200_and_moves_nothing()
    {
        Skip.IfNot(host.Postgres.IsAvailable, "TEST_DATABASE_CONNECTION is not set");

        var (sender, senderWallet, _, receiverWallet) = await PairAsync();
        var key = Guid.NewGuid().ToString("N");

        var first = await host.TransferRawAsync(sender, senderWallet.Id, receiverWallet.Id, 7_000, "EGP", key);
        Assert.Equal(HttpStatusCode.Created, first.StatusCode);

        var replay = await host.TransferRawAsync(sender, senderWallet.Id, receiverWallet.Id, 7_000, "EGP", key);
        Assert.Equal(HttpStatusCode.OK, replay.StatusCode);

        var replayed = await replay.Content.ReadFromJsonAsync<TransferResponse>(ApiHost.Json);
        Assert.True(replayed!.Replayed);
        Assert.Equal(100_000 - 7_000 - Fee, (await host.GetAccountAsync(sender, senderWallet.Id)).BalanceMinor);
    }

    [SkippableFact]
    public async Task Reusing_a_key_for_a_different_amount_is_refused()
    {
        Skip.IfNot(host.Postgres.IsAvailable, "TEST_DATABASE_CONNECTION is not set");

        var (sender, senderWallet, _, receiverWallet) = await PairAsync();
        var key = Guid.NewGuid().ToString("N");

        await host.TransferRawAsync(sender, senderWallet.Id, receiverWallet.Id, 1_000, "EGP", key);
        var reuse = await host.TransferRawAsync(sender, senderWallet.Id, receiverWallet.Id, 2_000, "EGP", key);

        Assert.Equal(HttpStatusCode.Conflict, reuse.StatusCode);
        Assert.Equal("idempotency-key-reuse", await ApiHost.ProblemCodeAsync(reuse));
    }

    [SkippableFact]
    public async Task A_transfer_without_an_idempotency_key_is_refused_before_anything_moves()
    {
        Skip.IfNot(host.Postgres.IsAvailable, "TEST_DATABASE_CONNECTION is not set");

        var (sender, senderWallet, _, receiverWallet) = await PairAsync();

        var response = await host.TransferRawAsync(sender, senderWallet.Id, receiverWallet.Id, 1_000, "EGP", idempotencyKey: null);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("idempotency-key-required", await ApiHost.ProblemCodeAsync(response));
        Assert.Equal(100_000, (await host.GetAccountAsync(sender, senderWallet.Id)).BalanceMinor);
    }

    [SkippableFact]
    public async Task A_transfer_larger_than_the_balance_plus_the_fee_is_refused()
    {
        Skip.IfNot(host.Postgres.IsAvailable, "TEST_DATABASE_CONNECTION is not set");

        var (sender, senderWallet, _, receiverWallet) = await PairAsync(openingBalance: 1_000);

        // 800 + 250 fee = 1,050 against a balance of 1,000: the fee is part of the debit.
        var response = await host.TransferRawAsync(sender, senderWallet.Id, receiverWallet.Id, 800, "EGP", Guid.NewGuid().ToString("N"));

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal("insufficient-funds", await ApiHost.ProblemCodeAsync(response));
        Assert.Equal(1_000, (await host.GetAccountAsync(sender, senderWallet.Id)).BalanceMinor);
    }

    [SkippableFact]
    public async Task Two_currencies_cannot_be_mixed_in_one_transfer()
    {
        Skip.IfNot(host.Postgres.IsAvailable, "TEST_DATABASE_CONNECTION is not set");

        var (sender, senderWallet, receiver, _) = await PairAsync();
        var usdWallet = await host.OpenWalletAsync(receiver, "USD");

        var response = await host.TransferRawAsync(sender, senderWallet.Id, usdWallet.Id, 1_000, "EGP", Guid.NewGuid().ToString("N"));

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal("currency-mismatch", await ApiHost.ProblemCodeAsync(response));
    }

    [SkippableFact]
    public async Task A_frozen_wallet_cannot_send()
    {
        Skip.IfNot(host.Postgres.IsAvailable, "TEST_DATABASE_CONNECTION is not set");

        var (sender, senderWallet, _, receiverWallet) = await PairAsync();
        var admin = await host.PromoteToAdminAsync(await host.RegisterAsync());

        using (var adminClient = host.Authorized(admin.Token))
        {
            var freeze = await adminClient.PostAsync($"/api/v1/admin/accounts/{senderWallet.Id}/freeze", null);
            freeze.EnsureSuccessStatusCode();
        }

        var response = await host.TransferRawAsync(sender, senderWallet.Id, receiverWallet.Id, 1_000, "EGP", Guid.NewGuid().ToString("N"));

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal("account-not-active", await ApiHost.ProblemCodeAsync(response));
    }

    [SkippableFact]
    public async Task Somebody_elses_wallet_is_a_404_not_a_403()
    {
        Skip.IfNot(host.Postgres.IsAvailable, "TEST_DATABASE_CONNECTION is not set");

        var (_, senderWallet, receiver, receiverWallet) = await PairAsync();

        // The receiver tries to send money out of the sender's wallet.
        var response = await host.TransferRawAsync(receiver, senderWallet.Id, receiverWallet.Id, 1_000, "EGP", Guid.NewGuid().ToString("N"));

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [SkippableFact]
    public async Task Sending_to_the_same_wallet_is_a_400()
    {
        Skip.IfNot(host.Postgres.IsAvailable, "TEST_DATABASE_CONNECTION is not set");

        var (sender, senderWallet, _, _) = await PairAsync();

        var response = await host.TransferRawAsync(sender, senderWallet.Id, senderWallet.Id, 1_000, "EGP", Guid.NewGuid().ToString("N"));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("same-account", await ApiHost.ProblemCodeAsync(response));
    }
}
