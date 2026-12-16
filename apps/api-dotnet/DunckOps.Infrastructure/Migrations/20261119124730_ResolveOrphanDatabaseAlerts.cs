using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace DunckOps.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class ResolveOrphanDatabaseAlerts : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Alerts of databases deleted before deletion resolved them stayed open forever.
            migrationBuilder.Sql("UPDATE alerts SET resolved_at = now(), resolution_reason = 'Banco excluído.' " +
                "WHERE resource_type = 'database' AND resolved_at IS NULL " +
                "AND NOT EXISTS (SELECT 1 FROM database_instances d WHERE d.id = alerts.resource_id);");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {

        }
    }
}
