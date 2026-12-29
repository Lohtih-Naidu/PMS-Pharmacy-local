using System.Security.Claims;
using System.Text.Json;
using AuthDemo.Controllers;
using AuthDemo.Data;
using AuthDemo.Helpers;
using AuthDemo.Models;
using AuthDemo.Services;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Backend.Tests;

public class ExpiryAlertConsistencyTests
{
    private static readonly JsonSerializerOptions CamelJson = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };
    private static JsonElement ToJson(object? value) => JsonDocument.Parse(JsonSerializer.Serialize(value, CamelJson)).RootElement;

    private static AppDbContext CreateDb(string name)
    {
        var opts = new DbContextOptionsBuilder<AppDbContext>()
            .UseInMemoryDatabase(name)
            .Options;
        return new AppDbContext(opts);
    }

    private static ClaimsPrincipal AdminPrincipal() =>
        new(new ClaimsIdentity(new[]
        {
            new Claim(ClaimTypes.NameIdentifier, "10"),
            new Claim(ClaimTypes.Role, "PharmacyAdmin"),
            new Claim("PharmacyId", "1"),
            new Claim("BranchId", "101"),
            new Claim("IsPharmacyAssigned", "true")
        }, "TestAuth"));

    [Fact]
    public async Task DashboardAndExpiryAlerts_ProduceExactSameCounts_AcrossAllCategories()
    {
        await using var db = CreateDb(nameof(DashboardAndExpiryAlerts_ProduceExactSameCounts_AcrossAllCategories));
        var expiryService = new MedicineExpiryService();
        var today = expiryService.GetTodayInTimeZone();

        db.Pharmacies.AddRange(
            new PharmacyTenant { Id = 1, Name = "Alpha Pharmacy", IsActive = true },
            new PharmacyTenant { Id = 2, Name = "Beta Pharmacy", IsActive = true });

        db.Branches.AddRange(
            new Branch { Id = 101, PharmacyId = 1, Name = "Main", IsMainBranch = true, IsActive = true },
            new Branch { Id = 102, PharmacyId = 1, Name = "Inactive Branch", IsMainBranch = false, IsActive = false },
            new Branch { Id = 201, PharmacyId = 2, Name = "Other", IsMainBranch = true, IsActive = true });

        db.PharmacyBranchIdentities.AddRange(
            new PharmacyBranchIdentity { PharmacyId = 1, BranchId = 1, ExistingBranchId = 101 },
            new PharmacyBranchIdentity { PharmacyId = 1, BranchId = 2, ExistingBranchId = 102 },
            new PharmacyBranchIdentity { PharmacyId = 2, BranchId = 1, ExistingBranchId = 201 });

        db.Users.Add(new User
        {
            Id = 10, Name = "Admin", Email = "admin@alpha.test",
            Role = "PharmacyAdmin", AccountStatus = "Active", IsActive = true,
            PharmacyId = 1, BranchId = 101
        });
        db.UserPermissions.AddRange(
            new UserPermission { UserId = 10, Module = "Dashboard", CanView = true },
            new UserPermission { UserId = 10, Module = "Stock", CanView = true },
            new UserPermission { UserId = 10, Module = "Reports", CanView = true });

        db.Medicines.AddRange(
            new Medicine { Id = 1, PharmacyId = 1, BranchId = 101, Name = "Med A", MedicineCode = "M1", IsActive = true },
            new Medicine { Id = 2, PharmacyId = 1, BranchId = 102, Name = "Med Inactive", MedicineCode = "M2", IsActive = true },
            new Medicine { Id = 3, PharmacyId = 2, BranchId = 201, Name = "Med Other", MedicineCode = "M3", IsActive = true });

        db.Inventories.AddRange(
            new Inventory { Id = 1, PharmacyId = 1, BranchId = 101, MedicineId = 1, CurrentStock = 100, AvailableStock = 100 },
            new Inventory { Id = 2, PharmacyId = 1, BranchId = 102, MedicineId = 2, CurrentStock = 50, AvailableStock = 50 },
            new Inventory { Id = 3, PharmacyId = 2, BranchId = 201, MedicineId = 3, CurrentStock = 50, AvailableStock = 50 });

        db.MedicineBatches.AddRange(
            // 1. Expired (today - 2 days)
            new MedicineBatch { Id = 1, InventoryId = 1, BatchNumber = "B-EXP", ExpiryDate = today.AddDays(-2).ToDateTime(TimeOnly.MinValue), RemainingQuantity = 10 },
            // 2. ExpiringToday (today with non-zero time)
            new MedicineBatch { Id = 2, InventoryId = 1, BatchNumber = "B-TODAY", ExpiryDate = today.ToDateTime(new TimeOnly(14, 30)), RemainingQuantity = 15 },
            // 3. Expiring within 7 days (today + 5 days)
            new MedicineBatch { Id = 3, InventoryId = 1, BatchNumber = "B-7D", ExpiryDate = today.AddDays(5).ToDateTime(TimeOnly.MinValue), RemainingQuantity = 20 },
            // 4. Expiring on day 30 with non-zero time
            new MedicineBatch { Id = 4, InventoryId = 1, BatchNumber = "B-30D", ExpiryDate = today.AddDays(30).ToDateTime(new TimeOnly(18, 0)), RemainingQuantity = 25 },
            // 5. Valid (> 30 days) - excluded from 30d alerts
            new MedicineBatch { Id = 5, InventoryId = 1, BatchNumber = "B-VALID", ExpiryDate = today.AddDays(60).ToDateTime(TimeOnly.MinValue), RemainingQuantity = 30 },
            // 6. Zero quantity - excluded
            new MedicineBatch { Id = 6, InventoryId = 1, BatchNumber = "B-ZERO", ExpiryDate = today.AddDays(-1).ToDateTime(TimeOnly.MinValue), RemainingQuantity = 0 },
            // 7. Inactive branch - excluded
            new MedicineBatch { Id = 7, InventoryId = 2, BatchNumber = "B-INACT", ExpiryDate = today.AddDays(-1).ToDateTime(TimeOnly.MinValue), RemainingQuantity = 10 },
            // 8. Other pharmacy - excluded
            new MedicineBatch { Id = 8, InventoryId = 3, BatchNumber = "B-OTHER", ExpiryDate = today.AddDays(-1).ToDateTime(TimeOnly.MinValue), RemainingQuantity = 10 });

        await db.SaveChangesAsync();

        var checker = new PharmacyPermissionChecker(db);
        var dashCtrl = new PharmacyAdminDashboardController(db, checker, expiryService)
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext { User = AdminPrincipal() } }
        };
        var alertsCtrl = new ExpiryAlertsController(db, expiryService, checker)
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext { User = AdminPrincipal() } }
        };

        var dashJson = ToJson(Assert.IsType<OkObjectResult>(await dashCtrl.Get(CancellationToken.None)).Value);
        var alertsListJson = ToJson(Assert.IsType<OkObjectResult>(await alertsCtrl.List(null, null, 30, 1, 20, CancellationToken.None)).Value);
        var alertsSummaryJson = ToJson(Assert.IsType<OkObjectResult>(await alertsCtrl.Summary(null, 30, CancellationToken.None)).Value);

        // Expected: 4 batches (B-EXP, B-TODAY, B-7D, B-30D)
        Assert.Equal(4, dashJson.GetProperty("summary").GetProperty("expiryAlerts").GetInt32());
        Assert.Equal(4, dashJson.GetProperty("expiryAlerts").GetArrayLength());
        Assert.Equal(4, alertsListJson.GetProperty("totalCount").GetInt32());
        Assert.Equal(4, alertsSummaryJson.GetProperty("totalExpiryAlerts").GetInt32());
        Assert.Equal(1, alertsSummaryJson.GetProperty("expiredBatches").GetInt32());
        Assert.Equal(1, alertsSummaryJson.GetProperty("expiringTodayBatches").GetInt32());
        Assert.Equal(2, alertsSummaryJson.GetProperty("expiringWithin7Days").GetInt32()); // B-TODAY + B-7D
        Assert.Equal(3, alertsSummaryJson.GetProperty("expiringWithin30Days").GetInt32()); // B-TODAY + B-7D + B-30D

        // Status labels match MedicineExpiryService across dashboard and alerts
        Assert.Equal("Expired", dashJson.GetProperty("expiryAlerts")[0].GetProperty("status").GetString());
        Assert.Equal("ExpiringToday", dashJson.GetProperty("expiryAlerts")[1].GetProperty("status").GetString());
        Assert.Equal("ExpiringSoon", dashJson.GetProperty("expiryAlerts")[2].GetProperty("status").GetString());
    }
}
