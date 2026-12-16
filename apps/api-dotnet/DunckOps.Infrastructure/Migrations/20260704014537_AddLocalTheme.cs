using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace DunckOps.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddLocalTheme : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<float>(
                name: "ThemePrimaryHue",
                table: "companies",
                type: "real",
                nullable: true);

            migrationBuilder.AddColumn<float>(
                name: "ThemePrimarySaturation",
                table: "companies",
                type: "real",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "ThemePrimaryHue",
                table: "companies");

            migrationBuilder.DropColumn(
                name: "ThemePrimarySaturation",
                table: "companies");
        }
    }
}
