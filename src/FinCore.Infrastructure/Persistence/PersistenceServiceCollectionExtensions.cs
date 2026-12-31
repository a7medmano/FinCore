using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace FinCore.Infrastructure.Persistence;

public static class PersistenceServiceCollectionExtensions
{
    /// <summary>The assembly that owns the schema history. Kept out of the API project on purpose.</summary>
    public const string MigrationsAssembly = "FinCore.Migrations.PostgreSql";

    public static IServiceCollection AddPersistence(this IServiceCollection services, IConfiguration configuration)
    {
        // TimeProvider is the clock the context stamps CreatedAt/UpdatedAt with; tests can
        // replace it with a fake, which is why it is not DateTimeOffset.UtcNow in the entities.
        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton<Security.IPasswordHasher, Security.AspNetPasswordHasher>();
        services.AddScoped<DatabaseSeeder>();

        // Configuration is read when the context is built, not when it is registered, so a test
        // host or a late configuration source is still respected.
        //
        // Retry-on-failure is deliberately NOT enabled: the ledger's correctness depends on
        // explicit transactions, and the retrying execution strategy refuses them. A transient
        // connection failure surfaces as a 503 the client can retry with the same idempotency key.
        services.AddDbContext<AppDbContext>((serviceProvider, options) =>
        {
            var configuration = serviceProvider.GetRequiredService<IConfiguration>();
            string connectionString = configuration.GetConnectionString("Default") ?? string.Empty;

            options.UseNpgsql(connectionString, npgsql => npgsql
                .MigrationsAssembly(MigrationsAssembly)
                .MigrationsHistoryTable("__EFMigrationsHistory", "public"));
        });

        return services;
    }
}
