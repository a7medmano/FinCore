using System.Net.Http.Headers;
using System.Text.Json;
using FinCore.Api.Application;
using FinCore.Api.Contracts;
using FinCore.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace FinCore.Tests.Integration;

public sealed record Session(string Email, string Password, AuthResponse Auth)
{
    public string Token => Auth.AccessToken;

    public Guid UserId => Auth.User.Id;
}

/// <summary>
/// One API host per test class, wired to the run's throwaway database. Every helper here goes
/// through HTTP: the tests exercise the pipeline a client would hit, not the services directly.
/// </summary>
public sealed class ApiHost : IAsyncLifetime
{
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public ApiHost(PostgresFixture postgres)
        : this(postgres, transferFeeMinor: 250)
    {
    }

    private ApiHost(PostgresFixture postgres, long transferFeeMinor)
    {
        Postgres = postgres;
        TransferFeeMinor = transferFeeMinor;
    }

    /// <summary>A host on the same database with the transfer fee chosen by the caller.</summary>
    public static ApiHost WithTransferFee(PostgresFixture postgres, long transferFeeMinor) =>
        new(postgres, transferFeeMinor);

    public PostgresFixture Postgres { get; }

    /// <summary>Stands in for every receiver a test registers.</summary>
    public WebhookStub Webhooks { get; } = new();

    private long TransferFeeMinor { get; }

    public ApiFactory Factory { get; private set; } = null!;

    public HttpClient Client { get; private set; } = null!;

    public Task InitializeAsync()
    {
        if (!Postgres.IsAvailable)
        {
            return Task.CompletedTask;
        }

        Factory = new ApiFactory(Postgres.ConnectionString!, TransferFeeMinor, Webhooks);
        Client = Factory.CreateClient();
        return Task.CompletedTask;
    }

    public async Task DisposeAsync()
    {
        Client?.Dispose();
        if (Factory is not null)
        {
            await Factory.DisposeAsync();
        }
    }

    public HttpClient Authorized(string token)
    {
        var client = Factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return client;
    }

    public async Task<Session> RegisterAsync(string? email = null, string password = "Str0ng-Passw0rd!")
    {
        string address = email ?? $"user-{Guid.NewGuid():N}@fincore.test";
        var response = await Client.PostAsJsonAsync("/api/v1/auth/register", new
        {
            email = address,
            password,
            fullName = "Test User",
        });

        response.EnsureSuccessStatusCode();
        var auth = await response.Content.ReadFromJsonAsync<AuthResponse>(Json);
        return new Session(address, password, auth!);
    }

    public async Task<Session> LoginAsync(string email, string password)
    {
        var response = await Client.PostAsJsonAsync("/api/v1/auth/login", new { email, password });
        response.EnsureSuccessStatusCode();
        var auth = await response.Content.ReadFromJsonAsync<AuthResponse>(Json);
        return new Session(email, password, auth!);
    }

    public async Task<AccountResponse> OpenWalletAsync(Session session, string currency)
    {
        using var client = Authorized(session.Token);
        var response = await client.PostAsJsonAsync("/api/v1/accounts", new { currency });
        if (!response.IsSuccessStatusCode)
        {
            throw new InvalidOperationException(
                $"Opening a {currency} wallet failed: {(int)response.StatusCode} {await response.Content.ReadAsStringAsync()}");
        }

        return (await response.Content.ReadFromJsonAsync<AccountResponse>(Json))!;
    }

    public async Task<HttpResponseMessage> DepositRawAsync(
        Session session,
        Guid accountId,
        long amountMinor,
        string idempotencyKey)
    {
        using var client = Authorized(session.Token);
        using var request = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/accounts/{accountId}/deposits")
        {
            Content = JsonContent.Create(new { amountMinor }),
        };
        request.Headers.Add("Idempotency-Key", idempotencyKey);
        request.Headers.Add("X-Sandbox-Secret", ApiFactory.SandboxSecret);
        return await client.SendAsync(request);
    }

