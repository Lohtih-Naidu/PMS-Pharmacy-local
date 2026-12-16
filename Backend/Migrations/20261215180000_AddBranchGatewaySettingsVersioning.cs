using System;
using AuthDemo.Data;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AuthDemo.Migrations;

[DbContext(typeof(AppDbContext))]
[Migration("20261215180000_AddBranchGatewaySettingsVersioning")]
public sealed class AddBranchGatewaySettingsVersioning : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "BranchGatewaySettingsVersions",
            columns: table => new
            {
                Id = table.Column<int>(type: "int", nullable: false)
                    .Annotation("SqlServer:Identity", "1, 1"),
                GatewaySettingsId = table.Column<int>(type: "int", nullable: false),
                PharmacyId = table.Column<int>(type: "int", nullable: false),
                Environment = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false),
                KeyId = table.Column<string>(type: "nvarchar(120)", maxLength: 120, nullable: false),
                EncryptedKeySecret = table.Column<string>(type: "nvarchar(max)", nullable: false),
                EncryptedWebhookSecret = table.Column<string>(type: "nvarchar(max)", nullable: false),
                MerchantIdentityFingerprint = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                IsVerified = table.Column<bool>(type: "bit", nullable: false),
                VerifiedAt = table.Column<DateTime>(type: "datetime2", nullable: true),
                IsActive = table.Column<bool>(type: "bit", nullable: false),
                CreatedAt = table.Column<DateTime>(type: "datetime2", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_BranchGatewaySettingsVersions", x => x.Id);
            });

        migrationBuilder.CreateIndex(
            name: "IX_BranchGatewaySettingsVersions_GatewaySettingsId_IsActive",
            table: "BranchGatewaySettingsVersions",
            columns: new[] { "GatewaySettingsId", "IsActive" });

        migrationBuilder.CreateIndex(
            name: "IX_BranchGatewaySettingsVersions_PharmacyId_Id",
            table: "BranchGatewaySettingsVersions",
            columns: new[] { "PharmacyId", "Id" });

        migrationBuilder.AddColumn<int>(
            name: "ActiveVersionId",
            table: "BranchGatewaySettings",
            type: "int",
            nullable: true);

        migrationBuilder.AddColumn<bool>(
            name: "IsVerified",
            table: "BranchGatewaySettings",
            type: "bit",
            nullable: false,
            defaultValue: false);

        migrationBuilder.AddColumn<DateTime>(
            name: "VerifiedAt",
            table: "BranchGatewaySettings",
            type: "datetime2",
            nullable: true);

        migrationBuilder.AddColumn<int>(
            name: "GatewaySettingsVersionId",
            table: "PharmacyGatewayAttempts",
            type: "int",
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "GatewayEnvironment",
            table: "PharmacyGatewayAttempts",
            type: "nvarchar(20)",
            maxLength: 20,
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "MerchantIdentityFingerprint",
            table: "PharmacyGatewayAttempts",
            type: "nvarchar(64)",
            maxLength: 64,
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "ProviderType",
            table: "PharmacyGatewayAttempts",
            type: "nvarchar(30)",
            maxLength: 30,
            nullable: true);

        // Seed an initial immutable version for existing BranchGatewaySettings rows (unverified until probed).
        migrationBuilder.Sql("""
            INSERT INTO [BranchGatewaySettingsVersions]
                ([GatewaySettingsId], [PharmacyId], [Environment], [KeyId], [EncryptedKeySecret], [EncryptedWebhookSecret], [MerchantIdentityFingerprint], [IsVerified], [VerifiedAt], [IsActive], [CreatedAt])
            SELECT
                s.[Id],
                s.[PharmacyId],
                s.[Environment],
                s.[KeyId],
                s.[EncryptedKeySecret],
                s.[EncryptedWebhookSecret],
                LOWER(CONVERT(VARCHAR(64), HASHBYTES('SHA2_256', CONCAT(s.[Environment], ':', s.[KeyId])), 2)),
                0,
                NULL,
                1,
                s.[UpdatedAt]
            FROM [BranchGatewaySettings] s
            WHERE s.[KeyId] <> '' AND s.[EncryptedKeySecret] <> '';

            UPDATE s
            SET s.[ActiveVersionId] = v.[Id]
            FROM [BranchGatewaySettings] s
            INNER JOIN [BranchGatewaySettingsVersions] v
                ON v.[GatewaySettingsId] = s.[Id] AND v.[IsActive] = 1
            WHERE s.[ActiveVersionId] IS NULL;

            UPDATE a
            SET a.[ProviderType] = 'Cashfree'
            FROM [PharmacyGatewayAttempts] a
            WHERE (a.[CashfreeOrderId] IS NOT NULL OR a.[CashfreeLinkId] IS NOT NULL)
              AND a.[ProviderType] IS NULL;

            -- Backfill provenance ONLY when BranchGatewaySettings was not modified after the attempt was created.
            -- Ambiguous attempts (e.g., settings updated after attempt creation) remain NULL for admin reconciliation.
            UPDATE a
            SET a.[GatewaySettingsVersionId] = v.[Id],
                a.[GatewayEnvironment] = v.[Environment],
                a.[MerchantIdentityFingerprint] = v.[MerchantIdentityFingerprint]
            FROM [PharmacyGatewayAttempts] a
            INNER JOIN [BranchGatewaySettings] s ON s.[Id] = a.[GatewaySettingsId]
            INNER JOIN [BranchGatewaySettingsVersions] v ON v.[Id] = s.[ActiveVersionId]
            WHERE (a.[CashfreeOrderId] IS NOT NULL OR a.[CashfreeLinkId] IS NOT NULL)
              AND s.[UpdatedAt] <= a.[CreatedAt];
            """);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(name: "BranchGatewaySettingsVersions");

        migrationBuilder.DropColumn(name: "ActiveVersionId", table: "BranchGatewaySettings");
        migrationBuilder.DropColumn(name: "IsVerified", table: "BranchGatewaySettings");
        migrationBuilder.DropColumn(name: "VerifiedAt", table: "BranchGatewaySettings");

        migrationBuilder.DropColumn(name: "GatewaySettingsVersionId", table: "PharmacyGatewayAttempts");
        migrationBuilder.DropColumn(name: "GatewayEnvironment", table: "PharmacyGatewayAttempts");
        migrationBuilder.DropColumn(name: "MerchantIdentityFingerprint", table: "PharmacyGatewayAttempts");
        migrationBuilder.DropColumn(name: "ProviderType", table: "PharmacyGatewayAttempts");
    }
}
