using System.Security.Claims;
using AuthDemo.Data;
using AuthDemo.Helpers;
using Microsoft.EntityFrameworkCore;

namespace AuthDemo.Services;

// Centralized tenant, branch and permission checks for newly added endpoints.
// Scoped per HTTP request with per-request memoization to avoid duplicate DB round trips.
public sealed class PharmacyWorkflowAccess
{
    private readonly AppDbContext _db;
    private readonly PharmacyPermissionChecker _permissions;
    private readonly Dictionary<string, (int Pharmacy, int Branch, int User, string? Error)> _resolveCache = new();
    private readonly Dictionary<string, bool> _permissionCache = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<(int PharmacyId, int InternalBranchId), int?> _publicBranchCache = new();

    public PharmacyWorkflowAccess(AppDbContext db, PharmacyPermissionChecker permissions)
    { _db = db; _permissions = permissions; }

    public async Task<(int Pharmacy, int Branch, int User, string? Error)> ResolveAsync(
        ClaimsPrincipal actor, int? publicBranchId, int? resourceInternalBranchId = null, CancellationToken ct = default)
    {
        if (!int.TryParse(actor.FindFirst(ClaimTypes.NameIdentifier)?.Value ?? actor.FindFirst("userId")?.Value, out var uid))
            return (0, 0, 0, "Authentication required.");

        var cacheKey = $"{uid}:{publicBranchId?.ToString() ?? ""}:{resourceInternalBranchId?.ToString() ?? ""}";
        if (_resolveCache.TryGetValue(cacheKey, out var cached))
            return cached;

        var user = await _db.Users.AsNoTracking().Where(x => x.Id == uid && x.IsActive)
            .Select(x => new { x.Id, x.PharmacyId, x.BranchId, x.Role, x.AccountStatus }).FirstOrDefaultAsync(ct);
        if (user?.PharmacyId is not int pharmacy || pharmacy <= 0 ||
            !string.Equals(user.AccountStatus, "Active", StringComparison.OrdinalIgnoreCase))
            return _resolveCache[cacheKey] = (0, 0, uid, "Active pharmacy assignment required.");
        if (!actor.IsInRole(user.Role ?? ""))
            return _resolveCache[cacheKey] = (0, 0, uid, "Invalid role.");
        int branch;
        if (user.Role == "Pharmacist")
        {
            if (user.BranchId is not int assigned || assigned <= 0)
                return _resolveCache[cacheKey] = (0, 0, uid, "Branch assignment required.");
            branch = assigned;
        }
        else if (user.Role == "PharmacyAdmin")
        {
            if (resourceInternalBranchId.HasValue) branch = resourceInternalBranchId.Value;
            else if (publicBranchId is > 0)
            {
                branch = await _db.PharmacyBranchIdentities.AsNoTracking()
                    .Where(x => x.PharmacyId == pharmacy && x.BranchId == publicBranchId.Value)
                    .Select(x => x.ExistingBranchId).FirstOrDefaultAsync(ct);
            }
            else return _resolveCache[cacheKey] = (0, 0, uid, "Select a public branchId.");
        }
        else return _resolveCache[cacheKey] = (0, 0, uid, "Role is not permitted.");
        if (resourceInternalBranchId.HasValue && branch != resourceInternalBranchId.Value)
            return _resolveCache[cacheKey] = (0, 0, uid, "This resource belongs to another branch.");
        if (!await _db.Branches.AsNoTracking().AnyAsync(x => x.Id == branch && x.PharmacyId == pharmacy && x.IsActive, ct))
            return _resolveCache[cacheKey] = (0, 0, uid, "Branch is not active in your pharmacy.");
        if (publicBranchId.HasValue && user.Role == "Pharmacist")
        {
            var publicId = await PublicBranchAsync(pharmacy, branch, ct);
            if (publicId != publicBranchId) return _resolveCache[cacheKey] = (0, 0, uid, "Branch mismatch.");
        }
        return _resolveCache[cacheKey] = (pharmacy, branch, uid, null);
    }

    public async Task<bool> CanAsync(int userId, string module, string action)
    {
        var key = $"{userId}:{module}:{action}";
        if (_permissionCache.TryGetValue(key, out var allowed))
            return allowed;
        allowed = await _permissions.HasPermissionAsync(userId, module, action);
        _permissionCache[key] = allowed;
        return allowed;
    }

    public async Task<int?> PublicBranchAsync(int pharmacyId, int internalBranchId, CancellationToken ct = default)
    {
        var key = (pharmacyId, internalBranchId);
        if (_publicBranchCache.TryGetValue(key, out var cached))
            return cached;
        var publicId = await _db.PharmacyBranchIdentities.AsNoTracking()
            .Where(x => x.PharmacyId == pharmacyId && x.ExistingBranchId == internalBranchId)
            .Select(x => (int?)x.BranchId).FirstOrDefaultAsync(ct);
        _publicBranchCache[key] = publicId;
        return publicId;
    }
}