    public async Task<AccountResponse> DepositAsync(Session session, Guid accountId, long amountMinor, string? idempotencyKey = null)
    {
        var response = await DepositRawAsync(session, accountId, amountMinor, idempotencyKey ?? Guid.NewGuid().ToString("N"));
        if (!response.IsSuccessStatusCode)
        {
            throw new InvalidOperationException(
                $"Depositing {amountMinor} failed: {(int)response.StatusCode} {await response.Content.ReadAsStringAsync()}");
        }

        return await GetAccountAsync(session, accountId);
    }

    public async Task<AccountResponse> GetAccountAsync(Session session, Guid accountId)
    {
        using var client = Authorized(session.Token);
        var response = await client.GetAsync($"/api/v1/accounts/{accountId}");
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<AccountResponse>(Json))!;
    }

    public async Task<HttpResponseMessage> TransferRawAsync(
        Session session,
        Guid fromAccountId,
        Guid toAccountId,
        long amountMinor,
        string currency,
        string? idempotencyKey)
    {
        using var client = Authorized(session.Token);
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/transfers")
        {
            Content = JsonContent.Create(new
            {
                fromAccountId,
                toAccountId,
                amountMinor,
                currency,
                description = "test transfer",
            }),
        };

        if (idempotencyKey is not null)
        {
            request.Headers.Add("Idempotency-Key", idempotencyKey);
        }

        return await client.SendAsync(request);
    }

    public async Task<HttpResponseMessage> ReverseRawAsync(
        Session session,
        string reference,
        string? idempotencyKey,
        string? reason = "customer asked for a refund")
    {
        using var client = Authorized(session.Token);
        using var request = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/transfers/{reference}/reverse")
        {
            Content = JsonContent.Create(new { reason }),
        };

        if (idempotencyKey is not null)
        {
            request.Headers.Add("Idempotency-Key", idempotencyKey);
        }

        return await client.SendAsync(request);
    }

    public async Task<TransactionListResponse> ListTransactionsAsync(Session session, string? query = null)
    {
        using var client = Authorized(session.Token);
        var response = await client.GetAsync("/api/v1/transactions" + (query ?? string.Empty));
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<TransactionListResponse>(Json))!;
    }

    public async Task<PostingResponse> GetPostingAsync(Session session, string reference)
    {
        using var client = Authorized(session.Token);
        var response = await client.GetAsync($"/api/v1/transfers/{reference}");
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<PostingResponse>(Json))!;
    }

    /// <summary>
    /// Drains the queue by calling the same round the background loop calls, until nothing is due.
    /// One round is not enough: the dispatcher claims a batch, and the other tests in this
    /// collection have left their own events in the same database.
    /// </summary>
    public async Task<int> DispatchWebhooksAsync()
    {
        var dispatcher = Factory.Services.GetRequiredService<WebhookDispatcher>();
        int total = 0;

        for (int round = 0; round < 50; round++)
        {
            int handled = await dispatcher.DispatchDueAsync(CancellationToken.None);
            total += handled;

            if (handled == 0)
            {
                break;
            }
        }

        return total;
    }

    /// <summary>
    /// Pulls every pending event into the present, so a retry test does not wait out the backoff.
    /// </summary>
    public async Task MakeWebhookEventsDueAsync()
    {
        await using var scope = Factory.Services.CreateAsyncScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        await dbContext.Database.ExecuteSqlRawAsync(
            "UPDATE \"WebhookEvents\" SET \"NextAttemptAt\" = now() - interval '1 second' WHERE \"Status\" = 'Pending'");
    }

    /// <summary>Grants the Admin role, then signs in again so the new token carries the claim.</summary>
    public async Task<Session> PromoteToAdminAsync(Session session)
    {
        await using var scope = Factory.Services.CreateAsyncScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<FinCore.Infrastructure.Persistence.AppDbContext>();
        await dbContext.Database.ExecuteSqlRawAsync(
            "UPDATE \"Users\" SET \"Role\" = 'Admin' WHERE \"Email\" = {0}",
            session.Email);

        return await LoginAsync(session.Email, session.Password);
    }

    public static async Task<string?> ProblemCodeAsync(HttpResponseMessage response)
    {
        if (response.Content.Headers.ContentType?.MediaType is not "application/problem+json" and not "application/json")
        {
            return null;
        }

        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return document.RootElement.TryGetProperty("code", out var code) ? code.GetString() : null;
    }
}
