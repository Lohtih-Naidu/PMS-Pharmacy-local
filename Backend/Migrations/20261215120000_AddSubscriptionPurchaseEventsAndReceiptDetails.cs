using System;
using AuthDemo.Data;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AuthDemo.Migrations;

[DbContext(typeof(AppDbContext))]
[Migration("20261215120000_AddSubscriptionPurchaseEventsAndReceiptDetails")]
public sealed class AddSubscriptionPurchaseEventsAndReceiptDetails : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<long>(
            name: "PaidAmountPaise",
            table: "PharmacySubscriptionRequests",
            type: "bigint",
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "PaymentCurrency",
            table: "PharmacySubscriptionRequests",
            type: "nvarchar(10)",
            maxLength: 10,
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "GatewayPaymentId",
            table: "PharmacySubscriptionRequests",
            type: "nvarchar(100)",
            maxLength: 100,
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "PaymentMethod",
            table: "PharmacySubscriptionRequests",
            type: "nvarchar(50)",
            maxLength: 50,
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "PaymentProvider",
            table: "PharmacySubscriptionRequests",
            type: "nvarchar(32)",
            maxLength: 32,
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "PaymentEnvironment",
            table: "PharmacySubscriptionRequests",
            type: "nvarchar(20)",
            maxLength: 20,
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "ProviderPaymentStatus",
            table: "PharmacySubscriptionRequests",
            type: "nvarchar(32)",
            maxLength: 32,
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "ReconciliationStatus",
            table: "PharmacySubscriptionRequests",
            type: "nvarchar(32)",
            maxLength: 32,
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "Category",
            table: "PharmacyNotifications",
            type: "nvarchar(64)",
            maxLength: 64,
            nullable: true);

        migrationBuilder.AddColumn<int>(
            name: "SubscriptionRequestId",
            table: "PharmacyNotifications",
            type: "int",
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "EventKey",
            table: "PharmacyNotifications",
            type: "nvarchar(160)",
            maxLength: 160,
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "SenderLabel",
            table: "PharmacyNotifications",
            type: "nvarchar(120)",
            maxLength: 120,
            nullable: true);

        migrationBuilder.CreateIndex(
            name: "IX_PharmacyNotifications_EventKey_UserId",
            table: "PharmacyNotifications",
            columns: new[] { "EventKey", "UserId" },
            unique: true,
            filter: "[EventKey] IS NOT NULL AND [UserId] IS NOT NULL");

        migrationBuilder.CreateTable(
            name: "SubscriptionPurchaseEventOutboxes",
            columns: table => new
            {
                Id = table.Column<int>(type: "int", nullable: false)
                    .Annotation("SqlServer:Identity", "1, 1"),
                EventKey = table.Column<string>(type: "nvarchar(160)", maxLength: 160, nullable: false),
                SubscriptionRequestId = table.Column<int>(type: "int", nullable: false),
                EventType = table.Column<string>(type: "nvarchar(32)", maxLength: 32, nullable: false),
                ConfirmedPaymentId = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                PaidAmountPaise = table.Column<long>(type: "bigint", nullable: false),
                Currency = table.Column<string>(type: "nvarchar(10)", maxLength: 10, nullable: false),
                PaymentMethod = table.Column<string>(type: "nvarchar(50)", maxLength: 50, nullable: true),
                PaymentProvider = table.Column<string>(type: "nvarchar(32)", maxLength: 32, nullable: false),
                PaymentEnvironment = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false),
                PaidAt = table.Column<DateTime>(type: "datetime2", nullable: false),
                IsHistoricalBackfill = table.Column<bool>(type: "bit", nullable: false),
                Status = table.Column<string>(type: "nvarchar(16)", maxLength: 16, nullable: false),
                AttemptCount = table.Column<int>(type: "int", nullable: false),
                LastError = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: true),
                NextAttemptAt = table.Column<DateTime>(type: "datetime2", nullable: false),
                CreatedAt = table.Column<DateTime>(type: "datetime2", nullable: false),
                DeliveredAt = table.Column<DateTime>(type: "datetime2", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_SubscriptionPurchaseEventOutboxes", x => x.Id);
            });

        migrationBuilder.CreateIndex(
            name: "IX_SubscriptionPurchaseEventOutboxes_EventKey",
            table: "SubscriptionPurchaseEventOutboxes",
            column: "EventKey",
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_SubscriptionPurchaseEventOutboxes_Status_NextAttemptAt",
            table: "SubscriptionPurchaseEventOutboxes",
            columns: new[] { "Status", "NextAttemptAt" });

        migrationBuilder.CreateIndex(
            name: "IX_SubscriptionPurchaseEventOutboxes_SubscriptionRequestId",
            table: "SubscriptionPurchaseEventOutboxes",
            column: "SubscriptionRequestId");
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(name: "SubscriptionPurchaseEventOutboxes");

        migrationBuilder.DropIndex(
            name: "IX_PharmacyNotifications_EventKey_UserId",
            table: "PharmacyNotifications");

        migrationBuilder.DropColumn(name: "Category", table: "PharmacyNotifications");
        migrationBuilder.DropColumn(name: "SubscriptionRequestId", table: "PharmacyNotifications");
        migrationBuilder.DropColumn(name: "EventKey", table: "PharmacyNotifications");
        migrationBuilder.DropColumn(name: "SenderLabel", table: "PharmacyNotifications");

        migrationBuilder.DropColumn(name: "PaidAmountPaise", table: "PharmacySubscriptionRequests");
        migrationBuilder.DropColumn(name: "PaymentCurrency", table: "PharmacySubscriptionRequests");
        migrationBuilder.DropColumn(name: "GatewayPaymentId", table: "PharmacySubscriptionRequests");
        migrationBuilder.DropColumn(name: "PaymentMethod", table: "PharmacySubscriptionRequests");
        migrationBuilder.DropColumn(name: "PaymentProvider", table: "PharmacySubscriptionRequests");
        migrationBuilder.DropColumn(name: "PaymentEnvironment", table: "PharmacySubscriptionRequests");
        migrationBuilder.DropColumn(name: "ProviderPaymentStatus", table: "PharmacySubscriptionRequests");
        migrationBuilder.DropColumn(name: "ReconciliationStatus", table: "PharmacySubscriptionRequests");
    }
}
