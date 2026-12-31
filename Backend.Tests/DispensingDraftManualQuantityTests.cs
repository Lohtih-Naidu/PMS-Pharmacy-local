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
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Backend.Tests;

public class DispensingDraftManualQuantityTests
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

    private static ClaimsPrincipal PharmacistPrincipal(int userId, int pharmacyId, int branchId) =>
        new(new ClaimsIdentity(new[]
        {
            new Claim(ClaimTypes.NameIdentifier, userId.ToString()),
            new Claim(ClaimTypes.Name, "Test Pharmacist"),
            new Claim(ClaimTypes.Role, "Pharmacist"),
            new Claim("PharmacyId", pharmacyId.ToString()),
            new Claim("BranchId", branchId.ToString()),
            new Claim("IsPharmacyAssigned", "true")
        }, "TestAuth"));

    private static async Task<(PharmacyPrescriptionWizardController Wizard, PharmacyController Pharmacy)> CreateControllersAsync(AppDbContext db)
    {
        db.Pharmacies.Add(new PharmacyTenant { Id = 1, Name = "Test Pharmacy", IsActive = true });
        db.Branches.Add(new Branch { Id = 1, PharmacyId = 1, Name = "Main Branch", IsMainBranch = true, IsActive = true });
        db.PharmacyBranchIdentities.Add(new PharmacyBranchIdentity { PharmacyId = 1, BranchId = 1, ExistingBranchId = 1 });

        db.Users.Add(new User
        {
            Id = 20,
            Name = "Test Pharmacist",
            Email = "pharm@test.local",
            Role = "Pharmacist",
            PharmacyId = 1,
            BranchId = 1,
            IsActive = true
        });
        db.UserPermissions.AddRange(
            new UserPermission { UserId = 20, Module = "Prescriptions", CanView = true, CanCreate = true, CanEdit = true },
            new UserPermission { UserId = 20, Module = "Dispensing", CanView = true, CanCreate = true, CanEdit = true },
            new UserPermission { UserId = 20, Module = "Medicines", CanView = true });

        db.Medicines.Add(new Medicine
        {
            Id = 50,
            PharmacyId = 1,
            BranchId = 1,
            MedicineCode = "MED-50",
            Name = "Paracetamol 500mg",
            GenericName = "Paracetamol",
            BrandName = "Dolo",
            Category = "Analgesic",
            DosageForm = "Tablet",
            Strength = "500mg",
            Manufacturer = "Micro Labs",
            PackSize = "1x15",
            SellingPrice = 10m,
            IsActive = true,
            StockQuantity = 65
        });

        db.Inventories.Add(new Inventory
        {
            Id = 100,
            PharmacyId = 1,
            BranchId = 1,
            MedicineId = 50,
            CurrentStock = 65,
            AvailableStock = 65,
            ReorderLevel = 5
        });

        db.MedicineBatches.Add(new MedicineBatch
        {
            Id = 200,
            InventoryId = 100,
            BatchNumber = "BAT-50",
            ManufactureDate = DateTime.UtcNow.AddMonths(-2),
            ExpiryDate = DateTime.UtcNow.AddYears(1),
            QuantityReceived = 65,
            RemainingQuantity = 65,
            PurchasePrice = 5m,
            SellingPrice = 10m,
            GST = 0m
        });

        await db.SaveChangesAsync();

        var principal = PharmacistPrincipal(20, 1, 1);
        var checker = new PharmacyPermissionChecker(db);
        var access = new PharmacyWorkflowAccess(db, checker);
        var wizard = new PharmacyPrescriptionWizardController(db, access)
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext { User = principal } }
        };

        var pharmacyService = new PharmacyService(db, null!, NullLogger<PharmacyService>.Instance);
        var pharmacy = new PharmacyController(pharmacyService, db, checker, new SubscriptionEntitlementService(db))
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext { User = principal } }
        };

        return (wizard, pharmacy);
    }

    private static PrescriptionWizardDto MakeDto(int morning, int afternoon, int evening, int durationDays, int? quantity) =>
        new()
        {
            BranchId = 1,
            PatientName = "Test Patient",
            PhoneNumber = "9999999999",
            Age = 30,
            Gender = "Male",
            Medicines = new List<WizardLineDto>
            {
                new()
                {
                    MedicineId = 50,
                    Morning = morning,
                    Afternoon = afternoon,
                    Evening = evening,
                    DurationDays = durationDays,
                    Quantity = quantity,
                    Instructions = ""
                }
            }
        };

    [Fact]
    public async Task CreateDraft_WithDirectQuantity3_AndZeroDoses_Succeeds_AndSavesQuantity3()
    {
        await using var db = CreateDb(nameof(CreateDraft_WithDirectQuantity3_AndZeroDoses_Succeeds_AndSavesQuantity3));
        var (wizard, _) = await CreateControllersAsync(db);

        var res = Assert.IsType<ObjectResult>(await wizard.CreateDraft(MakeDto(0, 0, 0, 1, 3)));
        Assert.Equal(201, res.StatusCode);

        var json = ToJson(res.Value);
        Assert.Equal(3, json.GetProperty("data").GetProperty("totalQuantity").GetInt32());

        var line = await db.PharmacyPrescriptionDraftLines.SingleAsync();
        Assert.Equal(3, line.Quantity);
        Assert.Equal(0, line.MorningUnits);
        Assert.Equal(0, line.AfternoonUnits);
        Assert.Equal(0, line.EveningUnits);
    }

    [Theory]
    [InlineData(null)]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(100001)]
    public async Task CreateDraft_WithInvalidQuantity_Returns400(int? invalidQty)
    {
        await using var db = CreateDb($"{nameof(CreateDraft_WithInvalidQuantity_Returns400)}_{invalidQty}");
        var (wizard, _) = await CreateControllersAsync(db);

        var res = Assert.IsType<BadRequestObjectResult>(await wizard.CreateDraft(MakeDto(0, 0, 0, 1, invalidQty)));
        Assert.Equal("Quantity must be between 1 and 100000.", ToJson(res.Value).GetProperty("message").GetString());
    }

    [Fact]
    public async Task CreateDraft_WithDosageScheduleAndNullQuantity_ComputesCalculatedQuantity()
    {
        await using var db = CreateDb(nameof(CreateDraft_WithDosageScheduleAndNullQuantity_ComputesCalculatedQuantity));
        var (wizard, _) = await CreateControllersAsync(db);

        var res = Assert.IsType<ObjectResult>(await wizard.CreateDraft(MakeDto(1, 0, 1, 2, null)));
        Assert.Equal(201, res.StatusCode);
        Assert.Equal(4, ToJson(res.Value).GetProperty("data").GetProperty("totalQuantity").GetInt32());
    }

    [Fact]
    public async Task UpdateDraft_WithDirectQuantity5_AndZeroDoses_UpdatesQuantityTo5()
    {
        await using var db = CreateDb(nameof(UpdateDraft_WithDirectQuantity5_AndZeroDoses_UpdatesQuantityTo5));
        var (wizard, _) = await CreateControllersAsync(db);

        var createRes = Assert.IsType<ObjectResult>(await wizard.CreateDraft(MakeDto(0, 0, 0, 1, 3)));
        var draftId = ToJson(createRes.Value).GetProperty("data").GetProperty("draftId").GetInt32();

        var updateRes = Assert.IsType<OkObjectResult>(await wizard.UpdateDraft(draftId, MakeDto(0, 0, 0, 1, 5)));
        Assert.Equal(5, ToJson(updateRes.Value).GetProperty("data").GetProperty("totalQuantity").GetInt32());

        var line = await db.PharmacyPrescriptionDraftLines.SingleAsync(x => x.DraftId == draftId);
        Assert.Equal(5, line.Quantity);
    }

    [Fact]
    public async Task Dispense_Quantity3From65_DeductsTo62_AndQuantity66Returns409()
    {
        await using var db = CreateDb(nameof(Dispense_Quantity3From65_DeductsTo62_AndQuantity66Returns409));
        var (wizard, pharmacy) = await CreateControllersAsync(db);

        // Submit draft with direct quantity 3 (Dosage = "0-0-0")
        var createRes = Assert.IsType<ObjectResult>(await wizard.CreateDraft(MakeDto(0, 0, 0, 1, 3)));
        var draftId = ToJson(createRes.Value).GetProperty("data").GetProperty("draftId").GetInt32();

        var submitRes = Assert.IsType<ObjectResult>(await wizard.Submit(draftId));
        Assert.Equal(201, submitRes.StatusCode);
        var prescriptionId = ToJson(submitRes.Value).GetProperty("data").GetProperty("prescriptionId").GetInt32();

        var rxItem = await db.PrescriptionItems.SingleAsync(x => x.PrescriptionId == prescriptionId);
        Assert.Equal("0-0-0", rxItem.Dosage);
        Assert.Equal(3, rxItem.Quantity);

        // Dispense 3 -> remaining stock 62
        var dispenseRes = Assert.IsType<OkObjectResult>(await pharmacy.Dispense(new DispensePrescriptionDto
        {
            PrescriptionId = prescriptionId,
            Medicines = new List<DispenseMedicineDto>
            {
                new() { PrescriptionItemId = rxItem.Id, Quantity = 3 }
            }
        }));
        var dispenseJson = ToJson(dispenseRes.Value);
        Assert.True(dispenseJson.GetProperty("success").GetBoolean());
        Assert.Equal(62, dispenseJson.GetProperty("remainingStock").GetInt32());

        var inv = await db.Inventories.SingleAsync(x => x.MedicineId == 50);
        Assert.Equal(62, inv.AvailableStock);
        Assert.Equal(62, inv.CurrentStock);

        // Create second prescription for 66 units (exceeds remaining 62 / original 65) -> 409 Conflict
        var patientId = await db.Patients.Select(p => p.Id).FirstAsync();
        var rx2 = new Prescription
        {
            PharmacyId = 1,
            BranchId = 1,
            PatientId = patientId,
            PrescriptionDate = DateTime.UtcNow,
            Status = "Completed",
            Medicines = new List<PrescriptionItem>
            {
                new()
                {
                    MedicineId = 50,
                    Quantity = 66,
                    Dosage = "0-0-0",
                    Status = "Pending"
                }
            }
        };
        db.Prescriptions.Add(rx2);
        await db.SaveChangesAsync();

        var overRes = Assert.IsType<ObjectResult>(await pharmacy.Dispense(new DispensePrescriptionDto
        {
            PrescriptionId = rx2.Id,
            Medicines = new List<DispenseMedicineDto>
            {
                new() { PrescriptionItemId = rx2.Medicines.First().Id, Quantity = 66 }
            }
        }));
        Assert.Equal(409, overRes.StatusCode);
        Assert.Equal("INSUFFICIENT_AVAILABLE_STOCK", ToJson(overRes.Value).GetProperty("code").GetString());
    }
}
