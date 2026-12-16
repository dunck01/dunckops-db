using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace DunckOps.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddLicenseFieldsToCompany : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "CommercialCompanyId",
                table: "companies",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "CommercialLicenseId",
                table: "companies",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "HostFingerprint",
                table: "companies",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "LastLicenseValidationAt",
                table: "companies",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "LicenseGraceUntil",
                table: "companies",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "LicenseToken",
                table: "companies",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "LicenseValidUntil",
                table: "companies",
                type: "timestamp with time zone",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "CommercialCompanyId",
                table: "companies");

            migrationBuilder.DropColumn(
                name: "CommercialLicenseId",
                table: "companies");

            migrationBuilder.DropColumn(
                name: "HostFingerprint",
                table: "companies");

            migrationBuilder.DropColumn(
                name: "LastLicenseValidationAt",
                table: "companies");

            migrationBuilder.DropColumn(
                name: "LicenseGraceUntil",
                table: "companies");

            migrationBuilder.DropColumn(
                name: "LicenseToken",
                table: "companies");

            migrationBuilder.DropColumn(
                name: "LicenseValidUntil",
                table: "companies");
        }
    }
}
