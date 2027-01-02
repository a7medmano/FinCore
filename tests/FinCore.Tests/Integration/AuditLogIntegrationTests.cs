using System.Net;
using FinCore.Api.Contracts;
using FinCore.Domain;
using Xunit;

namespace FinCore.Tests.Integration;

/// <summary>
/// The audit trail as an operator uses it: act, then read back who did it. The point of the tests
/// is that the record cannot be skipped - it is written by the same save as the action.
/// </summary>
[Collection(PostgresCollection.Name)]
[Trait("Category", "Integration")]
public sealed class AuditLogIntegrationTests(ApiHost host) : IClassFixture<ApiHost>
{
    [SkippableFact]
    public async Task Freezing_a_wallet_records_the_operator_the_target_and_the_time()
    {
        Skip.IfNot(host.Postgres.IsAvailable, "TEST_DATABASE_CONNECTION is not set");

        var owner = await host.RegisterAsync();
        var wallet = await host.OpenWalletAsync(owner, "EGP");
        var admin = await host.PromoteToAdminAsync(await host.RegisterAsync());

        using (var adminClient = host.Authorized(admin.Token))
        {
            (await adminClient.PostAsync($"/api/v1/admin/accounts/{wallet.Id}/freeze", null)).EnsureSuccessStatusCode();
        }

        using var client = host.Authorized(admin.Token);
        var page = await client.GetFromJsonAsync<PageResponse<AuditEntryResponse>>(
            $"/api/v1/admin/audit-log?action={AuditActions.AccountFrozen}&targetId={wallet.Code}", ApiHost.Json);

        Assert.NotNull(page);
        var entry = Assert.Single(page!.Items);
        Assert.Equal(AuditActions.AccountFrozen, entry.Action);
        Assert.Equal("account", entry.TargetType);
        Assert.Equal(wallet.Code, entry.TargetId);
        Assert.Equal(admin.UserId, entry.ActorUserId);
        Assert.Equal(admin.Email, entry.ActorEmail);
        Assert.Contains(wallet.Code, entry.Summary, StringComparison.Ordinal);
    }

    [SkippableFact]
    public async Task Reversing_a_transfer_records_it_against_the_reference()
    {
        Skip.IfNot(host.Postgres.IsAvailable, "TEST_DATABASE_CONNECTION is not set");

        var sender = await host.RegisterAsync();
        var receiver = await host.RegisterAsync();
        var senderWallet = await host.OpenWalletAsync(sender, "EGP");
        var receiverWallet = await host.OpenWalletAsync(receiver, "EGP");
        await host.DepositAsync(sender, senderWallet.Id, 100_000);

        var created = await host.TransferRawAsync(
            sender, senderWallet.Id, receiverWallet.Id, 5_000, "EGP", Guid.NewGuid().ToString("N"));
        created.EnsureSuccessStatusCode();
        var transfer = await created.Content.ReadFromJsonAsync<TransferResponse>(ApiHost.Json);

        (await host.ReverseRawAsync(sender, transfer!.Reference, Guid.NewGuid().ToString("N"))).EnsureSuccessStatusCode();

        var admin = await host.PromoteToAdminAsync(await host.RegisterAsync());
        using var client = host.Authorized(admin.Token);
        var page = await client.GetFromJsonAsync<PageResponse<AuditEntryResponse>>(
            $"/api/v1/admin/audit-log?action={AuditActions.TransferReversed}&targetId={transfer.Reference}", ApiHost.Json);

        var entry = Assert.Single(page!.Items);
        Assert.Equal(sender.UserId, entry.ActorUserId);
        Assert.Equal("journal-entry", entry.TargetType);
    }

    [SkippableFact]
    public async Task Registering_a_webhook_is_recorded()
    {
        Skip.IfNot(host.Postgres.IsAvailable, "TEST_DATABASE_CONNECTION is not set");

        var owner = await host.RegisterAsync();
        using (var ownerClient = host.Authorized(owner.Token))
        {
            (await ownerClient.PostAsJsonAsync("/api/v1/webhooks", new
            {
                url = "https://receiver.example.com/audit",
                eventTypes = new[] { WebhookEventTypes.Wildcard },
            })).EnsureSuccessStatusCode();
        }

        var admin = await host.PromoteToAdminAsync(await host.RegisterAsync());
        using var client = host.Authorized(admin.Token);
        var page = await client.GetFromJsonAsync<PageResponse<AuditEntryResponse>>(
            $"/api/v1/admin/audit-log?action={AuditActions.WebhookCreated}&targetId=https://receiver.example.com/audit",
            ApiHost.Json);

        var entry = Assert.Single(page!.Items);
        Assert.Equal(owner.UserId, entry.ActorUserId);
        Assert.Equal("webhook", entry.TargetType);
    }

    [SkippableFact]
    public async Task A_customer_cannot_read_the_audit_log()
    {
        Skip.IfNot(host.Postgres.IsAvailable, "TEST_DATABASE_CONNECTION is not set");

        var customer = await host.RegisterAsync();

        using var client = host.Authorized(customer.Token);
        var response = await client.GetAsync("/api/v1/admin/audit-log");

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [SkippableFact]
    public async Task An_unknown_action_filter_returns_an_empty_page_rather_than_everything()
    {
        Skip.IfNot(host.Postgres.IsAvailable, "TEST_DATABASE_CONNECTION is not set");

        var admin = await host.PromoteToAdminAsync(await host.RegisterAsync());

        using var client = host.Authorized(admin.Token);
        var page = await client.GetFromJsonAsync<PageResponse<AuditEntryResponse>>(
            "/api/v1/admin/audit-log?action=not-a-real-action", ApiHost.Json);

        Assert.Empty(page!.Items);
        Assert.Equal(0, page.TotalItems);
    }
}
