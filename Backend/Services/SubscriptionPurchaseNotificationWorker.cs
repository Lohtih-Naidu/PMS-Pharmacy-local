using AuthDemo.Data;
using AuthDemo.Models;
using Microsoft.EntityFrameworkCore;

namespace AuthDemo.Services;

public sealed class SubscriptionPurchaseNotificationWorker(
    IServiceScopeFactory scopes,
    ILogger<SubscriptionPurchaseNotificationWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(15));
        do
        {
            try
            {
                await ProcessBatchAsync(stoppingToken);
            }
            catch (Exception ex) when (!(ex is OperationCanceledException && stoppingToken.IsCancellationRequested))
            {
                logger.LogError(ex, "Error while processing subscription purchase notification outbox.");
            }
        } while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    private async Task ProcessBatchAsync(CancellationToken ct)
    {
        await using var readScope = scopes.CreateAsyncScope();
        var db = readScope.ServiceProvider.GetRequiredService<AppDbContext>();
        var now = DateTime.UtcNow;

        var dueIds = await db.SubscriptionPurchaseEventOutboxes.AsNoTracking()
            .Where(x => x.Status == SubscriptionPurchaseEventOutbox.StatusPending && x.NextAttemptAt <= now)
            .OrderBy(x => x.NextAttemptAt)
            .Take(20)
            .Select(x => x.Id)
            .ToListAsync(ct);

        foreach (var id in dueIds)
        {
            if (ct.IsCancellationRequested) break;
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                await scope.ServiceProvider
                    .GetRequiredService<PharmacySubscriptionProvisioningService>()
                    .TryDeliverPurchaseOutboxAsync(id, ct);
            }
            catch (Exception ex) when (!(ex is OperationCanceledException && ct.IsCancellationRequested))
            {
                logger.LogWarning(ex, "Failed to deliver subscription purchase outbox {OutboxId}.", id);
            }
        }
    }
}
