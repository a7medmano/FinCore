using System.Net;
using System.Net.Http.Json;
using FinCore.Api.Contracts;
using Xunit;

namespace FinCore.Tests.Integration;

/// <summary>
/// The tests this project exists for. Everything else checks a rule; these check that the rule
/// survives thirty requests arriving at the same instant.
///
/// The fee is zero on this host so the arithmetic is unambiguous: 1,000 in the wallet, 30
/// transfers of 100, exactly 10 can succeed.
/// </summary>
[Collection(PostgresCollection.Name)]
[Trait("Category", "Integration")]
public sealed class ConcurrencyIntegrationTests : IAsyncLifetime
{
    private const int Attempts = 30;
    private const long TransferMinor = 100;
    private const long OpeningMinor = 1_000;

    private readonly PostgresFixture _postgres;
    private ApiHost? _host;

    public ConcurrencyIntegrationTests(PostgresFixture postgres) => _postgres = postgres;

    public Task InitializeAsync()
    {
        if (!_postgres.IsAvailable)
        {
            return Task.CompletedTask;
        }

        _host = ApiHost.WithTransferFee(_postgres, transferFeeMinor: 0);
        return _host.InitializeAsync();
    }

    public async Task DisposeAsync()
    {
        if (_host is not null)
        {
            await _host.DisposeAsync();
        }
    }

    [SkippableFact]
    public async Task Thirty_simultaneous_transfers_never_overspend_the_wallet()
    {
        Skip.IfNot(_postgres.IsAvailable, "TEST_DATABASE_CONNECTION is not set");

        var host = _host!;
        var sender = await host.RegisterAsync();
        var receiver = await host.RegisterAsync();
        var senderWallet = await host.OpenWalletAsync(sender, "EGP");
        var receiverWallet = await host.OpenWalletAsync(receiver, "EGP");
        await host.DepositAsync(sender, senderWallet.Id, OpeningMinor);

        var responses = await Task.WhenAll(Enumerable.Range(0, Attempts).Select(_ =>
            host.TransferRawAsync(sender, senderWallet.Id, receiverWallet.Id, TransferMinor, "EGP", Guid.NewGuid().ToString("N"))));

        var accepted = responses.Count(response => response.StatusCode == HttpStatusCode.Created);
        var refused = responses.Count(response => response.StatusCode == HttpStatusCode.Conflict);

        Assert.Equal(OpeningMinor / TransferMinor, accepted);
        Assert.Equal(Attempts - accepted, refused);

        var senderAfter = await host.GetAccountAsync(sender, senderWallet.Id);
        var receiverAfter = await host.GetAccountAsync(receiver, receiverWallet.Id);

        Assert.Equal(0, senderAfter.BalanceMinor);
        Assert.Equal(OpeningMinor, receiverAfter.BalanceMinor);

        // No money was created or destroyed: the two wallets still add up to what was deposited.
        Assert.Equal(OpeningMinor, senderAfter.BalanceMinor + receiverAfter.BalanceMinor);
    }

    [SkippableFact]
    public async Task Thirty_simultaneous_deposits_all_land_and_none_is_lost()
    {
        Skip.IfNot(_postgres.IsAvailable, "TEST_DATABASE_CONNECTION is not set");

        var host = _host!;
        var session = await host.RegisterAsync();
        var wallet = await host.OpenWalletAsync(session, "EGP");

        var responses = await Task.WhenAll(Enumerable.Range(0, Attempts).Select(_ =>
            host.DepositRawAsync(session, wallet.Id, 100, Guid.NewGuid().ToString("N"))));

        Assert.All(responses, response => Assert.Equal(HttpStatusCode.Created, response.StatusCode));

        var after = await host.GetAccountAsync(session, wallet.Id);
        Assert.Equal(Attempts * 100, after.BalanceMinor);
    }

    [SkippableFact]
    public async Task The_ledger_still_balances_after_the_race()
    {
        Skip.IfNot(_postgres.IsAvailable, "TEST_DATABASE_CONNECTION is not set");

        var host = _host!;
        var admin = await host.PromoteToAdminAsync(await host.RegisterAsync());

        var sender = await host.RegisterAsync();
        var receiver = await host.RegisterAsync();
        var senderWallet = await host.OpenWalletAsync(sender, "EGP");
        var receiverWallet = await host.OpenWalletAsync(receiver, "EGP");
        await host.DepositAsync(sender, senderWallet.Id, 500);

        await Task.WhenAll(Enumerable.Range(0, 10).Select(_ =>
            host.TransferRawAsync(sender, senderWallet.Id, receiverWallet.Id, 100, "EGP", Guid.NewGuid().ToString("N"))));

        using var adminClient = host.Authorized(admin.Token);
        var integrity = await adminClient.GetFromJsonAsync<IntegrityResponse>("/api/v1/admin/ledger/integrity", ApiHost.Json);

        Assert.NotNull(integrity);
        Assert.True(integrity!.IsConsistent, $"drift: {string.Join(", ", integrity.DriftedAccounts.Select(row => row.Code))}");
        Assert.Empty(integrity.DriftedAccounts);
        Assert.Empty(integrity.UnbalancedEntries);
        Assert.Equal(0, integrity.SumOfAllBalancesMinor);
        Assert.True(integrity.JournalEntriesChecked > 0);
    }
}
