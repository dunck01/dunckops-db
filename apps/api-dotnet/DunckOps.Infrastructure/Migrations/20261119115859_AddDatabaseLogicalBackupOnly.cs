using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace DunckOps.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddDatabaseLogicalBackupOnly : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "logical_backup_only",
                table: "database_instances",
                type: "boolean",
                nullable: false,
                defaultValue: false);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "logical_backup_only",
                table: "database_instances");
        }
    }
}
