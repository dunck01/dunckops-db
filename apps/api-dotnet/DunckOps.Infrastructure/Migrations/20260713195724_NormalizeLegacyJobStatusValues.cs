using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace DunckOps.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class NormalizeLegacyJobStatusValues : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                UPDATE backups
                SET status = CASE status
                    WHEN 6 THEN 2
                    WHEN 7 THEN 3
                    WHEN 8 THEN 4
                END
                WHERE status IN (6, 7, 8);
                """);

            migrationBuilder.Sql("""
                UPDATE restore_jobs
                SET status = CASE status
                    WHEN 6 THEN 2
                    WHEN 7 THEN 3
                    WHEN 8 THEN 4
                END
                WHERE status IN (6, 7, 8);
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
        }
    }
}
