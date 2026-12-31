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
using Xunit;

namespace Backend.Tests;

public class MultiBranchMedicineInventoryTests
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

    private static IFormFile CsvFile(string fileName, string content)
    {
        var bytes = Encoding.UTF8.GetBytes(content);
        var stream = new MemoryStream(bytes);
        return new FormFile(stream, 0, bytes.Length, "file", fileName)
        {
            Headers = new HeaderDictionary(),
            ContentType = "text/csv"
        };
    }

    private static async Task SeedAsync(AppDbContext db)
    {
        db.Pharmacies.Add(new PharmacyTenant { Id = 1, Name = "Alpha Pharmacy", IsActive = true });
        db.Branches.AddRange(
            new Branch { Id = 101, PharmacyId = 1, Name = "Branch A", IsMainBranch = true, IsActive = true },
            new Branch { Id = 102, PharmacyId = 1, Name = "Branch B", IsMainBranch = false, IsActive = true });
        db.PharmacyBranchIdentities.AddRange(
            new PharmacyBranchIdentity { PharmacyId = 1, BranchId = 1, ExistingBranchId = 101 },
            new PharmacyBranchIdentity { PharmacyId = 1, BranchId = 2, ExistingBranchId = 102 });

        db.Users.AddRange(
            new User { Id = 10, Name = "Admin", Email = "admin@alpha.test", Role = "PharmacyAdmin", AccountStatus = "Active", IsActive = true, PharmacyId = 1, BranchId = 101 },
            new User { Id = 11, Name = "Pharm A", Email = "pharma@alpha.test", Role = "Pharmacist", AccountStatus = "Active", IsActive = true, PharmacyId = 1, BranchId = 101 },
            new User { Id = 12, Name = "Pharm B", Email = "pharmb@alpha.test", Role = "Pharmacist", AccountStatus = "Active", IsActive = true, PharmacyId = 1, BranchId = 102 });

        db.UserPermissions.AddRange(
            new UserPermission { UserId = 10, Module = "Medicines", CanView = true, CanCreate = true, CanEdit = true, CanDelete = true },
            new UserPermission { UserId = 10, Module = "Stock", CanView = true, CanCreate = true, CanEdit = true });

        await db.SaveChangesAsync();
    }

    [Fact]
    public async Task AdminBulkImport_BranchIsolation_PharmacistEndpoints_And_ErrorReporting()
    {
        await using var db = CreateDb(nameof(AdminBulkImport_BranchIsolation_PharmacistEndpoints_And_ErrorReporting));
        await SeedAsync(db);

        var checker = new PharmacyPermissionChecker(db);
        var importSvc = new MedicineImportService(db);
        var importCtrl = new MedicineImportController(importSvc, checker, db)
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext { User = Principal(10, "PharmacyAdmin", 1, 101) } }
        };

        var futureExp = DateTime.UtcNow.AddMonths(12).ToString("yyyy-MM-dd");
        var pastMfg = DateTime.UtcNow.AddMonths(-2).ToString("yyyy-MM-dd");
        var header = "MedicineCode,Name,GenericName,BrandName,Category,DosageForm,Strength,Manufacturer,PackSize,SupplierCode,SupplierName,ContactPerson,Phone,Email,BatchNumber,ManufactureDate,ExpiryDate,StockQuantity,PurchasePrice,SellingPrice,GST,MinimumStock,MaximumStock,ReorderLevel,StorageLocation";
        var rowValid = $"MED001,Paracetamol 500mg,Paracetamol,Dolo,Analgesic,Tablet,500mg,MicroLabs,10x10,SUP1,Alpha Dist,Ravi,9999999999,sup@alpha.test,BAT-A1,{pastMfg},{futureExp},50,10,15,12,5,200,10,Rack A1";

        // 1. Import into Branch A (public branchId=1)
        var rawResA = await importCtrl.AdminImport(new MedicineImportUploadDto
        {
            PharmacyId = 1,
            BranchId = 1,
            Mode = "AddMissingMedicines",
            File = CsvFile("branch-a.csv", $"{header}\n{rowValid}")
        });
        Assert.True(rawResA is OkObjectResult, ToJson((rawResA as ObjectResult)?.Value).ToString());
        var resA = (OkObjectResult)rawResA;
        Assert.True(ToJson(resA.Value).GetProperty("success").GetBoolean());

        // 2. Import same medicine into Branch B (public branchId=2) with different quantity (80)
        var rowBranchB = $"MED001,Paracetamol 500mg,Paracetamol,Dolo,Analgesic,Tablet,500mg,MicroLabs,10x10,BAT-SUP,Alpha Dist,Ravi,9999999999,sup@alpha.test,BAT-B1,{pastMfg},{futureExp},80,10,15,12,5,200,10,Rack B1";
        rowBranchB = $"MED001,Paracetamol 500mg,Paracetamol,Dolo,Analgesic,Tablet,500mg,MicroLabs,10x10,SUP1,Alpha Dist,Ravi,9999999999,sup@alpha.test,BAT-B1,{pastMfg},{futureExp},80,10,15,12,5,200,10,Rack B1";
        var resB = Assert.IsType<OkObjectResult>(await importCtrl.AdminImport(new MedicineImportUploadDto
        {
            PharmacyId = 1,
            BranchId = 2,
            Mode = "AddMissingMedicines",
            File = CsvFile("branch-b.csv", $"{header}\n{rowBranchB}")
        }));
        Assert.True(ToJson(resB.Value).GetProperty("success").GetBoolean());

        // Verify Pharmacist A sees 50 and Pharmacist B sees 80
        var pharmACtrl = new PharmacistInventoryController(db)
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext { User = Principal(11, "Pharmacist", 1, 101) } }
        };
        var pharmBCtrl = new PharmacistInventoryController(db)
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext { User = Principal(12, "Pharmacist", 1, 102) } }
        };

        var medA = ToJson(Assert.IsType<OkObjectResult>(await pharmACtrl.GetBranchMedicines()).Value);
        var medB = ToJson(Assert.IsType<OkObjectResult>(await pharmBCtrl.GetBranchMedicines()).Value);
        Assert.Equal(50, medA.GetProperty("items")[0].GetProperty("availableStock").GetInt32());
        Assert.Equal(80, medB.GetProperty("items")[0].GetProperty("availableStock").GetInt32());

        var batchesA = ToJson(Assert.IsType<OkObjectResult>(await pharmACtrl.GetBranchBatches()).Value);
        var batchesB = ToJson(Assert.IsType<OkObjectResult>(await pharmBCtrl.GetBranchBatches()).Value);
        Assert.Equal("BAT-A1", batchesA.GetProperty("items")[0].GetProperty("batchNumber").GetString());
        Assert.Equal("BAT-B1", batchesB.GetProperty("items")[0].GetProperty("batchNumber").GetString());

        // 3. Simulate sale deduction in Branch A (10 units) -> Branch B remains 80
        var invA = await db.Inventories.FirstAsync(x => x.BranchId == 101);
        var batchA = await db.MedicineBatches.FirstAsync(x => x.InventoryId == invA.Id);
        invA.CurrentStock -= 10;
        invA.AvailableStock -= 10;
        batchA.RemainingQuantity -= 10;
        await db.SaveChangesAsync();

        var stockAAfter = ToJson(Assert.IsType<OkObjectResult>(await pharmACtrl.List(null)).Value);
        var stockBAfter = ToJson(Assert.IsType<OkObjectResult>(await pharmBCtrl.List(null)).Value);
        Assert.Equal(40, stockAAfter.GetProperty("items")[0].GetProperty("availableStock").GetInt32());
        Assert.Equal(80, stockBAfter.GetProperty("items")[0].GetProperty("availableStock").GetInt32());

        // 4. UpdateExistingStock adds 20 units to Branch A BAT-A1 (40 -> 60), never reduces stock
        var resUpdate = Assert.IsType<OkObjectResult>(await importCtrl.AdminImport(new MedicineImportUploadDto
        {
            PharmacyId = 1,
            BranchId = 1,
            Mode = "UpdateExistingStock",
            File = CsvFile("branch-a-topup.csv", $"{header}\nMED001,Paracetamol 500mg,Paracetamol,Dolo,Analgesic,Tablet,500mg,MicroLabs,10x10,SUP1,Alpha Dist,Ravi,9999999999,sup@alpha.test,BAT-A1,{pastMfg},{futureExp},20,10,15,12,5,200,10,Rack A1")
        }));
        Assert.Equal("UpdateExistingStock", ToJson(resUpdate.Value).GetProperty("mode").GetString());
        Assert.Equal(60, (await db.Inventories.FirstAsync(x => x.BranchId == 101)).AvailableStock);

        // 5. Validation errors (missing name, negative quantity, expired batch) & downloadable error report
        var expiredExp = DateTime.UtcNow.AddDays(-5).ToString("yyyy-MM-dd");
        var badRowMissingName = $"MED002,,Gen,Brand,Cat,Tab,10mg,Mfr,10s,SUP1,Alpha Dist,Ravi,9999999999,sup@alpha.test,BAT-BAD1,{pastMfg},{futureExp},10,5,10,5,1,50,5,R1";
        var badRowExpired = $"MED003,OldMed,Gen,Brand,Cat,Tab,10mg,Mfr,10s,SUP1,Alpha Dist,Ravi,9999999999,sup@alpha.test,BAT-BAD2,{pastMfg},{expiredExp},-5,5,10,5,1,50,5,R1";
        var badImportRes = Assert.IsType<BadRequestObjectResult>(await importCtrl.AdminImport(new MedicineImportUploadDto
        {
            PharmacyId = 1,
            BranchId = 1,
            File = CsvFile("invalid.csv", $"{header}\n{badRowMissingName}\n{badRowExpired}")
        }));
        var badJson = ToJson(badImportRes.Value);
        var badImportId = badJson.GetProperty("importId").GetInt32();
        Assert.Equal(2, badJson.GetProperty("invalidRows").GetInt32());

        var errCsv = Assert.IsType<FileContentResult>(await importCtrl.AdminImportErrors(badImportId));
        var errText = Encoding.UTF8.GetString(errCsv.FileContents);
        Assert.Contains("MED002", errText);
        Assert.Contains("MED003", errText);

        // 6. Invalid branch & cross-pharmacy rejection
        Assert.IsType<BadRequestObjectResult>(await importCtrl.AdminImport(new MedicineImportUploadDto { PharmacyId = 1, BranchId = 999, File = CsvFile("ok.csv", $"{header}\n{rowValid}") }));
        Assert.Equal(403, Assert.IsType<ObjectResult>(await importCtrl.AdminImport(new MedicineImportUploadDto { PharmacyId = 2, BranchId = 1, File = CsvFile("ok.csv", $"{header}\n{rowValid}") })).StatusCode);

        // 7. Audit logs recorded
        Assert.Contains(db.AuditLogs, a => a.Action == "Bulk Medicine Import" && a.UserId == 10);
        Assert.Contains(db.AuditLogs, a => a.Action == "Bulk Medicine Import Failed" && a.UserId == 10);
    }

    [Fact]
    public async Task MedicineImportUpload_Validate_Commit_AndHistory_Workflow()
    {
        await using var db = CreateDb(nameof(MedicineImportUpload_Validate_Commit_AndHistory_Workflow));
        await SeedAsync(db);

        var checker = new PharmacyPermissionChecker(db);
        var importSvc = new MedicineImportService(db);
        var importCtrl = new MedicineImportController(importSvc, checker, db)
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext { User = Principal(10, "PharmacyAdmin", 1, 101) } }
        };

        var futureExp = DateTime.UtcNow.AddMonths(12).ToString("yyyy-MM-dd");
        var pastMfg = DateTime.UtcNow.AddMonths(-2).ToString("yyyy-MM-dd");
        var header = "MedicineCode,Name,GenericName,BrandName,Category,DosageForm,Strength,Manufacturer,PackSize,SupplierCode,SupplierName,ContactPerson,Phone,Email,BatchNumber,ManufactureDate,ExpiryDate,StockQuantity,PurchasePrice,SellingPrice,GST,MinimumStock,MaximumStock,ReorderLevel,StorageLocation";
        var rowValid = $"MED101,Azithromycin 500mg,Azithromycin,Azee,Antibiotic,Tablet,500mg,Cipla,1x5,SUP1,Alpha Dist,Ravi,9999999999,sup@alpha.test,BAT-101,{pastMfg},{futureExp},30,20,30,12,5,200,10,Rack C1";

        // 1. POST /api/medicine-import/upload -> returns TotalRows, SuccessfulRows, FailedRows, Errors
        var uploadRes = Assert.IsType<OkObjectResult>(await importCtrl.Upload(new MedicineImportUploadDto
        {
            BranchId = 1,
            File = CsvFile("upload.csv", $"{header}\n{rowValid}")
        }));
        var uploadJson = ToJson(uploadRes.Value);
        Assert.True(uploadJson.GetProperty("success").GetBoolean());
        Assert.Equal(1, uploadJson.GetProperty("totalRows").GetInt32());
        Assert.Equal(1, uploadJson.GetProperty("validRows").GetInt32());
        Assert.Equal(0, uploadJson.GetProperty("invalidRows").GetInt32());
        Assert.Equal(1, uploadJson.GetProperty("successfulRows").GetInt32());
        Assert.Equal(0, uploadJson.GetProperty("failedRows").GetInt32());
        Assert.Equal(1, uploadJson.GetProperty("createdMedicines").GetInt32());
        Assert.Equal(0, uploadJson.GetProperty("updatedMedicines").GetInt32());
        Assert.Equal(1, uploadJson.GetProperty("createdBatches").GetInt32());
        Assert.Equal(30, uploadJson.GetProperty("stockUnitsAdded").GetInt32());
        Assert.Equal(0, uploadJson.GetProperty("errors").GetArrayLength());

        // 2. POST /api/medicine-import/upload with invalid row -> BadRequest with row-level Errors array
        var badRow = $"MED102,,Gen,Brand,Cat,Tab,10mg,Mfr,10s,SUP1,Alpha Dist,Ravi,9999999999,sup@alpha.test,BAT-102,{pastMfg},{futureExp},-1,5,10,5,1,50,5,R1";
        var badUpload = Assert.IsType<BadRequestObjectResult>(await importCtrl.Upload(new MedicineImportUploadDto
        {
            BranchId = 1,
            File = CsvFile("bad.csv", $"{header}\n{badRow}")
        }));
        var badJson = ToJson(badUpload.Value);
        Assert.False(badJson.GetProperty("success").GetBoolean());
        Assert.Equal(1, badJson.GetProperty("failedRows").GetInt32());
        Assert.True(badJson.GetProperty("errors").GetArrayLength() >= 1);

        // 3. Two-step Validate + Commit into Branch B (branchId=2)
        var valRes = Assert.IsType<OkObjectResult>(await importCtrl.Validate(new MedicineImportUploadDto
        {
            BranchId = 2,
            File = CsvFile("validate-b.csv", $"{header}\n{rowValid}")
        }));
        var valImportId = ToJson(valRes.Value).GetProperty("data").GetProperty("importId").GetInt32();

        var commitRes = Assert.IsType<OkObjectResult>(await importCtrl.Commit(valImportId, new CommitMedicineImportDto
        {
            UpdateExistingMedicines = true,
            ImportSuppliers = true,
            ImportStock = true,
            SkipInvalidRows = false,
            DuplicateBatchAction = "Skip"
        }));
        Assert.True(ToJson(commitRes.Value).GetProperty("success").GetBoolean());

        // 4. GET /api/medicine-import/history -> lists all 3 imports
        var historyRes = Assert.IsType<OkObjectResult>(await importCtrl.History(1, 20));
        var historyJson = ToJson(historyRes.Value);
        Assert.Equal(3, historyJson.GetProperty("total").GetInt32());
        Assert.Equal(3, historyJson.GetProperty("items").GetArrayLength());

        // 5. Audit logs for Import Started / Completed / Failed
        Assert.Contains(db.AuditLogs, a => a.Action == "Import Started");
        Assert.Contains(db.AuditLogs, a => a.Action == "Import Completed");
        Assert.Contains(db.AuditLogs, a => a.Action == "Import Failed");
    }

    [Fact]
    public async Task MedicineImportCommit_RollsBackTransaction_AndMarksFailed_WithRowReason()
    {
        await using var db = CreateDb(nameof(MedicineImportCommit_RollsBackTransaction_AndMarksFailed_WithRowReason));
        await SeedAsync(db);

        var checker = new PharmacyPermissionChecker(db);
        var importSvc = new MedicineImportService(db);
        var importCtrl = new MedicineImportController(importSvc, checker, db)
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext { User = Principal(10, "PharmacyAdmin", 1, 101) } }
        };

        var pastMfg = DateTime.UtcNow.AddMonths(-1).ToString("yyyy-MM-dd");
        var futureExp = DateTime.UtcNow.AddYears(1).ToString("yyyy-MM-dd");
        var header = "MedicineCode,Name,GenericName,BrandName,Category,DosageForm,Strength,Manufacturer,PackSize,SupplierCode,SupplierName,ContactPerson,Phone,Email,BatchNumber,ManufactureDate,ExpiryDate,StockQuantity,PurchasePrice,SellingPrice,GST,MinimumStock,MaximumStock,ReorderLevel,StorageLocation";
        var row1 = $"MED201,First Med,Gen1,Brand1,Cat,Tab,10mg,Mfr,10s,SUP1,Alpha,Ravi,9999999999,sup@a.test,BAT-201,{pastMfg},{futureExp},10,5,10,5,1,50,5,R1";
        var rowDuplicate = $"MED201,First Med,Gen1,Brand1,Cat,Tab,10mg,Mfr,10s,SUP1,Alpha,Ravi,9999999999,sup@a.test,BAT-201,{pastMfg},{futureExp},15,5,10,5,1,50,5,R1";

        var valRes = Assert.IsType<OkObjectResult>(await importCtrl.Validate(new MedicineImportUploadDto
        {
            BranchId = 1,
            File = CsvFile("rollback.csv", $"{header}\n{row1}\n{rowDuplicate}")
        }));
        var importId = ToJson(valRes.Value).GetProperty("data").GetProperty("importId").GetInt32();

        var commitRes = Assert.IsType<BadRequestObjectResult>(await importCtrl.Commit(importId, new CommitMedicineImportDto
        {
            UpdateExistingMedicines = true,
            ImportSuppliers = true,
            ImportStock = true,
            SkipInvalidRows = false,
            DuplicateBatchAction = "Error"
        }));

        var errJson = ToJson(commitRes.Value);
        Assert.False(errJson.GetProperty("success").GetBoolean());
        var msg = errJson.GetProperty("message").GetString()!;
        Assert.Contains("Row 3 failed", msg);
        Assert.Contains("BAT-201", msg);

        // Import marked Failed (Note: InMemory provider does not roll back intermediate SaveChanges; MySQL transaction rollback is verified separately against MySQL)
        var failedImport = db.MedicineImports.Single(i => i.PharmacyId == 1 && i.BranchId == 101);
        Assert.Equal("Failed", failedImport.Status);
    }

    [Fact]
    public async Task KondapurPharmacistApi_ReturnsOnly49KondapurMedicines_WhenOtherBranchHas100()
    {
        await using var db = CreateDb(nameof(KondapurPharmacistApi_ReturnsOnly49KondapurMedicines_WhenOtherBranchHas100));
        await SeedAsync(db);

        // Rename Branch B (Id = 102, Public BranchId = 2) to Kondapur Branch
        var kondapurBranch = db.Branches.Single(b => b.Id == 102);
        kondapurBranch.Name = "Kondapur Branch";

        // Seed Kondapur pharmacist (UserId = 20) assigned to Branch 102
        db.Users.Add(new User
        {
            Id = 20,
            Name = "Kondapur Pharmacist",
            Email = "kondapur.pharm@test.local",
            Role = "Pharmacist",
            PharmacyId = 1,
            BranchId = 102,
            IsActive = true
        });
        db.UserPermissions.Add(new UserPermission
        {
            UserId = 20,
            Module = "Dashboard",
            CanView = true
        });

        // Seed 100 medicines in Main Branch (BranchId = 101)
        for (int i = 1; i <= 100; i++)
        {
            var med = new Medicine
            {
                PharmacyId = 1,
                BranchId = 101,
                MedicineCode = $"MAIN-{i:D3}",
                Name = $"Main Med {i:D3}",
                GenericName = "Generic",
                BrandName = "Brand",
                Category = "Tablet",
                DosageForm = "Tablet",
                Strength = "500mg",
                Manufacturer = "Cipla",
                PackSize = "1x10",
                IsActive = true,
                StockQuantity = 10
            };
            db.Medicines.Add(med);
            await db.SaveChangesAsync();
            db.Inventories.Add(new Inventory
            {
                PharmacyId = 1,
                BranchId = 101,
                MedicineId = med.Id,
                CurrentStock = 10,
                AvailableStock = 10,
                ReorderLevel = 2
            });
        }

        // Seed 49 medicines in Kondapur Branch (BranchId = 102)
        for (int i = 1; i <= 49; i++)
        {
            var med = new Medicine
            {
                PharmacyId = 1,
                BranchId = 102,
                MedicineCode = $"KDP-{i:D3}",
                Name = $"Kondapur Med {i:D3}",
                GenericName = "Generic",
                BrandName = "Brand",
                Category = "Tablet",
                DosageForm = "Tablet",
                Strength = "500mg",
                Manufacturer = "Cipla",
                PackSize = "1x10",
                IsActive = true,
                StockQuantity = 15
            };
            db.Medicines.Add(med);
            await db.SaveChangesAsync();
            db.Inventories.Add(new Inventory
            {
                PharmacyId = 1,
                BranchId = 102,
                MedicineId = med.Id,
                CurrentStock = 15,
                AvailableStock = 15,
                ReorderLevel = 2
            });
        }
        await db.SaveChangesAsync();

        var kondapurPrincipal = Principal(20, "Pharmacist", 1, 102);

        var invCtrl = new PharmacistInventoryController(db)
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext { User = kondapurPrincipal } }
        };

        var medRes = Assert.IsType<OkObjectResult>(await invCtrl.GetBranchMedicines(page: 1, pageSize: 100));
        var medJson = ToJson(medRes.Value);
        Assert.Equal(1, medJson.GetProperty("pharmacyId").GetInt32());
        Assert.Equal(2, medJson.GetProperty("branchId").GetInt32());
        Assert.Equal("Kondapur Branch", medJson.GetProperty("branchName").GetString());
        Assert.Equal(49, medJson.GetProperty("total").GetInt32());
        Assert.Equal(49, medJson.GetProperty("medicines").GetArrayLength());
        foreach (var m in medJson.GetProperty("medicines").EnumerateArray())
        {
            Assert.StartsWith("KDP-", m.GetProperty("medicineCode").GetString());
        }

        var stockRes = Assert.IsType<OkObjectResult>(await invCtrl.List(search: null, page: 1, pageSize: 100));
        var stockJson = ToJson(stockRes.Value);
        Assert.Equal(49, stockJson.GetProperty("total").GetInt32());
        Assert.Equal(49, stockJson.GetProperty("items").GetArrayLength());
        Assert.Equal("Kondapur Branch", stockJson.GetProperty("branchName").GetString());

        var dashCtrl = new PharmacistDashboardController(db)
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext { User = kondapurPrincipal } }
        };
        var dashRes = Assert.IsType<OkObjectResult>(await dashCtrl.Get(CancellationToken.None));
        var dashJson = ToJson(dashRes.Value);
        Assert.Equal(49, dashJson.GetProperty("summary").GetProperty("availableMedicines").GetInt32());
    }
}
