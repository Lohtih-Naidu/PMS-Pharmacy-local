using System.Security.Claims;
using System.Text;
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

public class PrescriptionHistoryAndPhotoTests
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

    // Minimal valid 1x1 PNG bytes
    private static byte[] ValidPngBytes() => Convert.FromBase64String(
        "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+aW0cAAAAASUVORK5CYII=");

    private static IFormFile ImageFile(string name, string contentType, byte[] bytes)
    {
        var stream = new MemoryStream(bytes);
        return new FormFile(stream, 0, bytes.Length, "file", name)
        {
            Headers = new HeaderDictionary(),
            ContentType = contentType
        };
    }

    private static ClaimsPrincipal UserPrincipal(int userId, string role, int pharmacyId, int branchId) =>
        new(new ClaimsIdentity(new[]
        {
            new Claim(ClaimTypes.NameIdentifier, userId.ToString()),
            new Claim(ClaimTypes.Name, $"{role}-{userId}"),
            new Claim(ClaimTypes.Role, role),
            new Claim("PharmacyId", pharmacyId.ToString()),
            new Claim("BranchId", branchId.ToString()),
            new Claim("IsPharmacyAssigned", "true")
        }, "TestAuth"));

    private static async Task SeedTwoPharmaciesAsync(AppDbContext db)
    {
        db.Pharmacies.AddRange(
            new PharmacyTenant { Id = 1, Name = "Pirnav Pharmacy", IsActive = true },
            new PharmacyTenant { Id = 2, Name = "Other Pharmacy", IsActive = true });
        db.Branches.AddRange(
            new Branch { Id = 1, PharmacyId = 1, Name = "Kondapur", IsMainBranch = true, IsActive = true },
            new Branch { Id = 2, PharmacyId = 1, Name = "Madhapur", IsMainBranch = false, IsActive = true },
            new Branch { Id = 3, PharmacyId = 2, Name = "Other Branch", IsMainBranch = true, IsActive = true });
        db.PharmacyBranchIdentities.AddRange(
            new PharmacyBranchIdentity { PharmacyId = 1, BranchId = 1, ExistingBranchId = 1 },
            new PharmacyBranchIdentity { PharmacyId = 1, BranchId = 2, ExistingBranchId = 2 },
            new PharmacyBranchIdentity { PharmacyId = 2, BranchId = 1, ExistingBranchId = 3 });

        db.Users.AddRange(
            new User { Id = 10, Name = "Admin P1", Email = "admin1@t.local", Role = "PharmacyAdmin", PharmacyId = 1, BranchId = 1, IsActive = true },
            new User { Id = 20, Name = "Pharm P1 B1", Email = "p1b1@t.local", Role = "Pharmacist", PharmacyId = 1, BranchId = 1, IsActive = true },
            new User { Id = 21, Name = "Pharm P1 B2", Email = "p1b2@t.local", Role = "Pharmacist", PharmacyId = 1, BranchId = 2, IsActive = true },
            new User { Id = 30, Name = "Admin P2", Email = "admin2@t.local", Role = "PharmacyAdmin", PharmacyId = 2, BranchId = 3, IsActive = true });

        foreach (var uid in new[] { 10, 20, 21, 30 })
        {
            db.UserPermissions.AddRange(
                new UserPermission { UserId = uid, Module = "Prescriptions", CanView = true, CanCreate = true, CanEdit = true },
                new UserPermission { UserId = uid, Module = "Medicines", CanView = true },
                new UserPermission { UserId = uid, Module = "Bills", CanView = true, CanEdit = true });
        }

        db.Medicines.AddRange(
            new Medicine { Id = 10, PharmacyId = 1, BranchId = 1, MedicineCode = "M1", Name = "Paracetamol", Strength = "500 mg", SellingPrice = 5m, IsActive = true, StockQuantity = 50 },
            new Medicine { Id = 11, PharmacyId = 1, BranchId = 1, MedicineCode = "M2", Name = "Amoxicillin", Strength = "250 mg", SellingPrice = 12m, IsActive = true, StockQuantity = 30 });

        await db.SaveChangesAsync();
    }

    private static (PharmacyPrescriptionWizardController Wizard, PharmacyEvidenceUploadController Evidence, PharmacyController Pharmacy)
        BuildControllers(AppDbContext db, ClaimsPrincipal user)
    {
        var checker = new PharmacyPermissionChecker(db);
        var access = new PharmacyWorkflowAccess(db, checker);
        var evidenceSvc = new PharmacyEvidenceService(db);
        var pharmSvc = new PharmacyService(db, null!, NullLogger<PharmacyService>.Instance);

        var ctx = new ControllerContext { HttpContext = new DefaultHttpContext { User = user } };
        return (
            new PharmacyPrescriptionWizardController(db, access) { ControllerContext = ctx },
            new PharmacyEvidenceUploadController(db, access, evidenceSvc) { ControllerContext = ctx },
            new PharmacyController(pharmSvc, db, checker, new SubscriptionEntitlementService(db)) { ControllerContext = ctx }
        );
    }

    [Fact]
    public async Task SavePrescription_WithPhoto_AndMultipleMedicines_ReturnsCompleteDetails_AndStreamsPhoto()
    {
        await using var db = CreateDb(nameof(SavePrescription_WithPhoto_AndMultipleMedicines_ReturnsCompleteDetails_AndStreamsPhoto));
        await SeedTwoPharmaciesAsync(db);

        var (wizard, evidence, pharmacy) = BuildControllers(db, UserPrincipal(20, "Pharmacist", 1, 1));

        var createRes = Assert.IsType<ObjectResult>(await wizard.CreateDraft(new PrescriptionWizardDto
        {
            BranchId = 1,
            PatientName = "Kiran Kumar",
            PhoneNumber = "9876543210",
            Age = 32,
            Gender = "Male",
            DoctorName = "Dr. Sharma",
            PrescriptionDate = new DateTime(2026, 12, 30),
            Medicines = new List<WizardLineDto>
            {
                new() { MedicineId = 10, Morning = 1, Afternoon = 0, Evening = 1, DurationDays = 5, Instructions = "After meals" },
                new() { MedicineId = 11, Morning = 0, Afternoon = 0, Evening = 0, DurationDays = 1, Quantity = 3, Instructions = "Once daily" }
            }
        }));
        Assert.Equal(201, createRes.StatusCode);
        var draftId = ToJson(createRes.Value).GetProperty("data").GetProperty("draftId").GetInt32();

        var uploadRes = Assert.IsType<ObjectResult>(await evidence.DraftPhoto(draftId, ImageFile("rx.png", "image/png", ValidPngBytes())));
        Assert.Equal(201, uploadRes.StatusCode);

        var submitRes = Assert.IsType<ObjectResult>(await wizard.Submit(draftId));
        Assert.Equal(201, submitRes.StatusCode);
        var rxId = ToJson(submitRes.Value).GetProperty("data").GetProperty("prescriptionId").GetInt32();

        // Details via GET /api/pharmacy/prescriptions/{id}
        var getRes = Assert.IsType<OkObjectResult>(await pharmacy.GetPrescription(rxId));
        var getJson = ToJson(getRes.Value);
        Assert.Equal(rxId, getJson.GetProperty("prescriptionId").GetInt32());
        Assert.Equal("Pirnav Pharmacy", getJson.GetProperty("pharmacyName").GetString());
        Assert.Equal("Kondapur", getJson.GetProperty("branchName").GetString());
        Assert.Equal("Kiran Kumar", getJson.GetProperty("patient").GetProperty("name").GetString());
        Assert.Equal("9876543210", getJson.GetProperty("patient").GetProperty("phone").GetString());
        Assert.Equal("Dr. Sharma", getJson.GetProperty("doctorName").GetString());
        Assert.Equal($"/api/pharmacy/prescriptions/{rxId}/photo", getJson.GetProperty("photoUrl").GetString());

        var meds = getJson.GetProperty("medicines");
        Assert.Equal(2, meds.GetArrayLength());
        Assert.Equal("Paracetamol", meds[0].GetProperty("medicineName").GetString());
        Assert.Equal("500 mg", meds[0].GetProperty("strength").GetString());
        Assert.Equal(10, meds[0].GetProperty("quantity").GetInt32());
        Assert.Equal("Amoxicillin", meds[1].GetProperty("medicineName").GetString());
        Assert.Equal(3, meds[1].GetProperty("quantity").GetInt32());

        // Details via GET /api/pharmacy/dispensing/prescriptions/{id}/details
        var wizDetailsRes = Assert.IsType<OkObjectResult>(await wizard.PrescriptionDetails(rxId));
        var wizData = ToJson(wizDetailsRes.Value).GetProperty("data");
        Assert.Equal($"/api/pharmacy/prescriptions/{rxId}/photo", wizData.GetProperty("photoUrl").GetString());
        Assert.Equal("Kondapur", wizData.GetProperty("branchName").GetString());

        // Stream photo via GET /api/pharmacy/prescriptions/{id}/photo
        var photoRes = Assert.IsType<FileContentResult>(await evidence.GetPrescriptionPhoto(rxId));
        Assert.Equal("image/png", photoRes.ContentType);
        Assert.NotEmpty(photoRes.FileContents);
    }

    [Fact]
    public async Task CrossBranch_And_CrossPharmacy_Access_IsBlocked()
    {
        await using var db = CreateDb(nameof(CrossBranch_And_CrossPharmacy_Access_IsBlocked));
        await SeedTwoPharmaciesAsync(db);

        var (wizard1, evidence1, _) = BuildControllers(db, UserPrincipal(20, "Pharmacist", 1, 1));
        var createRes = Assert.IsType<ObjectResult>(await wizard1.CreateDraft(new PrescriptionWizardDto
        {
            BranchId = 1,
            PatientName = "Branch1 Patient",
            PhoneNumber = "9000000001",
            Medicines = new List<WizardLineDto> { new() { MedicineId = 10, Quantity = 2 } }
        }));
        var draftId = ToJson(createRes.Value).GetProperty("data").GetProperty("draftId").GetInt32();
        await evidence1.DraftPhoto(draftId, ImageFile("rx.png", "image/png", ValidPngBytes()));
        var submitRes = Assert.IsType<ObjectResult>(await wizard1.Submit(draftId));
        var rxId = ToJson(submitRes.Value).GetProperty("data").GetProperty("prescriptionId").GetInt32();

        // Pharmacist in Branch 2 cannot open Branch 1 prescription or photo
        var (_, evidenceB2, pharmacyB2) = BuildControllers(db, UserPrincipal(21, "Pharmacist", 1, 2));
        Assert.IsType<NotFoundObjectResult>(await pharmacyB2.GetPrescription(rxId));
        Assert.IsType<ForbidResult>(await evidenceB2.GetPrescriptionPhoto(rxId));

        // Pharmacy Admin in Pharmacy 2 cannot open Pharmacy 1 prescription or photo
        var (_, evidenceP2, pharmacyP2) = BuildControllers(db, UserPrincipal(30, "PharmacyAdmin", 2, 3));
        Assert.IsType<NotFoundObjectResult>(await pharmacyP2.GetPrescription(rxId));
        Assert.IsType<ForbidResult>(await evidenceP2.GetPrescriptionPhoto(rxId));
    }

    [Fact]
    public async Task UnsupportedAndOversizedPhotos_AreRejected_And_NoPhotoPrescriptionRemainsViewable()
    {
        await using var db = CreateDb(nameof(UnsupportedAndOversizedPhotos_AreRejected_And_NoPhotoPrescriptionRemainsViewable));
        await SeedTwoPharmaciesAsync(db);

        var (wizard, evidence, pharmacy) = BuildControllers(db, UserPrincipal(20, "Pharmacist", 1, 1));
        var createRes = Assert.IsType<ObjectResult>(await wizard.CreateDraft(new PrescriptionWizardDto
        {
            BranchId = 1,
            PatientName = "No Photo Patient",
            PhoneNumber = "9000000002",
            Medicines = new List<WizardLineDto> { new() { MedicineId = 10, Quantity = 1 } }
        }));
        var draftId = ToJson(createRes.Value).GetProperty("data").GetProperty("draftId").GetInt32();
        var submitRes = Assert.IsType<ObjectResult>(await wizard.Submit(draftId));
        var rxId = ToJson(submitRes.Value).GetProperty("data").GetProperty("prescriptionId").GetInt32();

        // Unsupported MIME / corrupt bytes -> 415
        var badTypeRes = Assert.IsType<ObjectResult>(await evidence.PrescriptionPhoto(rxId, ImageFile("bad.txt", "text/plain", Encoding.UTF8.GetBytes("not an image"))));
        Assert.Equal(415, badTypeRes.StatusCode);

        // Oversized (> 10 MB) -> 413
        var bigBytes = new byte[PharmacyEvidenceService.MaxImageBytes + 1];
        var bigRes = Assert.IsType<ObjectResult>(await evidence.PrescriptionPhoto(rxId, ImageFile("big.png", "image/png", bigBytes)));
        Assert.Equal(413, bigRes.StatusCode);

        // Prescription without photo remains viewable, and GET photo returns 404
        var getRes = Assert.IsType<OkObjectResult>(await pharmacy.GetPrescription(rxId));
        Assert.Equal(JsonValueKind.Null, ToJson(getRes.Value).GetProperty("photoUrl").ValueKind);
        Assert.IsType<NotFoundObjectResult>(await evidence.GetPrescriptionPhoto(rxId));
    }

    [Fact]
    public async Task PrescriptionsList_SupportsPaginationSearchAndDateFilter()
    {
        await using var db = CreateDb(nameof(PrescriptionsList_SupportsPaginationSearchAndDateFilter));
        await SeedTwoPharmaciesAsync(db);

        var (wizard, _, pharmacy) = BuildControllers(db, UserPrincipal(20, "Pharmacist", 1, 1));
        for (int i = 1; i <= 3; i++)
        {
            var d = Assert.IsType<ObjectResult>(await wizard.CreateDraft(new PrescriptionWizardDto
            {
                BranchId = 1,
                PatientName = $"Patient {i}",
                PhoneNumber = $"980000000{i}",
                PrescriptionDate = new DateTime(2026, 12, 20 + i),
                Medicines = new List<WizardLineDto> { new() { MedicineId = 10, Quantity = i } }
            }));
            var did = ToJson(d.Value).GetProperty("data").GetProperty("draftId").GetInt32();
            await wizard.Submit(did);
        }

        var pageRes = Assert.IsType<OkObjectResult>(await pharmacy.Prescriptions(null, null, page: 1, pageSize: 2));
        var pageJson = ToJson(pageRes.Value);
        Assert.Equal(2, pageJson.GetProperty("items").GetArrayLength());
        Assert.Equal(3, pageJson.GetProperty("pagination").GetProperty("totalItems").GetInt32());
        Assert.True(pageJson.GetProperty("pagination").GetProperty("hasMore").GetBoolean());

        var searchRes = Assert.IsType<OkObjectResult>(await pharmacy.Prescriptions(null, "9800000002", fromDate: new DateTime(2026, 12, 22), toDate: new DateTime(2026, 12, 22)));
        var searchJson = ToJson(searchRes.Value);
        Assert.Equal(1, searchJson.GetProperty("items").GetArrayLength());
        Assert.Equal("Patient 2", searchJson.GetProperty("items")[0].GetProperty("patientName").GetString());
    }
}
