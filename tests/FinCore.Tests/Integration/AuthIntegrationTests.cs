using System.Net;
using System.Net.Http.Json;
using FinCore.Api.Contracts;
using Xunit;

namespace FinCore.Tests.Integration;

[Collection(PostgresCollection.Name)]
[Trait("Category", "Integration")]
public sealed class AuthIntegrationTests(ApiHost host) : IClassFixture<ApiHost>
{
    [SkippableFact]
    public async Task Register_returns_tokens_and_the_token_identifies_the_user()
    {
        Skip.IfNot(host.Postgres.IsAvailable, "TEST_DATABASE_CONNECTION is not set");

        var session = await host.RegisterAsync();
        using var client = host.Authorized(session.Token);

        var me = await client.GetFromJsonAsync<UserResponse>("/api/v1/auth/me", ApiHost.Json);

        Assert.NotNull(me);
        Assert.Equal(session.Email, me!.Email);
        Assert.Equal("Customer", me.Role);
    }

    [SkippableFact]
    public async Task Register_refuses_a_second_account_on_the_same_email()
    {
        Skip.IfNot(host.Postgres.IsAvailable, "TEST_DATABASE_CONNECTION is not set");

        var session = await host.RegisterAsync();

        var response = await host.Client.PostAsJsonAsync("/api/v1/auth/register", new
        {
            email = session.Email.ToUpperInvariant(),
            password = "Str0ng-Passw0rd!",
            fullName = "Someone Else",
        });

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal("duplicate-email", await ApiHost.ProblemCodeAsync(response));
    }

    [SkippableFact]
    public async Task Login_answers_the_same_way_for_a_wrong_password_and_an_unknown_address()
    {
        Skip.IfNot(host.Postgres.IsAvailable, "TEST_DATABASE_CONNECTION is not set");

        var session = await host.RegisterAsync();

        var wrongPassword = await host.Client.PostAsJsonAsync("/api/v1/auth/login", new
        {
            email = session.Email,
            password = "not-the-password",
        });

        var unknownUser = await host.Client.PostAsJsonAsync("/api/v1/auth/login", new
        {
            email = $"nobody-{Guid.NewGuid():N}@fincore.test",
            password = "not-the-password",
        });

        Assert.Equal(HttpStatusCode.Unauthorized, wrongPassword.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, unknownUser.StatusCode);
        Assert.Equal(
            await ApiHost.ProblemCodeAsync(wrongPassword),
            await ApiHost.ProblemCodeAsync(unknownUser));
    }

    [SkippableFact]
    public async Task Refresh_rotates_the_token_and_a_replay_kills_the_whole_family()
    {
        Skip.IfNot(host.Postgres.IsAvailable, "TEST_DATABASE_CONNECTION is not set");

        var session = await host.RegisterAsync();
        var first = session.Auth.RefreshToken;

        var rotated = await host.Client.PostAsJsonAsync("/api/v1/auth/refresh", new { refreshToken = first });
        rotated.EnsureSuccessStatusCode();
        var second = (await rotated.Content.ReadFromJsonAsync<AuthResponse>(ApiHost.Json))!;

        Assert.NotEqual(first, second.RefreshToken);

        // The old token coming back is treated as theft: it fails, and so does the token that
        // replaced it, which forces a fresh sign-in for everyone holding that chain.
        var replay = await host.Client.PostAsJsonAsync("/api/v1/auth/refresh", new { refreshToken = first });
        Assert.Equal(HttpStatusCode.Unauthorized, replay.StatusCode);

        var afterReplay = await host.Client.PostAsJsonAsync("/api/v1/auth/refresh", new { refreshToken = second.RefreshToken });
        Assert.Equal(HttpStatusCode.Unauthorized, afterReplay.StatusCode);
    }

    [SkippableFact]
    public async Task Logout_revokes_the_refresh_token()
    {
        Skip.IfNot(host.Postgres.IsAvailable, "TEST_DATABASE_CONNECTION is not set");

        var session = await host.RegisterAsync();

        var logout = await host.Client.PostAsJsonAsync("/api/v1/auth/logout", new { refreshToken = session.Auth.RefreshToken });
        Assert.Equal(HttpStatusCode.NoContent, logout.StatusCode);

        var refresh = await host.Client.PostAsJsonAsync("/api/v1/auth/refresh", new { refreshToken = session.Auth.RefreshToken });
        Assert.Equal(HttpStatusCode.Unauthorized, refresh.StatusCode);
    }

    [SkippableFact]
    public async Task A_request_without_a_token_is_refused_with_a_problem_document()
    {
        Skip.IfNot(host.Postgres.IsAvailable, "TEST_DATABASE_CONNECTION is not set");

        var response = await host.Client.GetAsync("/api/v1/accounts");

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal("unauthorized", await ApiHost.ProblemCodeAsync(response));
    }
}
