using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace DunckOps.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddCassandraEngineSource : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "ck_engine_source_identity",
                table: "engine_sources");

            migrationBuilder.AddCheckConstraint(
                name: "ck_engine_source_identity",
                table: "engine_sources",
                sql: "(\"Engine\" = 'sqlserver' AND \"Scope\" = 'database' AND length(\"DatabaseName\") > 0) OR (\"Engine\" IN ('mysql','mariadb','mongodb','oracle','cassandra') AND \"Scope\" = 'instance' AND \"DatabaseName\" = '')");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "ck_engine_source_identity",
                table: "engine_sources");

            migrationBuilder.AddCheckConstraint(
                name: "ck_engine_source_identity",
                table: "engine_sources",
                sql: "(\"Engine\" = 'sqlserver' AND \"Scope\" = 'database' AND length(\"DatabaseName\") > 0) OR (\"Engine\" IN ('mysql','mariadb','mongodb','oracle') AND \"Scope\" = 'instance' AND \"DatabaseName\" = '')");
        }
    }
}
