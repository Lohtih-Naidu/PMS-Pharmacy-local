using System;
using AuthDemo.Data;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AuthDemo.Migrations;

[DbContext(typeof(AppDbContext))]
[Migration("20261215123000_AddPharmacistNotificationPreferences")]
public sealed class AddPharmacistNotificationPreferences : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "PharmacistNotificationPreferences",
            columns: table => new
            {
                Id = table.Column<int>(type: "int", nullable: false)
                    .Annotation("SqlServer:Identity", "1, 1"),
                UserId = table.Column<int>(type: "int", nullable: false),
                NewPrescriptions = table.Column<bool>(type: "bit", nullable: false),
                PendingPrescriptions = table.Column<bool>(type: "bit", nullable: false),
                MedicineStock = table.Column<bool>(type: "bit", nullable: false),
                LowStock = table.Column<bool>(type: "bit", nullable: false),
                ExpiryAlerts = table.Column<bool>(type: "bit", nullable: false),
                PaymentNotifications = table.Column<bool>(type: "bit", nullable: false),
                ReturnNotifications = table.Column<bool>(type: "bit", nullable: false),
                SystemNotifications = table.Column<bool>(type: "bit", nullable: false),
                UpdatedAt = table.Column<DateTime>(type: "datetime2", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_PharmacistNotificationPreferences", x => x.Id);
            });

        migrationBuilder.CreateIndex(
            name: "IX_PharmacistNotificationPreferences_UserId",
            table: "PharmacistNotificationPreferences",
            column: "UserId",
            unique: true);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(name: "PharmacistNotificationPreferences");
    }
}
