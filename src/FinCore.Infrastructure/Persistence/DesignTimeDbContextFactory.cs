using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace FinCore.Infrastructure.Persistence;

/// <summary>
/// Used by <c>dotnet ef</c> only. The connection string comes from the environment
/// (<c>CONNECTIONSTRINGS__DEFAULT</c>), so no credential is ever compiled into the assembly:
/// <code>
/// CONNECTIONSTRINGS__DEFAULT="Host=...;Database=...;Username=...;Password=..." \
///   dotnet ef migrations add Initial --project src/FinCore.Migrations.PostgreSql \
///   --startup-project src/FinCore.Api
/// </code>
/// </summary>
public sealed class DesignTimeDbContextFactory : IDesignTimeDbContextFactory<AppDbContext>
{
    public AppDbContext CreateDbContext(string[] args)
    {
        string connectionString = ReadArgument(args, "--connection")
            ?? Environment.GetEnvironmentVariable("CONNECTIONSTRINGS__DEFAULT")
            ?? "Host=localhost;Port=5432;Database=fincore_design;Username=postgres;Password=postgres";

        var optionsBuilder = new DbContextOptionsBuilder<AppDbContext>();
        optionsBuilder.UseNpgsql(connectionString, npgsql => npgsql
            .MigrationsAssembly(PersistenceServiceCollectionExtensions.MigrationsAssembly)
            .MigrationsHistoryTable("__EFMigrationsHistory", "public"));

        return new AppDbContext(optionsBuilder.Options);
    }

    private static string? ReadArgument(string[] args, string name)
    {
        for (int index = 0; index < args.Length - 1; index++)
        {
            if (string.Equals(args[index], name, StringComparison.OrdinalIgnoreCase))
            {
                return args[index + 1];
            }
        }

        return null;
    }
}
