using System.Security.Claims;
using System.Text.Json;
using AuthDemo.Controllers;
using AuthDemo.Data;
using AuthDemo.DTOs;
using AuthDemo.Helpers;
using AuthDemo.Models;
using AuthDemo.Services;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Backend.Tests;

public class PharmacistStockTransferAcceptanceTests
{
    private static readonly JsonSerializerOptions CamelJson = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };
    private static JsonElement ToJson(object? value) => JsonDocument.Parse(JsonSerializer.Serialize(value, CamelJson)).RootElement;

    private static AppDbContext CreateDb(string name)
    {
        var opts = new DbContextOptionsBuilder<AppDbContext>()
            .UseInMemoryDatabase(name)
            .ConfigureWarnings(w => w.Ignore(InMemoryEventId.TransactionIgnoredWarning))
            .Options;
        return new AppDbContext(opts);
    }

    private static ClaimsPrincipal Principal(int userId, string role, int pharmacyId, int branchId) =>
        new(new ClaimsIdentity(new[]
        {
            new Claim(ClaimTypes.NameIdentifier, userId.ToString()),
            new Claim(ClaimTypes.Name, $"{role}-{userId}"),
            new Claim(ClaimTypes.Role, role),
            new Claim("PharmacyId", pharmacyId.ToString()),
            new Claim("BranchId", branchId.ToString()),
            new Claim("IsPharmacyAssigned", "true")
        }, "TestAuth"));

    private static AdminNotificationService CreateNotificationService(AppDbContext db) =>
        new(db, null!, new MedicineExpiryService(), NullLogger<AdminNotificationService>.Instance);

    private static async Task SeedAsync(AppDbContext db)
    {
        db.Pharmacies.Add(new PharmacyTenant { Id = 1, Name = "Pirnav Pharmacy", IsActive = true });
        db.Branches.AddRange(
            new Branch { Id = 10, PharmacyId = 1, Name = "Main Branch", IsMainBranch = true, IsActive = true },
            new Branch { Id = 20, PharmacyId = 1, Name = "Kondapur Branch", IsMainBranch = false, IsActive = true });
        db.PharmacyBranchIdentities.AddRange(
            new PharmacyBranchIdentity { PharmacyId = 1, BranchId = 1, ExistingBranchId = 10 },
            new PharmacyBranchIdentity { PharmacyId = 1, BranchId = 2, ExistingBranchId = 20 });

        db.Users.AddRange(
            new User { Id = 1, Name = "Admin", Email = "admin@t.local", Role = "PharmacyAdmin", PharmacyId = 1, BranchId = 10, IsActive = true, AccountStatus = "Active" },
            new User { Id = 2, Name = "Main Pharm", Email = "main@t.local", Role = "Pharmacist", PharmacyId = 1, BranchId = 10, IsActive = true, AccountStatus = "Active" },
            new User { Id = 3, Name = "Kondapur Pharm", Email = "kdp@t.local", Role = "Pharmacist", PharmacyId = 1, BranchId = 20, IsActive = true, AccountStatus = "Active" });

        db.UserPermissions.AddRange(
            new UserPermission { UserId = 1, Module = "Stock Transfers", CanView = true, CanCreate = true, CanEdit = true, CanDelete = true });

        db.Medicines.Add(new Medicine
        {
            Id = 100,
            PharmacyId = 1,
            BranchId = 10,
            MedicineCode = "ACE-100",
            Name = "Aceclofenac 100 mg",
            SellingPrice = 15m,
            IsActive = true,
            StockQuantity = 50
        });
        db.Inventories.Add(new Inventory
        {
            Id = 200,
            PharmacyId = 1,
            BranchId = 10,
            MedicineId = 100,
            CurrentStock = 50,
            AvailableStock = 50,
            ReorderLevel = 5
        });
        db.MedicineBatches.Add(new MedicineBatch
        {
            Id = 300,
            InventoryId = 200,
            BatchNumber = "BAT-1227",
            ManufactureDate = DateTime.UtcNow.AddMonths(-1),
            ExpiryDate = DateTime.UtcNow.AddYears(1),
            QuantityReceived = 50,
            RemainingQuantity = 50,
            PurchasePrice = 10m,
            SellingPrice = 15m,
            GST = 12m
        });
        await db.SaveChangesAsync();
    }

    [Fact]
    public async Task DispatchedTransfer_NotifiesDestinationPharmacist_And_AcceptUpdatesDestinationIdempotently()
    {
        await using var db = CreateDb(nameof(DispatchedTransfer_NotifiesDestinationPharmacist_And_AcceptUpdatesDestinationIdempotently));
        await SeedAsync(db);

        var notifSvc = CreateNotificationService(db);
        var checker = new PharmacyPermissionChecker(db);
        var adminCtrl = new StockTransferController(db, checker, notifSvc)
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext { User = Principal(1, "PharmacyAdmin", 1, 10) } }
        };

        var createRes = Assert.IsType<CreatedAtActionResult>(await adminCtrl.Create(new CreateStockTransferDto
        {
            FromBranchId = 1,
            ToBranchId = 2,
            MedicineName = "Aceclofenac 100 mg",
            BatchNumber = "BAT-1227",
            TransferQuantity = 10,
            RequestedBy = "Admin"
        }));
        Assert.Equal(201, createRes.StatusCode);
        var transferId = ToJson(createRes.Value).GetProperty("transfer").GetProperty("id").GetInt32();

        Assert.IsType<OkObjectResult>(await adminCtrl.Status(transferId, new TransferStatusDto("Approved")));
        Assert.IsType<OkObjectResult>(await adminCtrl.Dispatch(transferId));

        // Destination pharmacist (UserId=3, BranchId=20) received stock-transfers notifications; Main pharmacist (UserId=2) did not
        var destNotifs = await db.PharmacyNotifications.Where(n => n.UserId == 3 && n.Category == "stock-transfers").ToListAsync();
        Assert.Equal(2, destNotifs.Count); // Requested + Dispatched
        Assert.All(destNotifs, n => Assert.False(n.IsRead));
        Assert.Empty(db.PharmacyNotifications.Where(n => n.UserId == 2 && n.Category == "stock-transfers"));

        // Source branch pharmacist cannot see or accept destination transfer
        var mainPharmCtrl = new PharmacistStockTransfersController(db, notifSvc)
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext { User = Principal(2, "Pharmacist", 1, 10) } }
        };
        var mainListJson = ToJson(Assert.IsType<OkObjectResult>(await mainPharmCtrl.List("Dispatched")).Value);
        Assert.Equal(0, mainListJson.GetProperty("total").GetInt32());
        Assert.IsType<NotFoundObjectResult>(await mainPharmCtrl.Accept(transferId));

        // Destination pharmacist sees Dispatched transfer and accepts once
        var destPharmCtrl = new PharmacistStockTransfersController(db, notifSvc)
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext { User = Principal(3, "Pharmacist", 1, 20) } }
        };
        var destListJson = ToJson(Assert.IsType<OkObjectResult>(await destPharmCtrl.List("Dispatched")).Value);
        Assert.Equal(1, destListJson.GetProperty("total").GetInt32());

        var acceptRes = Assert.IsType<OkObjectResult>(await destPharmCtrl.Accept(transferId));
        var acceptJson = ToJson(acceptRes.Value);
        Assert.True(acceptJson.GetProperty("success").GetBoolean());
        Assert.False(acceptJson.GetProperty("alreadyAccepted").GetBoolean());
        Assert.Equal("Received", acceptJson.GetProperty("transfer").GetProperty("status").GetString());
        Assert.Equal(10, acceptJson.GetProperty("inventory").GetProperty("availableStock").GetInt32());

        // Source inventory remains 40 (50 - 10 at dispatch); destination inventory is 10
        var srcInv = await db.Inventories.SingleAsync(i => i.BranchId == 10 && i.MedicineId == 100);
        var dstInv = await db.Inventories.SingleAsync(i => i.BranchId == 20 && i.MedicineId == 100);
        Assert.Equal(40, srcInv.AvailableStock);
        Assert.Equal(10, dstInv.AvailableStock);

        // Notifications marked read on acceptance
        Assert.All(await db.PharmacyNotifications.Where(n => n.UserId == 3 && n.ReferenceId == transferId).ToListAsync(), n => Assert.True(n.IsRead));

        // Repeated accept is idempotent (no duplicate BranchTransferIn or stock increase)
        var repeatRes = Assert.IsType<OkObjectResult>(await destPharmCtrl.Accept(transferId));
        var repeatJson = ToJson(repeatRes.Value);
        Assert.True(repeatJson.GetProperty("alreadyAccepted").GetBoolean());
        Assert.Equal(10, (await db.Inventories.SingleAsync(i => i.BranchId == 20 && i.MedicineId == 100)).AvailableStock);
        Assert.Equal(1, await db.StockTransactions.CountAsync(t => t.ReferenceType == "StockTransfer" && t.ReferenceId == transferId && t.TransactionType == "BranchTransferIn"));
    }

    [Fact]
    public async Task CreateTransfer_RejectsSameBranch_And_DuplicateBranchNames()
    {
        await using var db = CreateDb(nameof(CreateTransfer_RejectsSameBranch_And_DuplicateBranchNames));
        await SeedAsync(db);
        // Add a second branch with duplicate name "Kondapur Branch"
        db.Branches.Add(new Branch { Id = 21, PharmacyId = 1, Name = "Kondapur Branch", IsMainBranch = false, IsActive = true });
        db.PharmacyBranchIdentities.Add(new PharmacyBranchIdentity { PharmacyId = 1, BranchId = 3, ExistingBranchId = 21 });
        await db.SaveChangesAsync();

        var checker = new PharmacyPermissionChecker(db);
        var adminCtrl = new StockTransferController(db, checker, CreateNotificationService(db))
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext { User = Principal(1, "PharmacyAdmin", 1, 10) } }
        };

        // Same IDs -> 400
        Assert.IsType<BadRequestObjectResult>(await adminCtrl.Create(new CreateStockTransferDto
        {
            FromBranchId = 1,
            ToBranchId = 1,
            MedicineName = "Aceclofenac 100 mg",
            BatchNumber = "BAT-1227",
            TransferQuantity = 5
        }));

        // Duplicate name by name-only fallback -> 400
        Assert.IsType<BadRequestObjectResult>(await adminCtrl.Create(new CreateStockTransferDto
        {
            FromLocation = "Main Branch",
            ToLocation = "Kondapur Branch",
            MedicineName = "Aceclofenac 100 mg",
            BatchNumber = "BAT-1227",
            TransferQuantity = 5
        }));
    }

    [Fact]
    public async Task PharmacistStockTransfers_DisplayFields_AreNeverObjects_And_ErrorsAreStructured()
    {
        await using var db = CreateDb(nameof(PharmacistStockTransfers_DisplayFields_AreNeverObjects_And_ErrorsAreStructured));
        await SeedAsync(db);

        // Add a transfer referencing missing medicine/batch/source-branch and numeric-like strings
        db.StockTransfers.Add(new StockTransfer
        {
            Id = 901,
            PharmacyId = 1,
            FromBranchId = 999, // missing source branch
            ToBranchId = 20,
            MedicineId = 9999, // missing medicine
            MedicineBatchId = null, // null batch
            Quantity = 5,
            Status = "Dispatched",
            RequestedBy = "   ",
            ApprovedBy = ""
        });
        await db.SaveChangesAsync();

        var destCtrl = new PharmacistStockTransfersController(db)
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext { User = Principal(3, "Pharmacist", 1, 20) } }
        };

        var listRes = Assert.IsType<OkObjectResult>(await destCtrl.List("Dispatched"));
        var json = ToJson(listRes.Value);
        Assert.Equal(1, json.GetProperty("total").GetInt32());
        var row = json.GetProperty("items")[0];

        Assert.Equal(JsonValueKind.Number, row.GetProperty("id").ValueKind);
        Assert.Equal(JsonValueKind.Number, row.GetProperty("transferId").ValueKind);
        foreach (var field in new[] { "fromLocation", "toLocation", "medicineName", "batchNumber", "status" })
        {
            var kind = row.GetProperty(field).ValueKind;
            Assert.True(kind == JsonValueKind.String || kind == JsonValueKind.Null,
                $"Expected {field} to be String or Null, got {kind}");
        }

        // Structured 404 error
        var notFound = Assert.IsType<NotFoundObjectResult>(await destCtrl.Accept(123456));
        var errJson = ToJson(notFound.Value);
        Assert.Equal("TRANSFER_NOT_FOUND", errJson.GetProperty("code").GetString());
        Assert.False(string.IsNullOrWhiteSpace(errJson.GetProperty("message").GetString()));

        // Structured 403 error for unassigned pharmacist
        var unassignedCtrl = new PharmacistStockTransfersController(db)
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext { User = Principal(999, "Pharmacist", 1, 20) } }
        };
        var forbidden = Assert.IsType<ObjectResult>(await unassignedCtrl.List());
        Assert.Equal(403, forbidden.StatusCode);
        Assert.Equal("PHARMACIST_BRANCH_REQUIRED", ToJson(forbidden.Value).GetProperty("code").GetString());
    }
}
