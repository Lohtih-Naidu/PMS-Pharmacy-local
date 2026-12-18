using AuthDemo.Data;
using AuthDemo.Hubs;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;

namespace AuthDemo.Services;

public sealed class CaptureEventOutboxWorker : BackgroundService
{
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly IHubContext<PrescriptionCaptureHub> _hub;
    private readonly ILogger<CaptureEventOutboxWorker> _logger;

    public CaptureEventOutboxWorker(
        IServiceScopeFactory scopeFactory,
        IHubContext<PrescriptionCaptureHub> hub,
        ILogger<CaptureEventOutboxWorker> logger)
    {
        _scopeFactory = scopeFactory;
        _hub = hub;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await DispatchPendingAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Capture event outbox dispatch iteration failed.");
            }

            await Task.Delay(TimeSpan.FromSeconds(1), stoppingToken);
        }
    }

    public async Task DispatchPendingAsync(CancellationToken ct)
    {
        using var scope = _scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

        var pending = await db.PharmacyCaptureEventOutboxes
            .Where(x => x.DispatchedAt == null && x.Attempts < 10)
            .OrderBy(x => x.Id)
            .Take(50)
            .ToListAsync(ct);

        if (pending.Count == 0) return;

        foreach (var evt in pending)
        {
            try
            {
                var group = PrescriptionCaptureHub.UserGroup(evt.PharmacistUserId, evt.PharmacyId, evt.BranchId);
                await _hub.Clients.Group(group).SendAsync(evt.EventType, new
                {
                    eventId = evt.EventId,
                    sessionId = evt.SessionId,
                    draftId = evt.DraftId,
                    deviceId = evt.DeviceId,
                    state = evt.State,
                    version = Convert.ToBase64String(BitConverter.GetBytes(evt.Version)),
                    occurredAt = DateTime.SpecifyKind(evt.OccurredAt, DateTimeKind.Utc)
                }, ct);
                evt.DispatchedAt = DateTime.UtcNow;
                evt.LastError = null;
            }
            catch (Exception ex)
            {
                evt.Attempts++;
                evt.LastError = ex.Message.Length > 480 ? ex.Message[..480] : ex.Message;
            }
        }

        await db.SaveChangesAsync(ct);
    }
}
