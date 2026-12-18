using System.Security.Claims;
using AuthDemo.Data;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;

namespace AuthDemo.Hubs;

[Authorize(Roles = "PharmacyAdmin,Pharmacist")]
public sealed class PrescriptionCaptureHub : Hub
{
    private readonly AppDbContext _db;
    public PrescriptionCaptureHub(AppDbContext db) => _db = db;

    public static string UserGroup(int userId, int pharmacyId, int branchId) =>
        $"capture:user:{userId}:pharmacy:{pharmacyId}:branch:{branchId}";

    public override async Task OnConnectedAsync()
    {
        var principal = Context.User;
        if (principal?.Identity?.IsAuthenticated != true ||
            !int.TryParse(principal.FindFirstValue(ClaimTypes.NameIdentifier), out var userId) || userId <= 0 ||
            !int.TryParse(principal.FindFirstValue("PharmacyId"), out var pharmacyId) || pharmacyId <= 0)
        {
            Context.Abort();
            return;
        }

        var user = await _db.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Id == userId);
        if (user == null || !user.IsActive || user.PharmacyId != pharmacyId)
        {
            Context.Abort();
            return;
        }

        int branchId = 0;
        if (int.TryParse(principal.FindFirstValue("BranchId"), out var claimBranch) && claimBranch > 0)
            branchId = claimBranch;
        else if (user.BranchId.HasValue && user.BranchId.Value > 0)
            branchId = user.BranchId.Value;

        if (branchId <= 0 || (string.Equals(user.Role, "Pharmacist", StringComparison.OrdinalIgnoreCase) && user.BranchId != branchId))
        {
            Context.Abort();
            return;
        }

        await Groups.AddToGroupAsync(Context.ConnectionId, UserGroup(userId, pharmacyId, branchId));
        await base.OnConnectedAsync();
    }
}
