using System.Net;
using FinCore.Api.Contracts;
using Xunit;

namespace FinCore.Tests.Integration;

/// <summary>
/// The two calls a real client makes before it sends money: find the wallet, then show the total.
/// Both are reads, and both have to be honest about what they do and do not promise.
/// </summary>
[Collection(PostgresCollection.Name)]
[Trait("Category", "Integration")]
public sealed class LookupAndPreviewIntegrationTests(ApiHost host) : IClassFixture<ApiHost>
{
    private const long Fee = 250;

    private async Task<(Session Session, AccountResponse Wallet)> CustomerAsync(string currency = "EGP")
    {
        var session = await host.RegisterAsync();
        var wallet = await host.OpenWalletAsync(session, currency);
        return (session, wallet);
    }

    [SkippableFact]
    public async Task A_wallet_can_be_found_by_its_code_and_the_answer_carries_no_balance()
    {
        Skip.IfNot(host.Postgres.IsAvailable, "TEST_DATABASE_CONNECTION is not set");

        var (_, wallet) = await CustomerAsync();

        using var client = host.Authorized((await CustomerAsync()).Session.Token);
        var response = await client.GetAsync($"/api/v1/accounts/lookup?code={wallet.Code}");
        response.EnsureSuccessStatusCode();

        string raw = await response.Content.ReadAsStringAsync();
        Assert.DoesNotContain("balance", raw, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("balanceMinor", raw, StringComparison.OrdinalIgnoreCase);

        var found = await response.Content.ReadFromJsonAsync<AccountLookupListResponse>(ApiHost.Json);
        var row = Assert.Single(found!.Wallets);
        Assert.Equal(wallet.Id, row.AccountId);
        Assert.Equal(wallet.Code, row.Code);
        Assert.Equal("EGP", row.Currency);
        Assert.Equal("Test User", row.OwnerName);
        Assert.False(row.IsSelf);
    }

    [SkippableFact]
    public async Task An_email_finds_every_wallet_its_owner_holds()
    {
        Skip.IfNot(host.Postgres.IsAvailable, "TEST_DATABASE_CONNECTION is not set");

        var (owner, egp) = await CustomerAsync("EGP");
        var usd = await host.OpenWalletAsync(owner, "USD");

        var (finder, _) = await CustomerAsync();

        using var client = host.Authorized(finder.Token);
        var found = await client.GetFromJsonAsync<AccountLookupListResponse>(
            $"/api/v1/accounts/lookup?email={Uri.EscapeDataString(owner.Email)}", ApiHost.Json);

        Assert.NotNull(found);
        Assert.Equal(2, found!.Wallets.Count);
        Assert.Contains(found.Wallets, row => row.AccountId == egp.Id);
        Assert.Contains(found.Wallets, row => row.AccountId == usd.Id);
        Assert.All(found.Wallets, row => Assert.False(row.IsSelf));
    }

    [SkippableFact]
    public async Task Your_own_wallet_is_marked_as_yours()
    {
        Skip.IfNot(host.Postgres.IsAvailable, "TEST_DATABASE_CONNECTION is not set");

        var (session, wallet) = await CustomerAsync();

        using var client = host.Authorized(session.Token);
        var found = await client.GetFromJsonAsync<AccountLookupListResponse>(
            $"/api/v1/accounts/lookup?code={wallet.Code}", ApiHost.Json);

        Assert.True(Assert.Single(found!.Wallets).IsSelf);
    }

    [SkippableTheory]
    [InlineData("/api/v1/accounts/lookup")]
    [InlineData("/api/v1/accounts/lookup?code=ACC-EGP-1&email=someone@fincore.test")]
    public async Task The_lookup_needs_exactly_one_of_code_or_email(string url)
    {
        Skip.IfNot(host.Postgres.IsAvailable, "TEST_DATABASE_CONNECTION is not set");

        var (session, _) = await CustomerAsync();

        using var client = host.Authorized(session.Token);
        var response = await client.GetAsync(url);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("validation-failed", await ApiHost.ProblemCodeAsync(response));
    }

    [SkippableFact]
    public async Task An_unknown_code_is_a_404_and_a_system_account_is_invisible()
    {
        Skip.IfNot(host.Postgres.IsAvailable, "TEST_DATABASE_CONNECTION is not set");

        var (session, _) = await CustomerAsync();
        using var client = host.Authorized(session.Token);

        Assert.Equal(
            HttpStatusCode.NotFound,
            (await client.GetAsync("/api/v1/accounts/lookup?code=ACC-EGP-NOPE")).StatusCode);

        // The settlement account exists and is a wallet row; it is not a wallet a customer may
        // send to, so it must not be findable.
        Assert.Equal(
            HttpStatusCode.NotFound,
            (await client.GetAsync("/api/v1/accounts/lookup?code=SYS-SETTLEMENT-EGP")).StatusCode);
    }

    [SkippableFact]
    public async Task The_lookup_requires_a_token()
    {
        Skip.IfNot(host.Postgres.IsAvailable, "TEST_DATABASE_CONNECTION is not set");

        using var anonymous = host.Factory.CreateClient();
        var response = await anonymous.GetAsync("/api/v1/accounts/lookup?code=ACC-EGP-1");

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [SkippableFact]
    public async Task A_preview_shows_the_amount_the_fee_and_the_total_without_moving_anything()
    {
        Skip.IfNot(host.Postgres.IsAvailable, "TEST_DATABASE_CONNECTION is not set");

        var (sender, senderWallet) = await CustomerAsync();
        await host.DepositAsync(sender, senderWallet.Id, 100_000);

        var (receiver, receiverWallet) = await CustomerAsync();

        using var client = host.Authorized(sender.Token);
        var response = await client.PostAsJsonAsync("/api/v1/transfers/preview", new
        {
            fromAccountId = senderWallet.Id,
            toAccountId = receiverWallet.Id,
            amountMinor = 10_000,
            currency = "EGP",
        });

        response.EnsureSuccessStatusCode();
        var preview = await response.Content.ReadFromJsonAsync<TransferPreviewResponse>(ApiHost.Json);

        Assert.NotNull(preview);
        Assert.Equal(10_000, preview!.AmountMinor);
        Assert.Equal(Fee, preview.FeeMinor);
        Assert.Equal(10_000 + Fee, preview.TotalMinor);
        Assert.Equal("EGP", preview.Currency);
        Assert.Equal(100_000, preview.FromBalanceMinor);
        Assert.True(preview.SufficientFunds);
        Assert.Equal(senderWallet.Code, preview.FromCode);
        Assert.Equal(receiverWallet.Code, preview.ToCode);
        Assert.Equal("Test User", preview.ToOwnerName);

        // Nothing moved: the preview is a read.
        Assert.Equal(100_000, (await host.GetAccountAsync(sender, senderWallet.Id)).BalanceMinor);
        Assert.Equal(0, (await host.GetAccountAsync(receiver, receiverWallet.Id)).BalanceMinor);
    }

    [SkippableFact]
    public async Task A_preview_says_so_when_the_balance_cannot_cover_the_total()
    {
        Skip.IfNot(host.Postgres.IsAvailable, "TEST_DATABASE_CONNECTION is not set");

        var (sender, senderWallet) = await CustomerAsync();
        await host.DepositAsync(sender, senderWallet.Id, 1_000);

        var (_, receiverWallet) = await CustomerAsync();

        using var client = host.Authorized(sender.Token);
        var response = await client.PostAsJsonAsync("/api/v1/transfers/preview", new
        {
            fromAccountId = senderWallet.Id,
            toAccountId = receiverWallet.Id,
            amountMinor = 900,
            currency = "EGP",
        });

        // 900 + 250 is more than the 1,000 held: the preview answers rather than refusing, because
        // "you are 150 short" is the useful thing to show.
        response.EnsureSuccessStatusCode();
        var preview = await response.Content.ReadFromJsonAsync<TransferPreviewResponse>(ApiHost.Json);

        Assert.False(preview!.SufficientFunds);
        Assert.Equal(1_150, preview.TotalMinor);
        Assert.Equal(1_000, preview.FromBalanceMinor);
    }

    [SkippableFact]
    public async Task A_preview_refuses_what_the_transfer_would_refuse()
    {
        Skip.IfNot(host.Postgres.IsAvailable, "TEST_DATABASE_CONNECTION is not set");

        var (sender, senderWallet) = await CustomerAsync();
        var (receiver, receiverWallet) = await CustomerAsync();
        var usdWallet = await host.OpenWalletAsync(receiver, "USD");
        var stranger = await CustomerAsync();

        using var client = host.Authorized(sender.Token);

        var mixed = await client.PostAsJsonAsync("/api/v1/transfers/preview", new
        {
            fromAccountId = senderWallet.Id,
            toAccountId = usdWallet.Id,
            amountMinor = 1_000,
            currency = "EGP",
        });
        Assert.Equal(HttpStatusCode.Conflict, mixed.StatusCode);
        Assert.Equal("currency-mismatch", await ApiHost.ProblemCodeAsync(mixed));

        var notMine = await client.PostAsJsonAsync("/api/v1/transfers/preview", new
        {
            fromAccountId = stranger.Wallet.Id,
            toAccountId = receiverWallet.Id,
            amountMinor = 1_000,
            currency = "EGP",
        });
        Assert.Equal(HttpStatusCode.NotFound, notMine.StatusCode);

        var admin = await host.PromoteToAdminAsync(await host.RegisterAsync());
        using (var adminClient = host.Authorized(admin.Token))
        {
            (await adminClient.PostAsync($"/api/v1/admin/accounts/{senderWallet.Id}/freeze", null))
                .EnsureSuccessStatusCode();
        }

        var frozen = await client.PostAsJsonAsync("/api/v1/transfers/preview", new
        {
            fromAccountId = senderWallet.Id,
            toAccountId = receiverWallet.Id,
            amountMinor = 1_000,
            currency = "EGP",
        });
        Assert.Equal(HttpStatusCode.Conflict, frozen.StatusCode);
        Assert.Equal("account-not-active", await ApiHost.ProblemCodeAsync(frozen));
    }
}
