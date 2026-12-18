using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AuthDemo.Migrations
{
    /// <inheritdoc />
    public partial class AddReturnSecondCheckAudit : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTime>(
                name: "SecondCheckAt",
                table: "PharmacyPatientReturnRequests",
                type: "datetime(6)",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "SecondCheckByUserId",
                table: "PharmacyPatientReturnRequests",
                type: "int",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "SecondCheckConfirmed",
                table: "PharmacyPatientReturnRequests",
                type: "tinyint(1)",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<string>(
                name: "SecondCheckLineIdsJson",
                table: "PharmacyPatientReturnRequests",
                type: "varchar(1000)",
                maxLength: 1000,
                nullable: true)
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.AddColumn<string>(
                name: "SecondCheckVersion",
                table: "PharmacyPatientReturnRequests",
                type: "varchar(100)",
                maxLength: 100,
                nullable: true)
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.AddColumn<long>(
                name: "Version",
                table: "PharmacyPatientReturnRequests",
                type: "bigint",
                nullable: false,
                defaultValue: 0L);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "SecondCheckAt",
                table: "PharmacyPatientReturnRequests");

            migrationBuilder.DropColumn(
                name: "SecondCheckByUserId",
                table: "PharmacyPatientReturnRequests");

            migrationBuilder.DropColumn(
                name: "SecondCheckConfirmed",
                table: "PharmacyPatientReturnRequests");

            migrationBuilder.DropColumn(
                name: "SecondCheckLineIdsJson",
                table: "PharmacyPatientReturnRequests");

            migrationBuilder.DropColumn(
                name: "SecondCheckVersion",
                table: "PharmacyPatientReturnRequests");

            migrationBuilder.DropColumn(
                name: "Version",
                table: "PharmacyPatientReturnRequests");
        }
    }
}
