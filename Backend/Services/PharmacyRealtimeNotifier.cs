using AuthDemo.Hubs;
using Microsoft.AspNetCore.SignalR;

namespace AuthDemo.Services;

public interface IPharmacyRealtimeNotifier
{
    Task PublishAsync(int pharmacyId, int branchId, string eventName, object payload, CancellationToken ct = default);
    Task PublishReportsChangedAsync(int pharmacyId, int branchId, string[] domains, CancellationToken ct = default);
    Task PublishPharmacistDashboardChangedAsync(int pharmacyId, int branchId, string[] domains, CancellationToken ct = default);
    Task PublishPrescriptionQueueChangedAsync(int pharmacyId, int branchId, string kind, int recordId, string changeType, CancellationToken ct = default);
}

public sealed class PharmacyRealtimeNotifier : IPharmacyRealtimeNotifier
{
    private readonly IHubContext<PharmacyHub> _hub;
    public PharmacyRealtimeNotifier(IHubContext<PharmacyHub> hub) => _hub = hub;

    public Task PublishAsync(int pharmacyId, int branchId, string eventName, object payload, CancellationToken ct = default)
    {
        if (pharmacyId <= 0 || branchId <= 0)
            throw new ArgumentOutOfRangeException(nameof(pharmacyId), "Pharmacy and branch identifiers must be positive.");
        return _hub.Clients.Group(PharmacyHub.BranchGroup(pharmacyId, branchId))
            .SendAsync(eventName, new { PharmacyId = pharmacyId, BranchId = branchId, Data = payload }, ct);
    }

    public Task PublishReportsChangedAsync(int pharmacyId, int branchId, string[] domains, CancellationToken ct = default)
    {
        if (pharmacyId <= 0 || branchId <= 0)
            return Task.CompletedTask;

        return _hub.Clients.Group(PharmacyHub.BranchGroup(pharmacyId, branchId))
            .SendAsync("ReportsChanged", new
            {
                eventId = Guid.NewGuid().ToString("N"),
                pharmacyId,
                branchId,
                domains,
                occurredAt = DateTime.UtcNow
            }, ct);
    }

    public Task PublishPharmacistDashboardChangedAsync(int pharmacyId, int branchId, string[] domains, CancellationToken ct = default)
    {
        if (pharmacyId <= 0 || branchId <= 0)
            return Task.CompletedTask;

        return _hub.Clients.Group(PharmacyHub.BranchGroup(pharmacyId, branchId))
            .SendAsync("PharmacistDashboardChanged", new
            {
                eventId = Guid.NewGuid().ToString("N"),
                pharmacyId,
                branchId,
                domains,
                occurredAt = DateTime.UtcNow
            }, ct);
    }

    public Task PublishPrescriptionQueueChangedAsync(int pharmacyId, int branchId, string kind, int recordId, string changeType, CancellationToken ct = default)
    {
        if (pharmacyId <= 0 || branchId <= 0)
            return Task.CompletedTask;

        return _hub.Clients.Group(PharmacyHub.BranchGroup(pharmacyId, branchId))
            .SendAsync("PrescriptionQueueChanged", new
            {
                eventId = Guid.NewGuid().ToString("N"),
                pharmacyId,
                branchId,
                kind,
                recordId,
                changeType,
                occurredAt = DateTime.UtcNow
            }, ct);
    }
}
