using System.Diagnostics;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace FinCore.Infrastructure.Persistence;

/// <summary>
/// Readiness probe: can this instance actually reach its database? A pool that hands out a
/// broken connection is not ready, and the answer has to come from a round trip, not from
/// configuration.
/// </summary>
public sealed class DatabaseHealthCheck(AppDbContext dbContext) : IHealthCheck
{
    public async Task<HealthCheckResult> CheckHealthAsync(
        HealthCheckContext context,
        CancellationToken cancellationToken = default)
    {
        var started = Stopwatch.GetTimestamp();

        try
        {
            var reachable = await dbContext.Database.CanConnectAsync(cancellationToken);
            var elapsed = Stopwatch.GetElapsedTime(started).TotalMilliseconds;

            return reachable
                ? HealthCheckResult.Healthy("Database reachable.", new Dictionary<string, object>
                {
                    ["durationMs"] = Math.Round(elapsed, 1),
                })
                : HealthCheckResult.Unhealthy("Database did not answer.");
        }
        catch (Exception exception)
        {
            // The message is a class name, never a connection string.
            return HealthCheckResult.Unhealthy(
                "Database check failed.",
                exception,
                new Dictionary<string, object> { ["error"] = exception.GetType().Name });
        }
    }
}
