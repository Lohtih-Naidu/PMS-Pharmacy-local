using System;
using AuthDemo.Data;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AuthDemo.Migrations;

[DbContext(typeof(AppDbContext))]
[Migration("20261215130000_AddPharmacistWorkspacePreferences")]
public sealed class AddPharmacistWorkspacePreferences : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "PharmacistWorkspacePreferences",
            columns: table => new
            {
                Id = table.Column<int>(type: "int", nullable: false)
                    .Annotation("SqlServer:Identity", "1, 1"),
                UserId = table.Column<int>(type: "int", nullable: false),
                ColorMode = table.Column<string>(type: "nvarchar(16)", maxLength: 16, nullable: false),
                ThemeId = table.Column<string>(type: "nvarchar(32)", maxLength: 32, nullable: false),
                CustomColor = table.Column<string>(type: "nvarchar(16)", maxLength: 16, nullable: true),
                Language = table.Column<string>(type: "nvarchar(10)", maxLength: 10, nullable: false),
                DefaultLandingPage = table.Column<string>(type: "nvarchar(120)", maxLength: 120, nullable: false),
                TableDensity = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false),
                ItemsPerPage = table.Column<int>(type: "int", nullable: false),
                ShowGreetingCard = table.Column<bool>(type: "bit", nullable: false),
                ShowQuickActions = table.Column<bool>(type: "bit", nullable: false),
                AutoRefreshDashboard = table.Column<bool>(type: "bit", nullable: false),
                HighlightUrgentAlerts = table.Column<bool>(type: "bit", nullable: false),
                UpdatedAt = table.Column<DateTime>(type: "datetime2", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_PharmacistWorkspacePreferences", x => x.Id);
            });

        migrationBuilder.CreateIndex(
            name: "IX_PharmacistWorkspacePreferences_UserId",
            table: "PharmacistWorkspacePreferences",
            column: "UserId",
            unique: true);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(name: "PharmacistWorkspacePreferences");
    }
}
