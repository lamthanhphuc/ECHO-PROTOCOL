using EchoProtocol.Api.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace EchoProtocol.Api.Health;

public sealed class SchemaHealthCheck(AppDbContext db) : IHealthCheck
{
    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        var applied = await db.Database.GetAppliedMigrationsAsync(cancellationToken);
        return db.Database.GetMigrations().ToHashSet(StringComparer.Ordinal).SetEquals(applied)
            ? HealthCheckResult.Healthy()
            : HealthCheckResult.Unhealthy("Database migration history differs from the release.");
    }
}
