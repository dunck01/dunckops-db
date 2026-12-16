using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace DunckOps.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class RemoveCommercialLicensing : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "company_identity_providers");

            migrationBuilder.DropColumn(
                name: "AdvancedMetricsEnabled",
                table: "companies");

            migrationBuilder.DropColumn(
                name: "CommercialCompanyId",
                table: "companies");

            migrationBuilder.DropColumn(
                name: "CommercialLicenseId",
                table: "companies");

            migrationBuilder.DropColumn(
                name: "CustomAlertsEnabled",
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

            migrationBuilder.DropColumn(
                name: "StoredLicenseKey",
                table: "companies");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "AdvancedMetricsEnabled",
                table: "companies",
                type: "boolean",
                nullable: false,
                defaultValue: false);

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

            migrationBuilder.AddColumn<bool>(
                name: "CustomAlertsEnabled",
                table: "companies",
                type: "boolean",
                nullable: false,
                defaultValue: false);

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

            migrationBuilder.AddColumn<string>(
                name: "StoredLicenseKey",
                table: "companies",
                type: "text",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "company_identity_providers",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    client_secret_secret_id = table.Column<Guid>(type: "uuid", nullable: false),
                    company_id = table.Column<Guid>(type: "uuid", nullable: false),
                    authority_url = table.Column<string>(type: "text", nullable: false),
                    client_id = table.Column<string>(type: "text", nullable: false),
                    created_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    domain_hint = table.Column<string>(type: "text", nullable: false),
                    IsActive = table.Column<bool>(type: "boolean", nullable: false),
                    metadata_url = table.Column<string>(type: "text", nullable: true),
                    provider_name = table.Column<string>(type: "text", nullable: false),
                    updated_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_company_identity_providers", x => x.id);
                    table.ForeignKey(
                        name: "FK_company_identity_providers_companies_company_id",
                        column: x => x.company_id,
                        principalTable: "companies",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_company_identity_providers_secrets_client_secret_secret_id",
                        column: x => x.client_secret_secret_id,
                        principalTable: "secrets",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_company_identity_providers_client_secret_secret_id",
                table: "company_identity_providers",
                column: "client_secret_secret_id");

            migrationBuilder.CreateIndex(
                name: "IX_company_identity_providers_company_id",
                table: "company_identity_providers",
                column: "company_id",
                unique: true);
        }
    }
}
