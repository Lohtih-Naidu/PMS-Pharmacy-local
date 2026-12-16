using System;
using AuthDemo.Data;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AuthDemo.Migrations;

[DbContext(typeof(AppDbContext))]
[Migration("20261216100000_AddAdminAutomatedNotificationsAndOutbox")]
public sealed class AddAdminAutomatedNotificationsAndOutbox : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>(
            name: "NotificationType",
            table: "PharmacyNotifications",
            type: "nvarchar(40)",
            maxLength: 40,
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "Severity",
            table: "PharmacyNotifications",
            type: "nvarchar(20)",
            maxLength: 20,
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "ReferenceType",
            table: "PharmacyNotifications",
            type: "nvarchar(40)",
            maxLength: 40,
            nullable: true);

        migrationBuilder.AddColumn<int>(
            name: "ReferenceId",
            table: "PharmacyNotifications",
            type: "int",
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "DeduplicationKey",
            table: "PharmacyNotifications",
            type: "nvarchar(180)",
            maxLength: 180,
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "MetadataJson",
            table: "PharmacyNotifications",
            type: "nvarchar(max)",
            nullable: true);

        migrationBuilder.CreateIndex(
            name: "IX_PharmacyNotifications_DeduplicationKey_UserId",
            table: "PharmacyNotifications",
            columns: new[] { "DeduplicationKey", "UserId" },
            unique: true,
            filter: "[DeduplicationKey] IS NOT NULL AND [UserId] IS NOT NULL");

        migrationBuilder.CreateTable(
            name: "AdminNotificationSettings",
            columns: table => new
            {
                Id = table.Column<int>(type: "int", nullable: false)
                    .Annotation("SqlServer:Identity", "1, 1"),
                AdminId = table.Column<int>(type: "int", nullable: false),
                LowStockInApp = table.Column<bool>(type: "bit", nullable: false),
                LowStockEmail = table.Column<bool>(type: "bit", nullable: false),
                OutOfStockInApp = table.Column<bool>(type: "bit", nullable: false),
                OutOfStockEmail = table.Column<bool>(type: "bit", nullable: false),
                NearExpiryInApp = table.Column<bool>(type: "bit", nullable: false),
                NearExpiryEmail = table.Column<bool>(type: "bit", nullable: false),
                ExpiredStockInApp = table.Column<bool>(type: "bit", nullable: false),
                ExpiredStockEmail = table.Column<bool>(type: "bit", nullable: false),
                PurchaseOrderInApp = table.Column<bool>(type: "bit", nullable: false),
                PurchaseOrderEmail = table.Column<bool>(type: "bit", nullable: false),
                StockTransferInApp = table.Column<bool>(type: "bit", nullable: false),
                StockTransferEmail = table.Column<bool>(type: "bit", nullable: false),
                ExpiryWarningDays = table.Column<int>(type: "int", nullable: false),
                UpdatedAt = table.Column<DateTime>(type: "datetime2", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_AdminNotificationSettings", x => x.Id);
            });

        migrationBuilder.CreateIndex(
            name: "IX_AdminNotificationSettings_AdminId",
            table: "AdminNotificationSettings",
            column: "AdminId",
            unique: true);

        migrationBuilder.CreateTable(
            name: "NotificationEmailOutboxes",
            columns: table => new
            {
                Id = table.Column<int>(type: "int", nullable: false)
                    .Annotation("SqlServer:Identity", "1, 1"),
                DeduplicationKey = table.Column<string>(type: "nvarchar(180)", maxLength: 180, nullable: false),
                RecipientUserId = table.Column<int>(type: "int", nullable: false),
                RecipientEmail = table.Column<string>(type: "nvarchar(256)", maxLength: 256, nullable: false),
                PharmacyId = table.Column<int>(type: "int", nullable: false),
                BranchId = table.Column<int>(type: "int", nullable: true),
                NotificationType = table.Column<string>(type: "nvarchar(40)", maxLength: 40, nullable: false),
                Severity = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false),
                Subject = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                HtmlBody = table.Column<string>(type: "nvarchar(max)", nullable: false),
                Status = table.Column<string>(type: "nvarchar(16)", maxLength: 16, nullable: false),
                AttemptCount = table.Column<int>(type: "int", nullable: false),
                LastError = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: true),
                NextAttemptAt = table.Column<DateTime>(type: "datetime2", nullable: false),
                CreatedAt = table.Column<DateTime>(type: "datetime2", nullable: false),
                SentAt = table.Column<DateTime>(type: "datetime2", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_NotificationEmailOutboxes", x => x.Id);
            });

        migrationBuilder.CreateIndex(
            name: "IX_NotificationEmailOutboxes_DeduplicationKey",
            table: "NotificationEmailOutboxes",
            column: "DeduplicationKey",
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_NotificationEmailOutboxes_Status_NextAttemptAt",
            table: "NotificationEmailOutboxes",
            columns: new[] { "Status", "NextAttemptAt" });
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(name: "NotificationEmailOutboxes");
        migrationBuilder.DropTable(name: "AdminNotificationSettings");

        migrationBuilder.DropIndex(
            name: "IX_PharmacyNotifications_DeduplicationKey_UserId",
            table: "PharmacyNotifications");

        migrationBuilder.DropColumn(name: "MetadataJson", table: "PharmacyNotifications");
        migrationBuilder.DropColumn(name: "DeduplicationKey", table: "PharmacyNotifications");
        migrationBuilder.DropColumn(name: "ReferenceId", table: "PharmacyNotifications");
        migrationBuilder.DropColumn(name: "ReferenceType", table: "PharmacyNotifications");
        migrationBuilder.DropColumn(name: "Severity", table: "PharmacyNotifications");
        migrationBuilder.DropColumn(name: "NotificationType", table: "PharmacyNotifications");
    }
}
