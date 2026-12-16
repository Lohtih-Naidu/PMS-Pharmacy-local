using AuthDemo.Data;
using AuthDemo.Models;
using Microsoft.EntityFrameworkCore;

namespace AuthDemo.Services;

public sealed class NotificationEmailWorker(
    IServiceScopeFactory scopes,
    ILogger<NotificationEmailWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(60));
        do
        {
            try
            {
                await ProcessBatchAsync(stoppingToken);
            }
            catch (Exception ex) when (!(ex is OperationCanceledException && stoppingToken.IsCancellationRequested))
            {
                logger.LogError(ex, "Error while processing admin notification email outbox.");
            }
        } while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    private async Task ProcessBatchAsync(CancellationToken ct)
    {
        await using var readScope = scopes.CreateAsyncScope();
        var db = readScope.ServiceProvider.GetRequiredService<AppDbContext>();
        var now = DateTime.UtcNow;

        var dueIds = await db.NotificationEmailOutboxes.AsNoTracking()
            .Where(x => x.Status == NotificationEmailOutbox.StatusPending && x.NextAttemptAt <= now)
            .OrderBy(x => x.NextAttemptAt)
            .Take(25)
            .Select(x => x.Id)
            .ToListAsync(ct);

        foreach (var id in dueIds)
        {
            if (ct.IsCancellationRequested) break;
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                await scope.ServiceProvider
                    .GetRequiredService<AdminNotificationService>()
                    .TryDeliverEmailOutboxAsync(id, ct);
            }
            catch (Exception ex) when (!(ex is OperationCanceledException && ct.IsCancellationRequested))
            {
                logger.LogWarning(ex, "Failed to deliver admin notification email {OutboxId}.", id);
            }
        }
    }
}
