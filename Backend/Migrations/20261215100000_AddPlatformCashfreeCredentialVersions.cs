using System;
using AuthDemo.Data;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AuthDemo.Migrations;

[DbContext(typeof(AppDbContext))]
[Migration("20261215100000_AddPlatformCashfreeCredentialVersions")]
public sealed class AddPlatformCashfreeCredentialVersions : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "PlatformCashfreeCredentialVersions",
            columns: table => new
            {
                Id = table.Column<int>(type: "int", nullable: false)
                    .Annotation("SqlServer:Identity", "1, 1"),
                Environment = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false),
                AppId = table.Column<string>(type: "nvarchar(120)", maxLength: 120, nullable: false),
                EncryptedSecret = table.Column<string>(type: "nvarchar(max)", nullable: false),
                IsActive = table.Column<bool>(type: "bit", nullable: false),
                CreatedAt = table.Column<DateTime>(type: "datetime2", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_PlatformCashfreeCredentialVersions", x => x.Id);
            });

        migrationBuilder.CreateTable(
            name: "PlatformSubscriptionWebhookEvents",
            columns: table => new
            {
                Id = table.Column<int>(type: "int", nullable: false)
                    .Annotation("SqlServer:Identity", "1, 1"),
                EventId = table.Column<string>(type: "nvarchar(160)", maxLength: 160, nullable: false),
                EventType = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                OrderId = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: true),
                ProcessedAt = table.Column<DateTime>(type: "datetime2", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_PlatformSubscriptionWebhookEvents", x => x.Id);
            });

        migrationBuilder.CreateIndex(
            name: "IX_PlatformSubscriptionWebhookEvents_EventId",
            table: "PlatformSubscriptionWebhookEvents",
            column: "EventId",
            unique: true);

        migrationBuilder.AddColumn<int>(
            name: "ActivePlatformCredentialVersionId",
            table: "PharmacyPaymentProfiles",
            type: "int",
            nullable: true);

        migrationBuilder.AddColumn<int>(
            name: "PlatformCredentialVersionId",
            table: "PharmacySubscriptionRequests",
            type: "int",
            nullable: true);

        migrationBuilder.CreateIndex(
            name: "IX_PharmacySubscriptionRequests_PlatformCredentialVersionId",
            table: "PharmacySubscriptionRequests",
            column: "PlatformCredentialVersionId");

        migrationBuilder.AddForeignKey(
            name: "FK_PharmacySubscriptionRequests_PlatformCashfreeCredentialVersions_PlatformCredentialVersionId",
            table: "PharmacySubscriptionRequests",
            column: "PlatformCredentialVersionId",
            principalTable: "PlatformCashfreeCredentialVersions",
            principalColumn: "Id",
            onDelete: ReferentialAction.Restrict);

        // Backfill an initial immutable version if PharmacyId = 0 already has saved credentials.
        migrationBuilder.Sql("""
            IF EXISTS (
                SELECT 1
                FROM [PharmacyPaymentProfiles]
                WHERE [PharmacyId] = 0
                  AND [PlatformAppId] IS NOT NULL
                  AND [PlatformEnvironment] IN ('Test', 'Live')
                  AND [EncryptedPlatformSecret] IS NOT NULL
                  AND [ActivePlatformCredentialVersionId] IS NULL
            )
            BEGIN
                INSERT INTO [PlatformCashfreeCredentialVersions] ([Environment], [AppId], [EncryptedSecret], [IsActive], [CreatedAt])
                SELECT [PlatformEnvironment], [PlatformAppId], [EncryptedPlatformSecret], 1, COALESCE([UpdatedAt], SYSUTCDATETIME())
                FROM [PharmacyPaymentProfiles]
                WHERE [PharmacyId] = 0;

                UPDATE [PharmacyPaymentProfiles]
                SET [ActivePlatformCredentialVersionId] = SCOPE_IDENTITY()
                WHERE [PharmacyId] = 0;
            END
            """);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropForeignKey(
            name: "FK_PharmacySubscriptionRequests_PlatformCashfreeCredentialVersions_PlatformCredentialVersionId",
            table: "PharmacySubscriptionRequests");

        migrationBuilder.DropIndex(
            name: "IX_PharmacySubscriptionRequests_PlatformCredentialVersionId",
            table: "PharmacySubscriptionRequests");

        migrationBuilder.DropColumn(
            name: "PlatformCredentialVersionId",
            table: "PharmacySubscriptionRequests");

        migrationBuilder.DropColumn(
            name: "ActivePlatformCredentialVersionId",
            table: "PharmacyPaymentProfiles");

        migrationBuilder.DropTable(
            name: "PlatformSubscriptionWebhookEvents");

        migrationBuilder.DropTable(
            name: "PlatformCashfreeCredentialVersions");
    }
}
