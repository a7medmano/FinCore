using System.Net;
using System.Net.Http.Json;
using FinCore.Api.Contracts;
using Xunit;

namespace FinCore.Tests.Integration;

[Collection(PostgresCollection.Name)]
[Trait("Category", "Integration")]
public sealed class WalletIntegrationTests(ApiHost host) : IClassFixture<ApiHost>
{
    [SkippableFact]
    public async Task Opening_a_wallet_twice_returns_the_same_wallet()
    {
        Skip.IfNot(host.Postgres.IsAvailable, "TEST_DATABASE_CONNECTION is not set");

        var session = await host.RegisterAsync();

        var first = await host.OpenWalletAsync(session, "EGP");
        var second = await host.OpenWalletAsync(session, "egp");

        Assert.Equal(first.Id, second.Id);
        Assert.Equal("EGP", first.Currency);
        Assert.Equal(0, first.BalanceMinor);
        Assert.Equal("0.00", first.Balance);
        Assert.StartsWith("ACC-EGP-", first.Code);
        Assert.Equal("Active", first.Status);
    }

    [SkippableFact]
    public async Task A_customer_sees_only_their_own_wallets()
    {
        Skip.IfNot(host.Postgres.IsAvailable, "TEST_DATABASE_CONNECTION is not set");

        var owner = await host.RegisterAsync();
        var other = await host.RegisterAsync();
        var wallet = await host.OpenWalletAsync(owner, "EGP");

        using var ownerClient = host.Authorized(owner.Token);
        var mine = await ownerClient.GetFromJsonAsync<List<AccountResponse>>("/api/v1/accounts", ApiHost.Json);
        Assert.Single(mine!);

        using var otherClient = host.Authorized(other.Token);
        var theirs = await otherClient.GetAsync($"/api/v1/accounts/{wallet.Id}");
        Assert.Equal(HttpStatusCode.NotFound, theirs.StatusCode);
        Assert.Equal("not-found", await ApiHost.ProblemCodeAsync(theirs));
    }

    [SkippableFact]
    public async Task A_deposit_moves_the_balance_and_shows_up_in_the_statement()
    {
        Skip.IfNot(host.Postgres.IsAvailable, "TEST_DATABASE_CONNECTION is not set");

        var session = await host.RegisterAsync();
        var wallet = await host.OpenWalletAsync(session, "EGP");

        await host.DepositAsync(session, wallet.Id, 250_000);

        var refreshed = await host.GetAccountAsync(session, wallet.Id);
        Assert.Equal(250_000, refreshed.BalanceMinor);
        Assert.Equal("2500.00", refreshed.Balance);

        using var client = host.Authorized(session.Token);
        var statement = await client.GetFromJsonAsync<StatementResponse>(
            $"/api/v1/accounts/{wallet.Id}/statement", ApiHost.Json);

        Assert.NotNull(statement);
        var line = Assert.Single(statement!.Items);
        Assert.Equal("Credit", line.Direction);
        Assert.Equal(250_000, line.AmountMinor);
        Assert.Equal(250_000, line.BalanceAfterMinor);
        Assert.StartsWith("DEP-", line.Reference);
    }

    [SkippableFact]
    public async Task The_statement_pages_newest_first_with_a_cursor()
    {
        Skip.IfNot(host.Postgres.IsAvailable, "TEST_DATABASE_CONNECTION is not set");

        var session = await host.RegisterAsync();
        var wallet = await host.OpenWalletAsync(session, "EGP");
        await host.DepositAsync(session, wallet.Id, 100);
        await host.DepositAsync(session, wallet.Id, 200);
        await host.DepositAsync(session, wallet.Id, 300);

        using var client = host.Authorized(session.Token);
        var firstPage = await client.GetFromJsonAsync<StatementResponse>(
            $"/api/v1/accounts/{wallet.Id}/statement?limit=2", ApiHost.Json);

        Assert.Equal(2, firstPage!.Items.Count);
        Assert.Equal(300, firstPage.Items[0].AmountMinor);
        Assert.Equal(200, firstPage.Items[1].AmountMinor);
        Assert.NotNull(firstPage.NextCursor);

        var secondPage = await client.GetFromJsonAsync<StatementResponse>(
            $"/api/v1/accounts/{wallet.Id}/statement?limit=2&before={firstPage.NextCursor}", ApiHost.Json);

        Assert.Single(secondPage!.Items);
        Assert.Equal(100, secondPage.Items[0].AmountMinor);
        Assert.Null(secondPage.NextCursor);
    }

    [SkippableFact]
    public async Task Funding_without_the_sandbox_secret_is_refused()
    {
        Skip.IfNot(host.Postgres.IsAvailable, "TEST_DATABASE_CONNECTION is not set");

        var session = await host.RegisterAsync();
        var wallet = await host.OpenWalletAsync(session, "EGP");

        using var client = host.Authorized(session.Token);
        var response = await client.PostAsJsonAsync(
            $"/api/v1/accounts/{wallet.Id}/deposits",
            new { amountMinor = 1_000 });

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal("invalid-sandbox-secret", await ApiHost.ProblemCodeAsync(response));
    }
}
