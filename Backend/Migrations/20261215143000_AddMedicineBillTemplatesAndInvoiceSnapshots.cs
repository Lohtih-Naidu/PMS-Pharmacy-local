using System;
using AuthDemo.Data;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AuthDemo.Migrations;

[DbContext(typeof(AppDbContext))]
[Migration("20261215143000_AddMedicineBillTemplatesAndInvoiceSnapshots")]
public sealed class AddMedicineBillTemplatesAndInvoiceSnapshots : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>(
            name: "BillTemplateType",
            table: "PharmacyBranchSettings",
            type: "nvarchar(16)",
            maxLength: 16,
            nullable: false,
            defaultValue: "classic");

        migrationBuilder.AddColumn<string>(
            name: "BillTemplateTitle",
            table: "PharmacyBranchSettings",
            type: "nvarchar(80)",
            maxLength: 80,
            nullable: false,
            defaultValue: "Medicine Bill");

        migrationBuilder.AddColumn<string>(
            name: "BillTemplateLogoUrl",
            table: "PharmacyBranchSettings",
            type: "nvarchar(500)",
            maxLength: 500,
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "BillTemplateFooter",
            table: "PharmacyBranchSettings",
            type: "nvarchar(200)",
            maxLength: 200,
            nullable: false,
            defaultValue: "Thank you for choosing our pharmacy.");

        migrationBuilder.AddColumn<string>(
            name: "BillTemplateTerms",
            table: "PharmacyBranchSettings",
            type: "nvarchar(1000)",
            maxLength: 1000,
            nullable: true);

        migrationBuilder.AddColumn<bool>(
            name: "BillTemplateShowPatientContact",
            table: "PharmacyBranchSettings",
            type: "bit",
            nullable: false,
            defaultValue: true);

        migrationBuilder.AddColumn<bool>(
            name: "BillTemplateShowGender",
            table: "PharmacyBranchSettings",
            type: "bit",
            nullable: false,
            defaultValue: true);

        migrationBuilder.AddColumn<bool>(
            name: "BillTemplateShowBatch",
            table: "PharmacyBranchSettings",
            type: "bit",
            nullable: false,
            defaultValue: true);

        migrationBuilder.AddColumn<bool>(
            name: "BillTemplateShowGst",
            table: "PharmacyBranchSettings",
            type: "bit",
            nullable: false,
            defaultValue: true);

        migrationBuilder.AddColumn<int>(
            name: "BillTemplateRevision",
            table: "PharmacyBranchSettings",
            type: "int",
            nullable: false,
            defaultValue: 1);

        migrationBuilder.AddColumn<byte[]>(
            name: "RowVersion",
            table: "PharmacyBranchSettings",
            type: "rowversion",
            rowVersion: true,
            nullable: true);

        migrationBuilder.CreateTable(
            name: "PharmacyInvoiceSequences",
            columns: table => new
            {
                Id = table.Column<int>(type: "int", nullable: false)
                    .Annotation("SqlServer:Identity", "1, 1"),
                PharmacyId = table.Column<int>(type: "int", nullable: false),
                BranchId = table.Column<int>(type: "int", nullable: false),
                FinancialYear = table.Column<string>(type: "nvarchar(16)", maxLength: 16, nullable: false),
                NextNumber = table.Column<int>(type: "int", nullable: false),
                UpdatedAt = table.Column<DateTime>(type: "datetime2", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_PharmacyInvoiceSequences", x => x.Id);
            });

        migrationBuilder.CreateIndex(
            name: "IX_PharmacyInvoiceSequences_PharmacyId_BranchId_FinancialYear",
            table: "PharmacyInvoiceSequences",
            columns: new[] { "PharmacyId", "BranchId", "FinancialYear" },
            unique: true);

        migrationBuilder.CreateTable(
            name: "PharmacyInvoiceSnapshots",
            columns: table => new
            {
                Id = table.Column<int>(type: "int", nullable: false)
                    .Annotation("SqlServer:Identity", "1, 1"),
                BillId = table.Column<int>(type: "int", nullable: false),
                PharmacyId = table.Column<int>(type: "int", nullable: false),
                BranchId = table.Column<int>(type: "int", nullable: false),
                InvoiceNumber = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                IssuedAt = table.Column<DateTime>(type: "datetime2", nullable: false),
                FinancialYear = table.Column<string>(type: "nvarchar(16)", maxLength: 16, nullable: false),
                TemplateRevision = table.Column<int>(type: "int", nullable: false),
                InvoiceStatus = table.Column<string>(type: "nvarchar(24)", maxLength: 24, nullable: false),
                SnapshotJson = table.Column<string>(type: "nvarchar(max)", nullable: false),
                PdfStoragePath = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: true),
                CreatedAt = table.Column<DateTime>(type: "datetime2", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_PharmacyInvoiceSnapshots", x => x.Id);
            });

        migrationBuilder.CreateIndex(
            name: "IX_PharmacyInvoiceSnapshots_BillId",
            table: "PharmacyInvoiceSnapshots",
            column: "BillId",
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_PharmacyInvoiceSnapshots_InvoiceNumber",
            table: "PharmacyInvoiceSnapshots",
            column: "InvoiceNumber",
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_PharmacyInvoiceSnapshots_PharmacyId_BranchId_IssuedAt",
            table: "PharmacyInvoiceSnapshots",
            columns: new[] { "PharmacyId", "BranchId", "IssuedAt" });
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(name: "PharmacyInvoiceSnapshots");
        migrationBuilder.DropTable(name: "PharmacyInvoiceSequences");

        migrationBuilder.DropColumn(name: "RowVersion", table: "PharmacyBranchSettings");
        migrationBuilder.DropColumn(name: "BillTemplateRevision", table: "PharmacyBranchSettings");
        migrationBuilder.DropColumn(name: "BillTemplateShowGst", table: "PharmacyBranchSettings");
        migrationBuilder.DropColumn(name: "BillTemplateShowBatch", table: "PharmacyBranchSettings");
        migrationBuilder.DropColumn(name: "BillTemplateShowGender", table: "PharmacyBranchSettings");
        migrationBuilder.DropColumn(name: "BillTemplateShowPatientContact", table: "PharmacyBranchSettings");
        migrationBuilder.DropColumn(name: "BillTemplateTerms", table: "PharmacyBranchSettings");
        migrationBuilder.DropColumn(name: "BillTemplateFooter", table: "PharmacyBranchSettings");
        migrationBuilder.DropColumn(name: "BillTemplateLogoUrl", table: "PharmacyBranchSettings");
        migrationBuilder.DropColumn(name: "BillTemplateTitle", table: "PharmacyBranchSettings");
        migrationBuilder.DropColumn(name: "BillTemplateType", table: "PharmacyBranchSettings");
    }
}
