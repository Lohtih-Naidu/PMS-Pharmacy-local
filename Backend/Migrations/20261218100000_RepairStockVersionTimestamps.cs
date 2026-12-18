using AuthDemo.Data;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace AuthDemo.Migrations;

[DbContext(typeof(AppDbContext))]
[Migration("20261218100000_RepairStockVersionTimestamps")]
public sealed class RepairStockVersionTimestamps : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        // Legacy zero dates become DateTime.MinValue with ConvertZeroDateTime.
        // Comparing that value back to a zero timestamp matches no row, causing
        // a perpetual concurrency failure even when no stock was changed.
        foreach (var table in new[] { "Inventories", "MedicineBatches" })
        {
            migrationBuilder.Sql($"UPDATE `{table}` SET `RowVersion` = CURRENT_TIMESTAMP(6) WHERE `RowVersion` IS NULL OR CAST(`RowVersion` AS CHAR) LIKE '0000-%';");
            migrationBuilder.Sql($"ALTER TABLE `{table}` MODIFY COLUMN `RowVersion` timestamp(6) NOT NULL DEFAULT CURRENT_TIMESTAMP(6) ON UPDATE CURRENT_TIMESTAMP(6);");
        }
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        // Do not restore invalid timestamps or remove concurrency protection.
    }
}
