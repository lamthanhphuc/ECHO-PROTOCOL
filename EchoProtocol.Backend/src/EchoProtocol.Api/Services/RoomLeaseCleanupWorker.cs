using EchoProtocol.Api.Data;

namespace EchoProtocol.Api.Services;

public sealed class RoomLeaseCleanupWorker(
    IServiceScopeFactory scopes, TimeProvider clock, ILogger<RoomLeaseCleanupWorker> logger) : BackgroundService
{
    private static readonly TimeSpan RecoveryGrace = TimeSpan.FromMinutes(2);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(30), clock);
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
                var now = clock.GetUtcNow().UtcDateTime;
                await RoomSessionService.CloseExpiredAsync(db, db.RoomSessions, now - RecoveryGrace, now, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch (Exception exception) { logger.LogError(exception, "Expired room cleanup failed"); }
        }
    }
}
