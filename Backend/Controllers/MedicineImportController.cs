using System.Security.Claims;
using System.Text;
using AuthDemo.DTOs;
using AuthDemo.Data;
using Microsoft.EntityFrameworkCore;
using AuthDemo.Helpers;
using AuthDemo.Services.Interfaces;
using AuthDemo.Services;
using ClosedXML.Excel;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace AuthDemo.Controllers;

[ApiController]
[Route("api/medicine-import")]
[Authorize(Roles = "PharmacyAdmin,Pharmacist")]
public class MedicineImportController : ControllerBase
{
    private const long MaximumUploadSize = 20_000_000;

    // =====================================================
    // MEDICINE IMPORT TEMPLATE - 25 COLUMNS
    // XLSX includes a marked guidance row; CSV contains headers only.
    // =====================================================

    private static readonly string[] RequiredColumns =
    {
        "MedicineCode",
        "Name",
        "GenericName",
        "BrandName",
        "Category",
        "DosageForm",
        "Strength",
        "Manufacturer",
        "PackSize",
        "SupplierCode",
        "SupplierName",
        "ContactPerson",
        "Phone",
        "Email",
        "BatchNumber",
        "ManufactureDate",
        "ExpiryDate",
        "StockQuantity",
        "PurchasePrice",
        "SellingPrice",
        "GST",
        "MinimumStock",
        "MaximumStock",
        "ReorderLevel",
        "StorageLocation"
    };

    private readonly IMedicineImportService _service;
    private readonly AppDbContext _db;
    private readonly PharmacyPermissionChecker _permissionChecker;
    private readonly ILogger<MedicineImportController>? _logger;

    public MedicineImportController(
        IMedicineImportService service,
        PharmacyPermissionChecker permissionChecker,
        AppDbContext db,
        ILogger<MedicineImportController>? logger = null)
    {
        _service = service;
        _db = db;
        _permissionChecker = permissionChecker;
        _logger = logger;
    }

    private int UserId =>
        int.TryParse(
            User.FindFirstValue(ClaimTypes.NameIdentifier),
            out var id)
            ? id
            : 0;

    private async Task<IActionResult?> CheckMedicinePermission(
        string action)
    {
        if (await _permissionChecker.HasPermissionAsync(
                UserId,
                "Medicines",
                action))
        {
            return null;
        }

        return StatusCode(
            StatusCodes.Status403Forbidden,
            new
            {
                Success = false,
                Message =
                    $"You do not have {action} permission for Medicines."
            });
    }

    // Import routes use pharmacy-scoped import IDs; resolve their destination branch.
    // Pharmacy Admin may operate on imports in any branch of their pharmacy.
    // Pharmacists are limited to their own assigned branch.
    private async Task<int?> AuthorizedImportBranchAsync(int pharmacyId, int importId, int userId)
    {
        var internalImportId = await _db.PharmacyMedicineImportIdentities.AsNoTracking()
            .Where(i => i.PharmacyId == pharmacyId && i.ImportId == importId)
            .Select(i => (int?)i.ExistingImportId).SingleOrDefaultAsync();
        if (!internalImportId.HasValue) return null;
        var importBranchId = await _db.MedicineImports.AsNoTracking()
            .Where(i => i.Id == internalImportId.Value && i.PharmacyId == pharmacyId)
            .Select(i => (int?)i.BranchId).SingleOrDefaultAsync();
        if (!importBranchId.HasValue) return null;
        if (User.IsInRole("PharmacyAdmin")) return importBranchId;
        var assigned = await _db.Users.AsNoTracking()
            .Where(u => u.Id == userId && u.PharmacyId == pharmacyId && u.IsActive && u.Role == "Pharmacist")
            .Select(u => u.BranchId).SingleOrDefaultAsync();
        return assigned == importBranchId ? importBranchId : null;
    }

    // =====================================================
    // DOWNLOAD MEDICINE IMPORT TEMPLATE
    //
    // CSV:
    // GET /api/medicine-import/template?format=csv
    //
    // XLSX:
    // GET /api/medicine-import/template?format=xlsx
    //
    // Template contains 25 columns and XLSX includes a removable example.
    // =====================================================

