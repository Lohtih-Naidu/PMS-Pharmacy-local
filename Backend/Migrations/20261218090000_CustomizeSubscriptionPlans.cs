using AuthDemo.Data;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace AuthDemo.Migrations;

[DbContext(typeof(AppDbContext))]
[Migration("20261218090000_CustomizeSubscriptionPlans")]
public sealed class CustomizeSubscriptionPlans : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<int>("PharmacistLimit", "PharmacySubscriptionPlans", type: "int", nullable: true);
        migrationBuilder.AddColumn<string>("Tagline", "PharmacySubscriptionPlans", type: "longtext", nullable: true);
        migrationBuilder.AddColumn<string>("Badge", "PharmacySubscriptionPlans", type: "longtext", nullable: true);
        migrationBuilder.AddColumn<string>("FeaturesJson", "PharmacySubscriptionPlans", type: "longtext", nullable: true);
        migrationBuilder.AddColumn<bool>("Popular", "PharmacySubscriptionPlans", type: "tinyint(1)", nullable: false, defaultValue: false);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        foreach (var column in new[] { "PharmacistLimit", "Tagline", "Badge", "FeaturesJson", "Popular" })
            migrationBuilder.DropColumn(column, "PharmacySubscriptionPlans");
    }
}
