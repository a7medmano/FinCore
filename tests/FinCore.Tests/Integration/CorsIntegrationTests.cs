using System.Net;
using Xunit;

namespace FinCore.Tests.Integration;

/// <summary>
/// CORS is the one setting where a mistake is silent in a test and loud in a browser: a missing
/// origin shows up as "blocked by CORS policy" in someone else's console. These tests ask the
/// question the browser asks - a preflight from a named origin - and check the answer.
/// </summary>
[Collection(PostgresCollection.Name)]
[Trait("Category", "Integration")]
public sealed class CorsIntegrationTests(ApiHost host) : IClassFixture<ApiHost>
{
    private const string DeployedClient = "https://fincore-web-alpha.vercel.app";
    private const string DevServer = "http://localhost:4200";
    private const string AllowOrigin = "Access-Control-Allow-Origin";

    private static HttpRequestMessage Preflight(string origin)
    {
        var request = new HttpRequestMessage(HttpMethod.Options, "/api/v1/transfers");
        request.Headers.Add("Origin", origin);
        request.Headers.Add("Access-Control-Request-Method", "POST");
        request.Headers.Add("Access-Control-Request-Headers", "content-type,authorization");
        return request;
    }

    private async Task<HttpResponseMessage> AskAsync(string origin)
    {
        using var client = host.Factory.CreateClient();
        return await client.SendAsync(Preflight(origin));
    }

    [SkippableFact]
    public async Task The_deployed_client_origin_is_allowed()
    {
        Skip.IfNot(host.Postgres.IsAvailable, "TEST_DATABASE_CONNECTION is not set");

        var response = await AskAsync(DeployedClient);

        Assert.True(
            response.Headers.TryGetValues(AllowOrigin, out var values),
            $"no {AllowOrigin} for {DeployedClient}; the deployed client would be blocked");
        Assert.Equal(DeployedClient, values!.Single());
    }

    [SkippableFact]
    public async Task The_angular_dev_server_is_still_allowed()
    {
        Skip.IfNot(host.Postgres.IsAvailable, "TEST_DATABASE_CONNECTION is not set");

        var response = await AskAsync(DevServer);

        Assert.True(response.Headers.TryGetValues(AllowOrigin, out var values));
        Assert.Equal(DevServer, values!.Single());
    }

    [SkippableTheory]
    [InlineData("https://not-our-client.example")]
    [InlineData("https://fincore-web-alpha.vercel.app.evil.example")]
    public async Task An_unknown_origin_gets_no_allow_origin_header(string origin)
    {
        Skip.IfNot(host.Postgres.IsAvailable, "TEST_DATABASE_CONNECTION is not set");

        var response = await AskAsync(origin);

        Assert.False(
            response.Headers.TryGetValues(AllowOrigin, out _),
            $"{origin} was allowed; the policy must name origins, never a wildcard");
        Assert.NotEqual(HttpStatusCode.InternalServerError, response.StatusCode);
    }
}