    [HttpGet("template")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    public async Task<IActionResult> DownloadTemplate(
        [FromQuery] string format = "xlsx")
    {
        var permissionError =
            await CheckMedicinePermission("View");

        if (permissionError != null)
            return permissionError;

        format =
            (format ?? string.Empty)
            .Trim()
            .ToLowerInvariant();

        // ---------------------------------------------
        // CSV TEMPLATE
        // ---------------------------------------------

        if (format == "csv")
        {
            // Header row only.
            var csv =
                string.Join(",", RequiredColumns)
                + "\r\n";

            var bytes =
                new UTF8Encoding(
                    encoderShouldEmitUTF8Identifier: true)
                .GetBytes(csv);

            return File(
                bytes,
                "text/csv",
                "medicine-import-template.csv");
        }

        // ---------------------------------------------
        // XLSX TEMPLATE
        // ---------------------------------------------

        if (format == "xlsx")
        {
            using var workbook =
                new XLWorkbook();

            var worksheet =
                workbook.Worksheets.Add(
                    "Medicine Upload");

            for (var columnIndex = 0;
                 columnIndex < RequiredColumns.Length;
                 columnIndex++)
            {
                worksheet
                    .Cell(1, columnIndex + 1)
                    .Value =
                    RequiredColumns[columnIndex];
            }

            string[] sample = {
                MedicineImportService.ExampleTemplateMedicineCode, "Paracetamol", "Paracetamol", "Example Brand", "Analgesic", "Tablet", "500 mg", "Example Manufacturer", "10 tablets",
                "SUP-EXAMPLE", "Example Supplier", "Sample Contact", "9876543210", "supplier@example.com", "EXAMPLE-BATCH", "2026-01-01", "2028-01-01", "100", "10", "15", "5", "10", "500", "20", "Shelf A1"
            };
            for (var i = 0; i < sample.Length; i++)
            {
                if (i >= 17 && i <= 23) worksheet.Cell(2, i + 1).Value = decimal.Parse(sample[i], System.Globalization.CultureInfo.InvariantCulture);
                else worksheet.Cell(2, i + 1).Value = sample[i];
            }
            worksheet.Range(2, 1, 2, RequiredColumns.Length).Style.Fill.BackgroundColor = XLColor.LightYellow;
            worksheet.Row(2).Style.Font.Italic = true;
            worksheet.Cell(2, 1).CreateComment().AddText("Replace the MedicineCode or delete this example row before upload. Unchanged SAMPLE-DELETE-ROW rows are skipped.");

            // Header formatting.
            worksheet.Row(1).Style.Font.Bold = true;

            worksheet
                .Row(1)
                .Style
                .Alignment
                .Horizontal =
                XLAlignmentHorizontalValues.Center;

            worksheet.SheetView.FreezeRows(1);

            worksheet.Columns().AdjustToContents();

            using var stream =
                new MemoryStream();

            workbook.SaveAs(stream);

            return File(
                stream.ToArray(),
                "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
                "medicine-import-template.xlsx");
        }

        return BadRequest(new
        {
            Success = false,
            Message =
                "Invalid template format. Supported formats are csv and xlsx."
        });
    }

    // =====================================================
    // UPLOAD AND VALIDATE CSV / XLSX
    //
    // POST /api/medicine-import/validate
    //
    // Frontend sends:
    // multipart/form-data
    // File = actual selected .csv or .xlsx
    //
    // This endpoint DOES NOT directly modify:
    // - Medicines
    // - Suppliers
    // - Inventory
    // - MedicineBatches
    //
    // Service performs schema + row validation and
    // creates staging import records.
    // =====================================================

    [HttpPost("validate")]
    [Consumes("multipart/form-data")]
    [RequestSizeLimit(MaximumUploadSize)]
    [RequestFormLimits(
        MultipartBodyLengthLimit = MaximumUploadSize)]
    public async Task<IActionResult> Validate(
        [FromForm] MedicineImportUploadDto request)
    {
        var permissionError =
            await CheckMedicinePermission("Create");

        if (permissionError != null)
            return permissionError;

        // ---------------------------------------------
        // FILE REQUIRED
        // ---------------------------------------------

        if (request.File == null ||
            request.File.Length == 0)
        {
            return BadRequest(new
            {
                Success = false,
                Message =
                    "A non-empty CSV or XLSX medicine file is required."
            });
        }

        // ---------------------------------------------
        // FILE SIZE
        // ---------------------------------------------

        if (request.File.Length >
            MaximumUploadSize)
        {
            return BadRequest(new
            {
                Success = false,
                Message =
                    "The uploaded file cannot exceed 20 MB."
            });
        }

        // ---------------------------------------------
        // FILE NAME
        // ---------------------------------------------

        var originalFileName =
            Path.GetFileName(
                request.File.FileName);

        if (string.IsNullOrWhiteSpace(
            originalFileName))
        {
            return BadRequest(new
            {
                Success = false,
                Message =
                    "The uploaded file name is invalid."
            });
        }

        // ---------------------------------------------
        // FILE EXTENSION
        // ---------------------------------------------

        var extension =
            Path.GetExtension(
                    originalFileName)
                .ToLowerInvariant();

        if (extension != ".csv" &&
            extension != ".xlsx")
        {
            return BadRequest(new
            {
                Success = false,
                Message =
                    "Only .csv and .xlsx medicine files are supported."
            });
        }

        // ---------------------------------------------
        // OPTIONAL CONTENT-TYPE CHECK
        //
        // Extension is still the primary check because
        // browsers can send different MIME types.
        // ---------------------------------------------

        var contentType =
            request.File.ContentType
            ?.Trim()
            .ToLowerInvariant();

        if (extension == ".csv")
        {
            var allowedCsvTypes =
                new[]
                {
                    "text/csv",
                    "application/csv",
                    "text/plain",
                    "application/vnd.ms-excel",
                    "application/octet-stream"
                };

            if (!string.IsNullOrWhiteSpace(
                    contentType) &&
                !allowedCsvTypes.Contains(
                    contentType,
                    StringComparer.OrdinalIgnoreCase))
            {
                return BadRequest(new
                {
                    Success = false,
                    Message =
                        "The selected file does not appear to be a valid CSV file."
                });
            }
        }

        if (extension == ".xlsx")
        {
            var allowedExcelTypes =
                new[]
                {
                    "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
                    "application/octet-stream"
                };

            if (!string.IsNullOrWhiteSpace(
                    contentType) &&
                !allowedExcelTypes.Contains(
                    contentType,
                    StringComparer.OrdinalIgnoreCase))
            {
                return BadRequest(new
                {
                    Success = false,
                    Message =
                        "The selected file does not appear to be a valid XLSX file."
                });
            }
        }

        // ---------------------------------------------
        // JWT CLAIMS
        // ---------------------------------------------

        if (!TryGetRequiredClaims(
                out var pharmacyId,
                out var branchId,
                out var userId,
                out var claimError))
        {
            return Unauthorized(new
            {
                Success = false,
                Message = claimError
            });
        }

        if (request.PharmacyId.HasValue && request.PharmacyId.Value != pharmacyId)
            return StatusCode(403, new { Success = false, Message = "You cannot import medicines for another pharmacy." });

        // Resolve pharmacy-visible BranchId to internal FK, never trust a raw branch ID.
        if (User.IsInRole("PharmacyAdmin"))
        {
            if (request.BranchId.HasValue)
            {
                var selected = await _db.PharmacyBranchIdentities.AsNoTracking()
                    .Where(i => i.PharmacyId == pharmacyId && i.BranchId == request.BranchId.Value)
                    .Select(i => (int?)i.ExistingBranchId).SingleOrDefaultAsync();
                if (!selected.HasValue || !await _db.Branches.AnyAsync(b => b.Id == selected.Value && b.PharmacyId == pharmacyId && b.IsActive))
                    return BadRequest(new { Success = false, Message = "Selected branch is invalid or not in your pharmacy." });
                branchId = selected.Value;
            }
            else if (branchId <= 0)
                return BadRequest(new { Success = false, Message = "BranchId is required for an unassigned Pharmacy Admin." });
        }
        else if (User.IsInRole("Pharmacist"))
        {
            var assigned = await _db.Users.AsNoTracking().Where(u => u.Id == userId && u.PharmacyId == pharmacyId && u.IsActive)
                .Select(u => u.BranchId).FirstOrDefaultAsync();
            if (!assigned.HasValue || assigned.Value <= 0)
                return StatusCode(403, new { Success = false, Message = "No active assigned branch." });
            if (request.BranchId.HasValue)
            {
                var selected = await _db.PharmacyBranchIdentities.AsNoTracking()
                    .Where(i => i.PharmacyId == pharmacyId && i.BranchId == request.BranchId.Value)
                    .Select(i => (int?)i.ExistingBranchId).SingleOrDefaultAsync();
                if (selected != assigned)
                    return StatusCode(403, new { Success = false, Message = "Pharmacists may import only into their assigned branch." });
            }
            branchId = assigned.Value;
        }
        if (!await _db.Branches.AnyAsync(b => b.Id == branchId && b.PharmacyId == pharmacyId && b.IsActive))
            return BadRequest(new { Success = false, Message = "Destination branch is not active in your pharmacy." });

        // ---------------------------------------------
        // SEND ACTUAL FRONTEND-UPLOADED FILE
        // TO IMPORT SERVICE
        //
        // Service must:
        // 1. Detect CSV/XLSX
        // 2. Read headers
        // 3. Map supported column aliases and validate required medicine name
        // 4. Read actual medicine rows
        // 5. Validate data types
        // 6. Validate business rules
        // 7. Check existing DB data
        // 8. Stage import rows
        // ---------------------------------------------

        try
        {
            var result =
                await _service.ValidateAsync(
                    request.File,
                    pharmacyId,
                    branchId,
                    userId);

            return Ok(new
            {
                Success = true,
                Message =
                    "Medicine file validation completed.",
                Data = result
            });
        }
        catch (InvalidDataException ex)
        {
            return BadRequest(new
            {
                Success = false,
                Message = ex.Message
            });
        }
        catch (FormatException ex)
        {
            return BadRequest(new
            {
                Success = false,
                Message = ex.Message
            });
        }
        catch (InvalidOperationException ex)
        {
            return BadRequest(new
            {
                Success = false,
                Message = ex.Message
            });
        }
    }

    // One-request CSV/XLSX import. Validation and commit are internal operations, not public endpoints.
    // Invalid rows are reported and valid rows are committed automatically.
    [HttpPost("upload")]
    [Consumes("multipart/form-data")]
    [RequestSizeLimit(MaximumUploadSize)]
    [RequestFormLimits(MultipartBodyLengthLimit = MaximumUploadSize)]
    public async Task<IActionResult> Upload([FromForm] MedicineImportUploadDto request)
    {
        if (!User.IsInRole("PharmacyAdmin"))
            return StatusCode(403, new { Success = false, Message = "Only Pharmacy Admin can upload medicine files." });

        _logger?.LogInformation("Medicine import started. File={FileName}, RequestedBranchId={BranchId}", request.File?.FileName, request.BranchId);
        await TryWriteImportAuditAsync("Import Started", $"Started bulk medicine upload ({request.File?.FileName ?? "unknown"}).", null);

        var validation = await Validate(request);
        if (validation is not OkObjectResult ok || ok.Value == null)
        {
            _logger?.LogWarning("Medicine import validation failed and rolled back before commit. File={FileName}", request.File?.FileName);
            await TryWriteImportAuditAsync("Import Failed", "Upload validation failed before staging.", null);
            return validation;
        }

        using var json = System.Text.Json.JsonDocument.Parse(
            System.Text.Json.JsonSerializer.Serialize(ok.Value));
        var data = json.RootElement.GetProperty("Data");
        var importId = data.GetProperty("ImportId").GetInt32();
        var totalRows = data.TryGetProperty("TotalRows", out var tr) ? tr.GetInt32() : 0;
        var validRows = data.GetProperty("ValidRows").GetInt32();
        var invalidRows = data.GetProperty("InvalidRows").GetInt32();
        if (totalRows == 0) totalRows = validRows + invalidRows;

        var pharmacyId = int.TryParse(User.FindFirstValue("PharmacyId") ?? User.FindFirstValue("pharmacyId"), out var pid) ? pid : 0;
        var resolvedBranchId = request.BranchId ?? 0;
        _logger?.LogInformation("Medicine import rows parsed. ImportId={ImportId}, PharmacyId={PharmacyId}, BranchId={BranchId}, TotalRows={TotalRows}, ValidRows={ValidRows}, InvalidRows={InvalidRows}",
            importId, pharmacyId, resolvedBranchId, totalRows, validRows, invalidRows);

        var errors = await GetRowErrorsAsync(importId);

        if (invalidRows > 0 || validRows == 0)
        {
            _logger?.LogWarning("Medicine import aborted (no rows committed). ImportId={ImportId}, PharmacyId={PharmacyId}, BranchId={BranchId}, InvalidRows={InvalidRows}",
                importId, pharmacyId, resolvedBranchId, invalidRows);
            await TryWriteImportAuditAsync("Import Failed", $"Import {importId} failed validation (valid={validRows}, invalid={invalidRows}).", importId);
            return BadRequest(new
            {
                Success = false,
                Message = "File validation failed. No medicines, inventory, stock or suppliers were imported. Correct the invalid rows and upload again.",
                ImportId = importId,
                PharmacyId = pharmacyId,
                BranchId = resolvedBranchId,
                TotalRows = totalRows,
                SuccessfulRows = 0,
                FailedRows = invalidRows,
                SavedMedicineCount = 0,
                ValidRows = validRows,
                InvalidRows = invalidRows,
                Errors = errors
            });
        }

        var normalizedMode = (request.Mode ?? string.Empty).Trim().Replace(" ", "", StringComparison.OrdinalIgnoreCase);
        var isUpdateMode = normalizedMode.Equals("UpdateExistingStock", StringComparison.OrdinalIgnoreCase);

        var options = new CommitMedicineImportDto
        {
            UpdateExistingMedicines = true,
            ImportSuppliers = true,
            ImportStock = true,
            SkipInvalidRows = false,
            DuplicateBatchAction = isUpdateMode ? "AddQuantity" : "Skip"
        };
        var result = await Commit(importId, options);
        if (result is not OkObjectResult committed)
        {
            _logger?.LogError("Medicine import transaction rolled back. ImportId={ImportId}, PharmacyId={PharmacyId}, BranchId={BranchId}",
                importId, pharmacyId, resolvedBranchId);
            await TryWriteImportAuditAsync("Import Failed", $"Import {importId} failed during commit.", importId);
            return result;
        }

        var createdMedicines = 0;
        var updatedMedicines = 0;
        var createdBatches = 0;
        var stockUnitsAdded = 0;
        if (committed.Value != null)
        {
            using var commitJson = System.Text.Json.JsonDocument.Parse(
                System.Text.Json.JsonSerializer.Serialize(committed.Value));
            if (commitJson.RootElement.TryGetProperty("Data", out var commitData))
            {
                if (commitData.TryGetProperty("CreatedMedicines", out var cm)) createdMedicines = cm.GetInt32();
                if (commitData.TryGetProperty("UpdatedMedicines", out var um)) updatedMedicines = um.GetInt32();
                if (commitData.TryGetProperty("CreatedBatches", out var cb)) createdBatches = cb.GetInt32();
                if (commitData.TryGetProperty("StockUnitsAdded", out var sua)) stockUnitsAdded = sua.GetInt32();
            }
        }

        _logger?.LogInformation("Medicine import transaction committed. ImportId={ImportId}, PharmacyId={PharmacyId}, BranchId={BranchId}, CommittedRows={CommittedRows}",
            importId, pharmacyId, resolvedBranchId, validRows);
        await TryWriteImportAuditAsync("Import Completed", $"Import {importId} completed (total={totalRows}, successful={validRows}).", importId);

        return Ok(new
        {
            Success = true,
            Message = "Medicines, batches, stock, inventory and suppliers imported successfully for the selected branch.",
            ImportId = importId,
            PharmacyId = pharmacyId,
            BranchId = resolvedBranchId,
            TotalRows = totalRows,
            SuccessfulRows = validRows,
            FailedRows = invalidRows,
            SavedMedicineCount = validRows,
            ValidRows = validRows,
            InvalidRows = invalidRows,
            CreatedMedicines = createdMedicines,
            UpdatedMedicines = updatedMedicines,
            CreatedBatches = createdBatches,
            StockUnitsAdded = stockUnitsAdded,
            Errors = errors,
            Data = committed.Value
        });
    }

    private async Task<List<object>> GetRowErrorsAsync(int publicImportId)
    {
        var pharmacyId = int.TryParse(User.FindFirstValue("PharmacyId") ?? User.FindFirstValue("pharmacyId"), out var pid) ? pid : 0;
        var internalId = await _db.PharmacyMedicineImportIdentities.AsNoTracking()
            .Where(x => x.PharmacyId == pharmacyId && x.ImportId == publicImportId)
            .Select(x => (int?)x.ExistingImportId)
            .FirstOrDefaultAsync() ?? publicImportId;

        var invalidRows = await _db.MedicineImportRows.AsNoTracking()
            .Where(r => r.MedicineImportId == internalId && r.Status == "Invalid")
            .OrderBy(r => r.RowNumber)
            .Take(200)
            .Select(r => new { r.RowNumber, r.ErrorMessage })
            .ToListAsync();

        return invalidRows.Select(r => (object)new
        {
            rowNumber = r.RowNumber,
            fieldName = "Row",
            validationMessage = r.ErrorMessage ?? "Invalid row"
        }).ToList();
    }

    [HttpGet("history")]
    public async Task<IActionResult> History([FromQuery] int page = 1, [FromQuery] int pageSize = 20)
    {
        var permissionError = await CheckMedicinePermission("View");
        if (permissionError != null) return permissionError;

        if (!TryGetRequiredClaims(out var pharmacyId, out _, out _, out var claimError))
            return Unauthorized(new { Success = false, Message = claimError });

        page = Math.Max(1, page);
        pageSize = Math.Clamp(pageSize, 1, 100);

        var query = _db.MedicineImports.AsNoTracking()
            .Where(x => x.PharmacyId == pharmacyId);

        var total = await query.CountAsync();
        var raw = await query.OrderByDescending(x => x.Id)
            .Skip((page - 1) * pageSize).Take(pageSize)
            .Select(x => new
            {
                x.Id,
                x.BranchId,
                x.FileName,
                x.Status,
                x.TotalRows,
                x.ValidRows,
                x.InvalidRows,
                x.CreatedAt,
                x.CompletedAt
            })
            .ToListAsync();

        var importIds = raw.Select(x => x.Id).ToList();
        var publicImports = await _db.PharmacyMedicineImportIdentities.AsNoTracking()
            .Where(x => x.PharmacyId == pharmacyId && importIds.Contains(x.ExistingImportId))
            .ToDictionaryAsync(x => x.ExistingImportId, x => x.ImportId);
        var publicBranches = await _db.PharmacyBranchIdentities.AsNoTracking()
            .Where(x => x.PharmacyId == pharmacyId)
            .ToDictionaryAsync(x => x.ExistingBranchId, x => x.BranchId);

        var items = raw.Select(x => new
        {
            ImportId = publicImports.GetValueOrDefault(x.Id, x.Id),
            BranchId = publicBranches.GetValueOrDefault(x.BranchId, x.BranchId),
            x.FileName,
            x.Status,
            x.TotalRows,
            SuccessfulRows = x.ValidRows,
            FailedRows = x.InvalidRows,
            x.CreatedAt,
            x.CompletedAt
        }).ToList();

        return Ok(new { Success = true, Total = total, Page = page, PageSize = pageSize, Items = items });
    }

    [HttpPost("/api/admin/medicines/import")]
    [Authorize(Roles = "PharmacyAdmin")]
    [Consumes("multipart/form-data")]
    [RequestSizeLimit(MaximumUploadSize)]
    [RequestFormLimits(MultipartBodyLengthLimit = MaximumUploadSize)]
    public async Task<IActionResult> AdminImport([FromForm] MedicineImportUploadDto request)
    {
        if (!request.BranchId.HasValue || request.BranchId.Value <= 0)
            return BadRequest(new { Success = false, Message = "BranchId is required for bulk medicine import." });

        var validation = await Validate(request);
        if (validation is not OkObjectResult ok || ok.Value == null)
        {
            await TryWriteImportAuditAsync("Bulk Medicine Import Failed", "Validation rejected upload before staging.", null);
            return validation;
        }

        using var json = System.Text.Json.JsonDocument.Parse(System.Text.Json.JsonSerializer.Serialize(ok.Value));
        var data = json.RootElement.GetProperty("Data");
        var importId = data.GetProperty("ImportId").GetInt32();
        var validRows = data.GetProperty("ValidRows").GetInt32();
        var invalidRows = data.GetProperty("InvalidRows").GetInt32();

        var normalizedMode = (request.Mode ?? string.Empty).Trim().Replace(" ", "", StringComparison.OrdinalIgnoreCase);
        var isUpdateMode = normalizedMode.Equals("UpdateExistingStock", StringComparison.OrdinalIgnoreCase);

        if (validRows == 0)
        {
            await TryWriteImportAuditAsync("Bulk Medicine Import Failed", $"Import {importId}: 0 valid rows, {invalidRows} invalid rows.", importId);
            return BadRequest(new
            {
                Success = false,
                Message = "File validation failed. No valid rows found.",
                ImportId = importId,
                JobId = importId,
                ValidRows = validRows,
                InvalidRows = invalidRows,
                ErrorReportUrl = $"/api/admin/medicines/import/{importId}/errors"
            });
        }

        var options = new CommitMedicineImportDto
        {
            UpdateExistingMedicines = isUpdateMode,
            ImportSuppliers = true,
            ImportStock = true,
            SkipInvalidRows = true,
            DuplicateBatchAction = isUpdateMode ? "AddQuantity" : "Skip"
        };

        var result = await Commit(importId, options);
        if (result is not OkObjectResult committed)
        {
            await TryWriteImportAuditAsync("Bulk Medicine Import Failed", $"Import {importId} failed during commit.", importId);
            return result;
        }

        await TryWriteImportAuditAsync(
            "Bulk Medicine Import",
            $"Import {importId} completed in {(isUpdateMode ? "UpdateExistingStock" : "AddMissingMedicines")} mode (valid={validRows}, invalid={invalidRows}).",
            importId);

        return Ok(new
        {
            Success = true,
            Message = invalidRows > 0
                ? "Bulk import partially completed. Download the error report for invalid rows."
                : "Bulk medicine import completed successfully for the selected branch.",
            ImportId = importId,
            JobId = importId,
            Mode = isUpdateMode ? "UpdateExistingStock" : "AddMissingMedicines",
            ValidRows = validRows,
            InvalidRows = invalidRows,
            ErrorReportUrl = invalidRows > 0 ? $"/api/admin/medicines/import/{importId}/errors" : null,
            Data = committed.Value
        });
    }

    [HttpGet("/api/admin/medicines/import/{importId:int}/status")]
    [Authorize(Roles = "PharmacyAdmin")]
    public Task<IActionResult> AdminImportStatus(int importId) => Status(importId);

    [HttpGet("/api/admin/medicines/import/{importId:int}/errors")]
    [Authorize(Roles = "PharmacyAdmin")]
    [Produces("text/csv")]
    public Task<IActionResult> AdminImportErrors(int importId) => Errors(importId);

    private async Task TryWriteImportAuditAsync(string action, string details, int? importId, int? branchId = null)
    {
        try
        {
            _db.AuditLogs.Add(new AuthDemo.Models.AuditLog
            {
                UserId = UserId,
                UserName = User.Identity?.Name ?? "PharmacyAdmin",
                Role = User.FindFirstValue(ClaimTypes.Role) ?? "PharmacyAdmin",
                BranchId = branchId,
                Action = action,
                SystemAction = importId.HasValue ? $"{details} (ImportId={importId.Value})" : details,
                Timestamp = DateTime.UtcNow
            });
            await _db.SaveChangesAsync();
        }
        catch { /* audit failure should not mask import response */ }
    }

    // =====================================================
    // COMMIT VALIDATED IMPORT
    //
    // POST /api/medicine-import/{importId}/commit
    //
    // Creates / updates actual:
    // - Medicines
    // - Suppliers
    // - Medicine batches
    // - Inventory
    //
    // =====================================================
    // COMMIT VALIDATED IMPORT
    // This is called only AFTER validation.
    // =====================================================

    [HttpPost("{importId:int}/commit")]
    public async Task<IActionResult> Commit(
        int importId,
        [FromBody] CommitMedicineImportDto request)
    {
        var permissionError =
            await CheckMedicinePermission("Create");

        if (permissionError != null)
            return permissionError;

        if (importId <= 0)
        {
            return BadRequest(new
            {
                Success = false,
                Message = "A valid import ID is required."
            });
        }

        if (request == null)
        {
            return BadRequest(new
            {
                Success = false,
                Message = "Import options are required."
            });
        }

        // Must match MedicineImportService.ValidateCommitOptions().
        var allowedDuplicateActions =
            new[]
            {
            "Error",
            "Skip",
            "AddQuantity"
            };

        var duplicateAction =
            allowedDuplicateActions
                .FirstOrDefault(x =>
                    x.Equals(
                        request.DuplicateBatchAction,
                        StringComparison.OrdinalIgnoreCase));

        if (duplicateAction == null)
        {
            return BadRequest(new
            {
                Success = false,
                Message =
                    "DuplicateBatchAction must be Error, Skip or AddQuantity."
            });
        }

        // Normalize the value before sending it to the service.
        request.DuplicateBatchAction =
            duplicateAction;

        if (!TryGetRequiredClaims(
                out var pharmacyId,
                out var branchId,
                out var userId,
                out var claimError))
        {
            return Unauthorized(new
            {
                Success = false,
                Message = claimError
            });
        }

        var importBranch = await AuthorizedImportBranchAsync(pharmacyId, importId, UserId);
        if (!importBranch.HasValue)
            return NotFound(new { Success = false, Message = "Import not found or not accessible for this branch." });
        branchId = importBranch.Value;


        var status =
            await _service.GetStatusAsync(
                importId,
                pharmacyId,
                branchId);

        if (status == null)
        {
            return NotFound(new
            {
                Success = false,
                Message = "Medicine import was not found."
            });
        }

        try
        {
            var result =
                await _service.CommitAsync(
                    importId,
                    request,
                    pharmacyId,
                    branchId,
                    userId);

            return Ok(new
            {
                Success = true,
                Message = "Medicine import completed.",
                Data = result
            });
        }
        catch (InvalidOperationException ex)
        {
            return BadRequest(new
            {
                Success = false,
                Message = ex.Message
            });
        }
        catch (Exception ex)
        {
            return BadRequest(new
            {
                Success = false,
                Message = ex.Message
            });
        }
    }

    // =====================================================
    // PREVIEW / EDIT / REMOVE STAGED IMPORT ROWS
    // =====================================================

    [HttpPost("{importId:int}/rows")]
    [ProducesResponseType(StatusCodes.Status201Created)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> CreateRow(
        int importId,
        [FromBody] CreateMedicineImportRowDto request)
    {
        var permissionError =
            await CheckMedicinePermission("Create");

        if (permissionError != null)
            return permissionError;

        if (importId <= 0)
        {
            return BadRequest(new
            {
                Success = false,
                Message = "A valid import ID is required."
            });
        }

        if (request?.Data == null)
        {
            return BadRequest(new
            {
                Success = false,
                Message = "Medicine row data is required."
            });
        }

        if (!TryGetRequiredClaims(
                out var pharmacyId,
                out var branchId,
                out _,
                out var claimError))
        {
            return Unauthorized(new
            {
                Success = false,
                Message = claimError
            });
        }
        var importBranch = await AuthorizedImportBranchAsync(pharmacyId, importId, UserId);
        if (!importBranch.HasValue)
            return NotFound(new { Success = false, Message = "Import not found or not accessible for this branch." });
        branchId = importBranch.Value;


        try
        {
            var row = await _service.CreateRowAsync(
                importId,
                request,
                pharmacyId,
                branchId);

            return StatusCode(
                StatusCodes.Status201Created,
                new
                {
                    Success = true,
                    Message =
                        "Medicine import row added successfully.",
                    Data = row
                });
        }
        catch (KeyNotFoundException ex)
        {
            return NotFound(new
            {
                Success = false,
                Message = ex.Message
            });
        }
        catch (InvalidDataException ex)
        {
            return BadRequest(new
            {
                Success = false,
                Message = ex.Message
            });
        }
        catch (InvalidOperationException ex)
        {
            return BadRequest(new
            {
                Success = false,
                Message = ex.Message
            });
        }
    }

    [HttpGet("{importId:int}/rows")]
    public async Task<IActionResult> GetRows(int importId)
    {
        var permissionError = await CheckMedicinePermission("View");
        if (permissionError != null)
            return permissionError;

        if (!TryGetRequiredClaims(
                out var pharmacyId,
                out var branchId,
                out _,
                out var claimError))
        {
            return Unauthorized(new { Success = false, Message = claimError });
        }
        var importBranch = await AuthorizedImportBranchAsync(pharmacyId, importId, UserId);
        if (!importBranch.HasValue)
            return NotFound(new { Success = false, Message = "Import not found or not accessible for this branch." });
        branchId = importBranch.Value;


        try
        {
            var rows = await _service.GetRowsAsync(
                importId,
                pharmacyId,
                branchId);

            return Ok(new { Success = true, Data = rows });
        }
        catch (KeyNotFoundException ex)
        {
            return NotFound(new { Success = false, Message = ex.Message });
        }
    }

    [HttpPut("{importId:int}/rows/{rowId:int}")]
    public async Task<IActionResult> UpdateRow(
        int importId,
        int rowId,
        [FromBody] UpdateMedicineImportRowDto request)
    {
        var permissionError = await CheckMedicinePermission("Edit");
        if (permissionError != null)
            return permissionError;

        if (!TryGetRequiredClaims(
                out var pharmacyId,
                out var branchId,
                out _,
                out var claimError))
        {
            return Unauthorized(new { Success = false, Message = claimError });
        }
        var importBranch = await AuthorizedImportBranchAsync(pharmacyId, importId, UserId);
        if (!importBranch.HasValue)
            return NotFound(new { Success = false, Message = "Import not found or not accessible for this branch." });
        branchId = importBranch.Value;


        try
        {
            var row = await _service.UpdateRowAsync(
                importId,
                rowId,
                request,
                pharmacyId,
                branchId);

            return Ok(new
            {
                Success = true,
                Message = "Import row updated successfully.",
                Data = row
            });
        }
        catch (KeyNotFoundException ex)
        {
            return NotFound(new { Success = false, Message = ex.Message });
        }
        catch (InvalidDataException ex)
        {
            return BadRequest(new { Success = false, Message = ex.Message });
        }
        catch (InvalidOperationException ex)
        {
            return BadRequest(new { Success = false, Message = ex.Message });
        }
    }

    [HttpDelete("{importId:int}/rows/{rowId:int}")]
    public async Task<IActionResult> DeleteRow(
        int importId,
        int rowId)
    {
        var permissionError = await CheckMedicinePermission("Delete");
        if (permissionError != null)
            return permissionError;

        if (!TryGetRequiredClaims(
                out var pharmacyId,
                out var branchId,
                out _,
                out var claimError))
        {
            return Unauthorized(new { Success = false, Message = claimError });
        }
        var importBranch = await AuthorizedImportBranchAsync(pharmacyId, importId, UserId);
        if (!importBranch.HasValue)
            return NotFound(new { Success = false, Message = "Import not found or not accessible for this branch." });
        branchId = importBranch.Value;


        try
        {
            await _service.DeleteRowAsync(
                importId,
                rowId,
                pharmacyId,
                branchId);

            return Ok(new
            {
                Success = true,
                Message = "Import row removed successfully."
            });
        }
        catch (KeyNotFoundException ex)
        {
            return NotFound(new { Success = false, Message = ex.Message });
        }
        catch (InvalidOperationException ex)
        {
            return BadRequest(new { Success = false, Message = ex.Message });
        }
    }

    // =====================================================
    // GET IMPORT STATUS
    //
    // GET /api/medicine-import/{importId}/status
    // =====================================================

    [HttpGet("{importId:int}/status")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> Status(
        int importId)
    {
        var permissionError =
            await CheckMedicinePermission("View");

        if (permissionError != null)
            return permissionError;

        if (importId <= 0)
        {
            return BadRequest(new
            {
                Success = false,
                Message =
                    "A valid import ID is required."
            });
        }

        if (!TryGetRequiredClaims(
                out var pharmacyId,
                out var branchId,
                out _,
                out var claimError))
        {
            return Unauthorized(new
            {
                Success = false,
                Message = claimError
            });
        }
        var importBranch = await AuthorizedImportBranchAsync(pharmacyId, importId, UserId);
        if (!importBranch.HasValue)
            return NotFound(new { Success = false, Message = "Import not found or not accessible for this branch." });
        branchId = importBranch.Value;


        var result =
            await _service.GetStatusAsync(
                importId,
                pharmacyId,
                branchId);

        if (result == null)
        {
            return NotFound(new
            {
                Success = false,
                Message =
                    "Medicine import was not found."
            });
        }

        return Ok(new
        {
            Success = true,
            Data = result
        });
    }

    // =====================================================
    // DOWNLOAD VALIDATION ERRORS
    //
    // GET /api/medicine-import/{importId}/errors
    //
    // Returns CSV containing invalid row information.
    // =====================================================

    [HttpGet("{importId:int}/errors")]
    [Produces("text/csv")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> Errors(
        int importId)
    {
        var permissionError =
            await CheckMedicinePermission("View");

        if (permissionError != null)
            return permissionError;

        if (importId <= 0)
        {
            return BadRequest(new
            {
                Success = false,
                Message =
                    "A valid import ID is required."
            });
        }

        if (!TryGetRequiredClaims(
                out var pharmacyId,
                out var branchId,
                out _,
                out var claimError))
        {
            return Unauthorized(new
            {
                Success = false,
                Message = claimError
            });
        }
        var importBranch = await AuthorizedImportBranchAsync(pharmacyId, importId, UserId);
        if (!importBranch.HasValue)
            return NotFound(new { Success = false, Message = "Import not found or not accessible for this branch." });
        branchId = importBranch.Value;


        var status =
            await _service.GetStatusAsync(
                importId,
                pharmacyId,
                branchId);

        if (status == null)
        {
            return NotFound(new
            {
                Success = false,
                Message =
                    "Medicine import was not found."
            });
        }

        var file =
            await _service.GetErrorsAsync(
                importId,
                pharmacyId,
                branchId);

        return File(
            file,
            "text/csv",
            $"medicine-import-{importId}-errors.csv");
    }

    // =====================================================
    // JWT CLAIM VALIDATION
    // =====================================================

    private bool TryGetRequiredClaims(
        out int pharmacyId,
        out int branchId,
        out int userId,
        out string error)
    {
        pharmacyId = 0;
        branchId = 0;
        userId = 0;
        error = string.Empty;

        var pharmacyClaim =
            User.FindFirst(
                "PharmacyId")
            ?.Value;

        var branchClaim =
            User.FindFirst(
                "BranchId")
            ?.Value;

        var userClaim =
            User.FindFirst(
                ClaimTypes.NameIdentifier)
            ?.Value
            ?? User.FindFirst(
                "userId")
            ?.Value;

        if (!int.TryParse(
                pharmacyClaim,
                out pharmacyId) || pharmacyId <= 0)
        {
            error =
                "PharmacyId claim is missing or invalid.";

            return false;
        }

        if (!int.TryParse(
                branchClaim,
                out branchId))
        {
            error =
                "BranchId claim is missing or invalid.";

            return false;
        }

        if (!int.TryParse(
                userClaim,
                out userId))
        {
            error =
                "User ID claim is missing or invalid.";

            return false;
        }

        return true;
    }
}
