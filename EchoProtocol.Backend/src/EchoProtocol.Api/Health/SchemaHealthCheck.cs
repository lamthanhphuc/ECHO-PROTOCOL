using EchoProtocol.Api.Data;
using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace EchoProtocol.Api.Health;

public sealed class SchemaHealthCheck(AppDbContext db) : IHealthCheck
{
    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        return await RemoteFixedLifecycleSchema.HasKnownHistoryAsync(db, requireComplete: true, cancellationToken)
            && await RemoteFixedLifecycleSchema.IsCompatibleAsync(db, cancellationToken)
            ? HealthCheckResult.Healthy()
            : HealthCheckResult.Unhealthy("Database migration history differs from the release.");
    }
}
