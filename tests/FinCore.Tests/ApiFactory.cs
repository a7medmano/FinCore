using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;

namespace FinCore.Tests;

/// <summary>
/// Boots the real HTTP pipeline in memory against a real PostgreSQL database. There is no
/// in-memory provider anywhere in this project on purpose: the thing under test is the ledger's
/// behaviour under real transactions, and an in-memory provider cannot show that.
/// </summary>
public sealed class ApiFactory(string connectionString) : WebApplicationFactory<Program>
{
    public const string SandboxSecret = "test-sandbox-secret";

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Testing");

        builder.ConfigureAppConfiguration((_, configuration) => configuration.AddInMemoryCollection(
            new Dictionary<string, string?>
            {
                ["ConnectionStrings:Default"] = connectionString,
                ["Database:MigrateOnStartup"] = "false",
                ["Jwt:Issuer"] = "FinCore",
                ["Jwt:Audience"] = "FinCoreClient",
                ["Jwt:SigningKey"] = "test-signing-key-that-is-definitely-long-enough-0123456789",
                ["Jwt:AccessTokenMinutes"] = "15",
                ["Sandbox:Secret"] = SandboxSecret,
                ["Ledger:TransferFeeMinor"] = "250",
                ["Seed:Enabled"] = "false",
                ["RateLimit:AuthPermitPerMinute"] = "1000",
                ["RateLimit:WritePermitPerMinute"] = "10000",
                ["RateLimit:ReadPermitPerMinute"] = "10000",
            }));
    }
}
