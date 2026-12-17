using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using System.Text.RegularExpressions;
using AuthDemo.Data;
using AuthDemo.Helpers;
using AuthDemo.Models;
using Microsoft.EntityFrameworkCore;
using QuestPDF.Fluent;
using QuestPDF.Helpers;
using QuestPDF.Infrastructure;

namespace AuthDemo.Services;

public sealed class PharmacyInvoiceFinalizationService(
    AppDbContext db,
    IWebHostEnvironment environment,
    IConfiguration configuration,
    ILogger<PharmacyInvoiceFinalizationService> logger)
{
    private static readonly JsonSerializerOptions CamelJson = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    private static readonly TimeSpan IstOffset = TimeSpan.FromHours(5.5);

    public sealed record InvoiceSellerDto(
        string Name,
        string BranchName,
        int? BranchPublicNumber,
        string? Address,
        string? Phone,
        string? Email,
        string? Gstin,
        string? LicenseNumber,
        string? State);

    public sealed record InvoicePatientDto(
        int Id,
        int? PublicNumber,
        string Name,
        int? Age,
        string? Gender,
        string? Phone,
        string? Address);

    public sealed record InvoiceTemplateDto(
        string Template,
        string Title,
        string LogoUrl,
        string Footer,
        string Terms,
        bool ShowPatientContact,
        bool ShowGender,
        bool ShowBatch,
        bool ShowGst,
        int Revision);

    public sealed record InvoiceItemDto(
        int Id,
        int MedicineId,
        string MedicineName,
        string? GenericName,
        string? Manufacturer,
        string? PackSize,
        string? Strength,
        string? DosageForm,
        string? BatchNumber,
        string? ExpiryDate,
        string? HsnCode,
        decimal Mrp,
        decimal Quantity,
        string Unit,
        decimal Rate,
        decimal TaxableAmount,
        decimal Discount,
        decimal Gst,
        decimal Cgst,
        decimal Sgst,
        decimal Igst,
        decimal Total);

    public sealed record InvoicePaymentDto(
        string PaymentMode,
        string? TransactionId,
        decimal PaidAmount,
        string PaymentDate);

    public sealed record InvoiceSnapshotDto(
        int BillId,
        string InvoiceNumber,
        string IssuedAt,
        int PrescriptionId,
        string? PrescriptionDate,
        InvoiceSellerDto Seller,
        InvoicePatientDto Patient,
        string? PrescriberName,
        string? PrescriberRegistration,
        string? PharmacistName,
        string? CashierName,
        string Currency,
        InvoiceTemplateDto BillTemplate,
        List<InvoiceItemDto> Items,
        decimal SubTotal,
        decimal Discount,
        decimal CgstAmount,
        decimal SgstAmount,
        decimal IgstAmount,
        decimal GstAmount,
        decimal RoundOff,
        decimal GrandTotal,
        string AmountInWords,
        decimal PaidAmount,
        decimal BalanceDue,
        List<InvoicePaymentDto> Payments);

    /// <summary>
    /// Must be called inside the active Serializable payment transaction after SaveChangesAsync
    /// has persisted the payment and updated bill.PaymentStatus.
    /// </summary>
    public async Task<PharmacyInvoiceSnapshot?> TryFinalizeInTransactionAsync(
        PharmacyBill bill,
        decimal netPaid,
        int actingUserId,
        CancellationToken ct)
    {
        if (bill.PaymentStatus == "Cancelled" || netPaid < bill.GrandTotal)
            return null;

        var existing = await db.PharmacyInvoiceSnapshots
            .SingleOrDefaultAsync(x => x.BillId == bill.Id, ct);
        if (existing is not null)
            return existing;

        var issuedUtc = DateTime.UtcNow;
        var issuedIst = new DateTimeOffset(issuedUtc, TimeSpan.Zero).ToOffset(IstOffset);
        var fy = GetIndianFinancialYear(issuedIst.DateTime);

        var setting = await db.PharmacyBranchSettings.AsNoTracking()
            .FirstOrDefaultAsync(x => x.PharmacyId == bill.PharmacyId && x.BranchId == bill.BranchId, ct);

        var publicBranchId = await PharmacyPublicBranchMapper.GetPublicBranchIdAsync(db, bill.PharmacyId, bill.BranchId);
        var branchCode = $"BR{(publicBranchId > 0 ? publicBranchId : bill.BranchId):D2}";
        var prefix = NormalizePrefix(setting?.InvoicePrefix);

        var seq = await db.PharmacyInvoiceSequences
            .FromSqlInterpolated($"""
                SELECT * FROM `PharmacyInvoiceSequences`
                WHERE `PharmacyId` = {bill.PharmacyId} AND `BranchId` = {bill.BranchId} AND `FinancialYear` = {fy}
                FOR UPDATE
                """)
            .SingleOrDefaultAsync(ct);

        if (seq is null)
        {
            seq = new PharmacyInvoiceSequence
            {
                PharmacyId = bill.PharmacyId,
                BranchId = bill.BranchId,
                FinancialYear = fy,
                NextNumber = 1,
                UpdatedAt = issuedUtc
            };
            db.PharmacyInvoiceSequences.Add(seq);
            await db.SaveChangesAsync(ct);
        }

        var allocatedNumber = seq.NextNumber;
        seq.NextNumber = allocatedNumber + 1;
        seq.UpdatedAt = issuedUtc;

        var invoiceNumber = $"{prefix}/{branchCode}/{fy}/{allocatedNumber:D6}";

        var pharmacy = await db.Pharmacies.AsNoTracking()
            .FirstOrDefaultAsync(p => p.Id == bill.PharmacyId, ct);
        var branch = await db.Branches.AsNoTracking()
            .FirstOrDefaultAsync(b => b.Id == bill.BranchId && b.PharmacyId == bill.PharmacyId, ct);
        var patient = await db.Patients.AsNoTracking()
            .FirstOrDefaultAsync(p => p.Id == bill.PatientId && p.PharmacyId == bill.PharmacyId, ct);
        var prescription = await db.Prescriptions.AsNoTracking()
            .Include(p => p.Doctor)
            .FirstOrDefaultAsync(p => p.Id == bill.PrescriptionId && p.PharmacyId == bill.PharmacyId, ct);

        var billItems = await db.PharmacyBillItems.AsNoTracking()
            .Where(i => i.PharmacyBillId == bill.Id)
            .OrderBy(i => i.Id)
            .ToListAsync(ct);

        var medicineIds = billItems.Select(i => i.MedicineId).Distinct().ToList();
        var medicines = medicineIds.Count == 0
            ? new Dictionary<int, Medicine>()
            : await db.Medicines.AsNoTracking()
                .Where(m => medicineIds.Contains(m.Id))
                .ToDictionaryAsync(m => m.Id, ct);

        var batches = medicineIds.Count == 0
            ? new()
            : await db.MedicineBatches.AsNoTracking()
                .Where(b => b.Inventory.PharmacyId == bill.PharmacyId && b.Inventory.BranchId == bill.BranchId && medicineIds.Contains(b.Inventory.MedicineId))
                .OrderBy(b => b.ExpiryDate)
                .Select(b => new { b.Inventory.MedicineId, b.BatchNumber, b.ExpiryDate, b.RemainingQuantity })
                .ToListAsync(ct);

        var payments = await db.PharmacyPayments.AsNoTracking()
            .Where(p => p.PharmacyBillId == bill.Id && p.PharmacyId == bill.PharmacyId && p.BranchId == bill.BranchId)
            .OrderBy(p => p.PaymentDate)
            .ThenBy(p => p.Id)
            .ToListAsync(ct);

        var cashierName = await db.Users.AsNoTracking()
            .Where(u => u.Id == actingUserId)
            .Select(u => u.Name)
            .FirstOrDefaultAsync(ct);

        string? pharmacistName = null;
        if (prescription?.PrintedByUserId is int dispUserId)
        {
            pharmacistName = await db.Users.AsNoTracking()
                .Where(u => u.Id == dispUserId)
                .Select(u => u.Name)
                .FirstOrDefaultAsync(ct);
        }

        int? ageAtSale = null;
        if (patient?.DateOfBirth is DateTime dob)
        {
            var age = issuedIst.Year - dob.Year;
            if (dob.Date > issuedIst.Date.AddYears(-age)) age--;
            if (age >= 0 && age <= 130) ageAtSale = age;
        }
        else if (patient is { Age: > 0 and <= 130 })
        {
            ageAtSale = patient.Age;
        }

        string? gender = !string.IsNullOrWhiteSpace(patient?.Gender) &&
            !string.Equals(patient.Gender.Trim(), "Unknown", StringComparison.OrdinalIgnoreCase)
            ? patient.Gender.Trim()
            : null;

        var template = new InvoiceTemplateDto(
            Template: setting?.BillTemplateType is "compact" ? "compact" : "classic",
            Title: !string.IsNullOrWhiteSpace(setting?.BillTemplateTitle) ? setting.BillTemplateTitle : "Medicine Bill",
            LogoUrl: setting?.BillTemplateLogoUrl ?? "",
            Footer: !string.IsNullOrWhiteSpace(setting?.BillTemplateFooter) ? setting.BillTemplateFooter : "Thank you for choosing our pharmacy.",
            Terms: setting?.BillTemplateTerms ?? "",
            ShowPatientContact: setting?.BillTemplateShowPatientContact ?? true,
            ShowGender: setting?.BillTemplateShowGender ?? true,
            ShowBatch: setting?.BillTemplateShowBatch ?? true,
            ShowGst: setting?.BillTemplateShowGst ?? true,
            Revision: setting?.BillTemplateRevision ?? 1);

        var itemDtos = billItems.Select(item =>
        {
            medicines.TryGetValue(item.MedicineId, out var med);
            var batch = batches.FirstOrDefault(b => b.MedicineId == item.MedicineId && b.RemainingQuantity > 0)
                ?? batches.FirstOrDefault(b => b.MedicineId == item.MedicineId);

            var taxable = decimal.Round(item.Rate * item.Quantity, 2, MidpointRounding.AwayFromZero);
            var gstAmt = decimal.Round(taxable * item.GST / 100m, 2, MidpointRounding.AwayFromZero);
            var cgst = decimal.Round(gstAmt / 2m, 2, MidpointRounding.AwayFromZero);
            var sgst = gstAmt - cgst;

            return new InvoiceItemDto(
                Id: item.Id,
                MedicineId: item.MedicineId,
                MedicineName: item.MedicineName,
                GenericName: string.IsNullOrWhiteSpace(med?.GenericName) ? null : med.GenericName,
                Manufacturer: string.IsNullOrWhiteSpace(med?.Manufacturer) ? null : med.Manufacturer,
                PackSize: string.IsNullOrWhiteSpace(med?.PackSize) ? null : med.PackSize,
                Strength: string.IsNullOrWhiteSpace(med?.Strength) ? null : med.Strength,
                DosageForm: string.IsNullOrWhiteSpace(med?.DosageForm) ? null : med.DosageForm,
                BatchNumber: batch?.BatchNumber,
                ExpiryDate: batch is not null ? batch.ExpiryDate.ToString("yyyy-MM", CultureInfo.InvariantCulture)
                    : (med?.ExpiryDate?.ToString("yyyy-MM", CultureInfo.InvariantCulture)),
                HsnCode: null,
                Mrp: med?.SellingPrice ?? item.Rate,
                Quantity: item.Quantity,
                Unit: !string.IsNullOrWhiteSpace(med?.Unit) ? med.Unit : "unit",
                Rate: item.Rate,
                TaxableAmount: taxable,
                Discount: 0m,
                Gst: item.GST,
                Cgst: cgst,
                Sgst: sgst,
                Igst: 0m,
                Total: item.Total);
        }).ToList();

        var cgstTotal = decimal.Round(bill.GSTAmount / 2m, 2, MidpointRounding.AwayFromZero);
        var sgstTotal = decimal.Round(bill.GSTAmount - cgstTotal, 2, MidpointRounding.AwayFromZero);
        var computedTotal = decimal.Round(bill.SubTotal - bill.Discount + bill.GSTAmount, 2, MidpointRounding.AwayFromZero);
        var roundOff = decimal.Round(bill.GrandTotal - computedTotal, 2, MidpointRounding.AwayFromZero);
        var balanceDue = Math.Max(0m, decimal.Round(bill.GrandTotal - netPaid, 2, MidpointRounding.AwayFromZero));
        var currency = !string.IsNullOrWhiteSpace(setting?.Currency) ? setting.Currency : "INR";

        var paymentDtos = payments.Select(p =>
        {
            var pIst = new DateTimeOffset(DateTime.SpecifyKind(p.PaymentDate, DateTimeKind.Utc)).ToOffset(IstOffset);
            return new InvoicePaymentDto(
                PaymentMode: p.PaymentMode,
                TransactionId: p.TransactionId,
                PaidAmount: p.PaidAmount,
                PaymentDate: pIst.ToString("yyyy-MM-ddTHH:mm:sszzz", CultureInfo.InvariantCulture));
        }).ToList();

        var prescriberName = prescription?.Doctor?.Name;

        var snapshotDto = new InvoiceSnapshotDto(
            BillId: bill.Id,
            InvoiceNumber: invoiceNumber,
            IssuedAt: issuedIst.ToString("yyyy-MM-ddTHH:mm:sszzz", CultureInfo.InvariantCulture),
            PrescriptionId: bill.PrescriptionId,
            PrescriptionDate: prescription is not null
                ? new DateTimeOffset(DateTime.SpecifyKind(prescription.CreatedAt, DateTimeKind.Utc)).ToOffset(IstOffset)
                    .ToString("yyyy-MM-ddTHH:mm:sszzz", CultureInfo.InvariantCulture)
                : null,
            Seller: new InvoiceSellerDto(
                Name: pharmacy?.Name ?? setting?.PharmacyName ?? "Pharmacy",
                BranchName: branch?.Name ?? "Main Branch",
                BranchPublicNumber: publicBranchId > 0 ? publicBranchId : null,
                Address: branch?.Address ?? pharmacy?.Address,
                Phone: branch?.Phone ?? pharmacy?.Phone,
                Email: branch?.Email ?? pharmacy?.Email,
                Gstin: setting?.GSTNumber,
                LicenseNumber: setting?.LicenseNumber,
                State: branch?.City ?? pharmacy?.City),
            Patient: new InvoicePatientDto(
                Id: patient?.Id ?? bill.PatientId,
                PublicNumber: patient?.PharmacyPatientId,
                Name: patient?.Name ?? "Patient",
                Age: ageAtSale,
                Gender: gender,
                Phone: patient?.Phone,
                Address: patient?.Address),
            PrescriberName: prescriberName,
            PrescriberRegistration: null,
            PharmacistName: pharmacistName ?? cashierName,
            CashierName: cashierName,
            Currency: currency,
            BillTemplate: template,
            Items: itemDtos,
            SubTotal: bill.SubTotal,
            Discount: bill.Discount,
            CgstAmount: cgstTotal,
            SgstAmount: sgstTotal,
            IgstAmount: 0m,
            GstAmount: bill.GSTAmount,
            RoundOff: roundOff,
            GrandTotal: bill.GrandTotal,
            AmountInWords: AmountToWords(bill.GrandTotal, currency),
            PaidAmount: netPaid,
            BalanceDue: balanceDue,
            Payments: paymentDtos);

        var snapshot = new PharmacyInvoiceSnapshot
        {
            BillId = bill.Id,
            PharmacyId = bill.PharmacyId,
            BranchId = bill.BranchId,
            InvoiceNumber = invoiceNumber,
            IssuedAt = issuedUtc,
            FinancialYear = fy,
            TemplateRevision = template.Revision,
            InvoiceStatus = "Ready",
            SnapshotJson = JsonSerializer.Serialize(snapshotDto, CamelJson),
            CreatedAt = issuedUtc
        };

        db.PharmacyInvoiceSnapshots.Add(snapshot);
        await db.SaveChangesAsync(ct);
        return snapshot;
    }

    public async Task<byte[]> RenderFinalizedPdfAsync(PharmacyInvoiceSnapshot snapshot, CancellationToken ct)
    {
        var dto = JsonSerializer.Deserialize<InvoiceSnapshotDto>(snapshot.SnapshotJson, CamelJson)
            ?? throw new InvalidOperationException("Corrupt invoice snapshot.");

        var logoBytes = await TryLoadSafeLogoBytesAsync(dto.BillTemplate.LogoUrl, ct);
        var isCompact = string.Equals(dto.BillTemplate.Template, "compact", StringComparison.OrdinalIgnoreCase);

        return Document.Create(document =>
        {
            document.Page(page =>
            {
                if (isCompact)
                {
                    page.ContinuousSize(226, Unit.Point); // ~80mm thermal receipt
                    page.Margin(10, Unit.Point);
                    page.DefaultTextStyle(x => x.FontSize(7.5f));
                }
                else
                {
                    page.Size(PageSizes.A4);
                    page.Margin(28, Unit.Point);
                    page.DefaultTextStyle(x => x.FontSize(9.5f));
                }

                page.Header().Column(col =>
                {
                    col.Spacing(3);
                    col.Item().Row(row =>
                    {
                        if (logoBytes is not null)
                        {
                            row.ConstantItem(isCompact ? 28 : 48).Image(logoBytes);
                        }
                        row.RelativeItem().Column(s =>
                        {
                            s.Item().Text(dto.BillTemplate.Title).FontSize(isCompact ? 10 : 14).Bold();
                            s.Item().Text(dto.Seller.Name).FontSize(isCompact ? 8.5f : 11).SemiBold();
                            s.Item().Text(dto.Seller.BranchName).FontSize(isCompact ? 7 : 8.5f);
                            if (!string.IsNullOrWhiteSpace(dto.Seller.Address))
                                s.Item().Text(dto.Seller.Address).FontSize(isCompact ? 6.5f : 8f);
                            if (!string.IsNullOrWhiteSpace(dto.Seller.Gstin) || !string.IsNullOrWhiteSpace(dto.Seller.LicenseNumber))
                            {
                                s.Item().Text($"GSTIN: {dto.Seller.Gstin ?? "—"}  |  DL: {dto.Seller.LicenseNumber ?? "—"}")
                                    .FontSize(isCompact ? 6.5f : 8f);
                            }
                        });
                    });
                    col.Item().LineHorizontal(0.75f);
                });

                page.Content().Column(col =>
                {
                    col.Spacing(6);
                    col.Item().Text($"Invoice #: {dto.InvoiceNumber}   |   Bill #{dto.BillId}").Bold();
                    col.Item().Text($"Issued: {dto.IssuedAt}   |   Rx #{dto.PrescriptionId}");
                    col.Item().Text($"Patient: {dto.Patient.Name}" +
                        (dto.BillTemplate.ShowGender && !string.IsNullOrWhiteSpace(dto.Patient.Gender) ? $" ({dto.Patient.Gender})" : "") +
                        (dto.Patient.Age.HasValue ? $", Age {dto.Patient.Age}" : "") +
                        (dto.BillTemplate.ShowPatientContact && !string.IsNullOrWhiteSpace(dto.Patient.Phone) ? $"  |  {dto.Patient.Phone}" : ""));

                    if (!string.IsNullOrWhiteSpace(dto.PrescriberName) || !string.IsNullOrWhiteSpace(dto.PharmacistName))
                    {
                        col.Item().Text($"Prescriber: {dto.PrescriberName ?? "—"}   |   Pharmacist: {dto.PharmacistName ?? "—"}");
                    }

                    col.Item().Table(table =>
                    {
                        table.ColumnsDefinition(cols =>
                        {
                            cols.RelativeColumn(3.2f);
                            if (!isCompact && dto.BillTemplate.ShowBatch) cols.RelativeColumn(1.4f);
                            cols.RelativeColumn(0.9f);
                            cols.RelativeColumn(1.2f);
                            if (dto.BillTemplate.ShowGst) cols.RelativeColumn(0.9f);
                            cols.RelativeColumn(1.3f);
                        });

                        table.Header(header =>
                        {
                            header.Cell().BorderBottom(0.5f).PaddingVertical(3).Text("Medicine").Bold();
                            if (!isCompact && dto.BillTemplate.ShowBatch)
                                header.Cell().BorderBottom(0.5f).PaddingVertical(3).Text("Batch / Exp").Bold();
                            header.Cell().BorderBottom(0.5f).PaddingVertical(3).AlignRight().Text("Qty").Bold();
                            header.Cell().BorderBottom(0.5f).PaddingVertical(3).AlignRight().Text("Rate").Bold();
                            if (dto.BillTemplate.ShowGst)
                                header.Cell().BorderBottom(0.5f).PaddingVertical(3).AlignRight().Text("GST%").Bold();
                            header.Cell().BorderBottom(0.5f).PaddingVertical(3).AlignRight().Text("Total").Bold();
                        });

                        foreach (var item in dto.Items)
                        {
                            var medLabel = string.IsNullOrWhiteSpace(item.Strength)
                                ? item.MedicineName
                                : $"{item.MedicineName} ({item.Strength})";
                            table.Cell().BorderBottom(0.25f).PaddingVertical(2).Text(medLabel);

                            if (!isCompact && dto.BillTemplate.ShowBatch)
                            {
                                var batchText = $"{item.BatchNumber ?? "—"} / {item.ExpiryDate ?? "—"}";
                                table.Cell().BorderBottom(0.25f).PaddingVertical(2).Text(batchText);
                            }

                            table.Cell().BorderBottom(0.25f).PaddingVertical(2).AlignRight().Text($"{item.Quantity:0.##}");
                            table.Cell().BorderBottom(0.25f).PaddingVertical(2).AlignRight().Text($"{item.Rate:0.00}");
                            if (dto.BillTemplate.ShowGst)
                                table.Cell().BorderBottom(0.25f).PaddingVertical(2).AlignRight().Text($"{item.Gst:0.##}%");
                            table.Cell().BorderBottom(0.25f).PaddingVertical(2).AlignRight().Text($"{item.Total:0.00}");
                        }
                    });

                    col.Item().AlignRight().Column(totals =>
                    {
                        totals.Spacing(2);
                        totals.Item().Text($"SubTotal: {dto.Currency} {dto.SubTotal:0.00}");
                        if (dto.Discount > 0)
                            totals.Item().Text($"Discount: -{dto.Currency} {dto.Discount:0.00}");
                        if (dto.BillTemplate.ShowGst)
                            totals.Item().Text($"GST (CGST {dto.CgstAmount:0.00} + SGST {dto.SgstAmount:0.00}): {dto.Currency} {dto.GstAmount:0.00}");
                        if (dto.RoundOff != 0)
                            totals.Item().Text($"Round Off: {dto.Currency} {dto.RoundOff:0.00}");
                        totals.Item().Text($"Grand Total: {dto.Currency} {dto.GrandTotal:0.00}").Bold().FontSize(isCompact ? 9 : 11);
                        totals.Item().Text($"Paid: {dto.Currency} {dto.PaidAmount:0.00}  |  Balance: {dto.Currency} {dto.BalanceDue:0.00}");
                    });

                    col.Item().Text($"Amount in words: {dto.AmountInWords}").Italic();

                    if (dto.Payments.Count > 0)
                    {
                        col.Item().Text("Payments:").Bold();
                        foreach (var p in dto.Payments)
                        {
                            col.Item().Text($"• {p.PaymentMode}: {dto.Currency} {p.PaidAmount:0.00}" +
                                (!string.IsNullOrWhiteSpace(p.TransactionId) ? $" (Ref: {p.TransactionId})" : "") +
                                $" on {p.PaymentDate}");
                        }
                    }

                    if (!string.IsNullOrWhiteSpace(dto.BillTemplate.Terms))
                        col.Item().PaddingTop(4).Text($"Terms: {dto.BillTemplate.Terms}").FontSize(isCompact ? 6.5f : 8f);

                    col.Item().PaddingTop(6).Text(dto.BillTemplate.Footer).SemiBold();

                    if (!isCompact)
                        col.Item().PaddingTop(14).AlignRight().Text("Authorized Signatory").FontSize(8.5f);
                });

                if (!isCompact)
                {
                    page.Footer().AlignCenter().Text(text =>
                    {
                        text.Span("Page ");
                        text.CurrentPageNumber();
                        text.Span(" of ");
                        text.TotalPages();
                    });
                }
            });
        }).GeneratePdf();
    }

    public static byte[] RenderDraftPdf(
        PharmacyBill bill,
        PharmacyTenant? pharmacy,
        Branch? branch,
        Patient? patient,
        List<PharmacyBillItem> items,
        decimal paid)
    {
        return Document.Create(document => document.Page(page =>
        {
            page.Size(PageSizes.A4);
            page.Margin(35);
            page.Content().Column(column =>
            {
                column.Spacing(8);
                column.Item().Text("DRAFT / UNPAID BILL").FontSize(13).Bold();
                column.Item().Text(pharmacy?.Name ?? "Pharmacy").FontSize(18).Bold();
                column.Item().Text($"Branch: {branch?.Name ?? ""}  |  Bill #{bill.Id}");
                column.Item().Text($"Patient: {patient?.Name ?? ""}  |  Date (UTC): {bill.BillDate:yyyy-MM-dd HH:mm}");
                column.Item().LineHorizontal(1);
                foreach (var item in items)
                    column.Item().Text($"{item.MedicineName}   Qty: {item.Quantity}   Rate: INR {item.Rate:0.00}   Total: INR {item.Total:0.00}");
                column.Item().LineHorizontal(1);
                column.Item().Text($"Subtotal: INR {bill.SubTotal:0.00}");
                column.Item().Text($"Discount: INR {bill.Discount:0.00}");
                column.Item().Text($"GST: INR {bill.GSTAmount:0.00}");
                column.Item().Text($"Total: INR {bill.GrandTotal:0.00}").Bold();
                column.Item().Text($"Paid: INR {paid:0.00}  |  Balance: INR {Math.Max(0, bill.GrandTotal - paid):0.00}");
                column.Item().Text("Draft statement only; official tax invoice is issued upon full settlement.").FontSize(9);
            });
        })).GeneratePdf();
    }

    private async Task<byte[]?> TryLoadSafeLogoBytesAsync(string? logoUrl, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(logoUrl))
            return null;

        // Controlled local uploaded asset
        if (logoUrl.StartsWith("/uploads/pharmacy-logos/", StringComparison.OrdinalIgnoreCase))
        {
            var rel = logoUrl.TrimStart('/').Replace('/', Path.DirectorySeparatorChar);
            var webRoot = Path.Combine(environment.ContentRootPath, "wwwroot");
            var fullPath = Path.GetFullPath(Path.Combine(webRoot, rel));
            if (fullPath.StartsWith(Path.GetFullPath(Path.Combine(webRoot, "uploads", "pharmacy-logos")), StringComparison.OrdinalIgnoreCase) &&
                File.Exists(fullPath))
            {
                var bytes = await File.ReadAllBytesAsync(fullPath, ct);
                return bytes.Length <= 2 * 1024 * 1024 ? bytes : null;
            }
            return null;
        }

        // Strict HTTPS allowlist + SSRF protection for external logos
        if (!Uri.TryCreate(logoUrl, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps)
            return null;

        var allowedHosts = configuration.GetSection("PaymentGateway:AllowedLogoHosts").Get<string[]>() ?? [];
        if (allowedHosts.Length == 0 || !allowedHosts.Contains(uri.Host, StringComparer.OrdinalIgnoreCase))
            return null;

        try
        {
            var addresses = await Dns.GetHostAddressesAsync(uri.Host, ct);
            if (addresses.Length == 0 || addresses.Any(IsDisallowedIp))
                return null;

            using var handler = new HttpClientHandler { AllowAutoRedirect = false };
            using var client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(3) };
            using var response = await client.GetAsync(uri, ct);
            if (!response.IsSuccessStatusCode)
                return null;

            var contentType = response.Content.Headers.ContentType?.MediaType ?? "";
            if (!contentType.Equals("image/png", StringComparison.OrdinalIgnoreCase) &&
                !contentType.Equals("image/jpeg", StringComparison.OrdinalIgnoreCase))
                return null;

            var bytes = await response.Content.ReadAsByteArrayAsync(ct);
            return bytes.Length is > 0 and <= 2 * 1024 * 1024 ? bytes : null;
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Skipped unavailable logo asset for invoice PDF.");
            return null;
        }
    }

    private static bool IsDisallowedIp(IPAddress ip)
    {
        if (IPAddress.IsLoopback(ip)) return true;
        if (ip.AddressFamily == AddressFamily.InterNetwork)
        {
            var b = ip.GetAddressBytes();
            if (b[0] == 10) return true;
            if (b[0] == 172 && b[1] >= 16 && b[1] <= 31) return true;
            if (b[0] == 192 && b[1] == 168) return true;
            if (b[0] == 169 && b[1] == 254) return true;
            if (b[0] == 127) return true;
            if (b[0] == 0) return true;
        }
        else if (ip.AddressFamily == AddressFamily.InterNetworkV6)
        {
            if (ip.IsIPv6LinkLocal || ip.IsIPv6SiteLocal || ip.IsIPv6Multicast) return true;
        }
        return false;
    }

    private static string GetIndianFinancialYear(DateTime istDate)
    {
        var startYear = istDate.Month >= 4 ? istDate.Year : istDate.Year - 1;
        var endYearTwoDigit = (startYear + 1) % 100;
        return $"{startYear}-{endYearTwoDigit:D2}";
    }

    private static string NormalizePrefix(string? rawPrefix)
    {
        var cleaned = Regex.Replace((rawPrefix ?? "PHAR").Trim().ToUpperInvariant(), @"[^A-Z0-9]", "");
        return string.IsNullOrWhiteSpace(cleaned) ? "PHAR" : cleaned[..Math.Min(12, cleaned.Length)];
    }

    private static string AmountToWords(decimal amount, string currency)
    {
        var whole = (long)Math.Floor(Math.Max(0m, amount));
        var fraction = (int)Math.Round((Math.Max(0m, amount) - whole) * 100m, MidpointRounding.AwayFromZero);
        var unit = string.Equals(currency, "INR", StringComparison.OrdinalIgnoreCase) ? "Rupees" : currency;
        var subUnit = string.Equals(currency, "INR", StringComparison.OrdinalIgnoreCase) ? "Paise" : "Cents";
        return fraction > 0
            ? $"{unit} {whole} and {fraction} {subUnit} Only"
            : $"{unit} {whole} Only";
    }
}
