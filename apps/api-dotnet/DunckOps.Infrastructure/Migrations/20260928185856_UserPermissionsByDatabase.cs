using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace DunckOps.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class UserPermissionsByDatabase : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "database_access_json",
                table: "user_invites",
                type: "text",
                nullable: true);

            migrationBuilder.Sql(
                """
                WITH raw_grants AS (
                    SELECT da.id, member.role,
                        CASE
                            WHEN ltrim(da.permissions) LIKE '[%' THEN da.permissions::jsonb
                            ELSE jsonb_build_array(btrim(da.permissions, '"'))
                        END AS permissions
                    FROM database_access da
                    JOIN company_members member ON member.company_id = da.company_id AND member.user_id = da.user_id
                    WHERE member.role IN (2, 3)
                ), normalized_grants AS (
                    SELECT grants.id,
                        array_agg(DISTINCT CASE lower(permission.value)
                            WHEN 'view' THEN 'database:view'
                            WHEN 'database:view' THEN 'database:view'
                            WHEN 'test_connection' THEN 'test_connection'
                            WHEN 'view_backups' THEN 'backup:view'
                            WHEN 'backup:view' THEN 'backup:view'
                            WHEN 'backup' THEN 'backup:trigger'
                            WHEN 'run_backup' THEN 'backup:trigger'
                            WHEN 'backup:trigger' THEN 'backup:trigger'
                            WHEN 'view_pitr' THEN 'pitr:view'
                            WHEN 'pitr:view' THEN 'pitr:view'
                            WHEN 'restore' THEN 'pitr:restore'
                            WHEN 'run_restore' THEN 'pitr:restore'
                            WHEN 'pitr:restore' THEN 'pitr:restore'
                            WHEN 'view_audit_logs' THEN 'audit:view'
                            WHEN 'audit:view' THEN 'audit:view'
                            WHEN 'query' THEN 'data:read'
                            WHEN 'run_query' THEN 'data:read'
                            WHEN 'data:read' THEN 'data:read'
                            WHEN 'data:write' THEN 'data:write'
                            WHEN 'data:schema' THEN 'data:schema'
                            WHEN 'standby:manage' THEN 'standby:manage'
                            WHEN 'standby:promote' THEN 'standby:promote'
                            ELSE NULL
                        END) FILTER (WHERE
                            CASE lower(permission.value)
                                WHEN 'view' THEN 'database:view'
                                WHEN 'database:view' THEN 'database:view'
                                WHEN 'test_connection' THEN 'test_connection'
                                WHEN 'view_backups' THEN 'backup:view'
                                WHEN 'backup:view' THEN 'backup:view'
                                WHEN 'backup' THEN 'backup:trigger'
                                WHEN 'run_backup' THEN 'backup:trigger'
                                WHEN 'backup:trigger' THEN 'backup:trigger'
                                WHEN 'view_pitr' THEN 'pitr:view'
                                WHEN 'pitr:view' THEN 'pitr:view'
                                WHEN 'restore' THEN 'pitr:restore'
                                WHEN 'run_restore' THEN 'pitr:restore'
                                WHEN 'pitr:restore' THEN 'pitr:restore'
                                WHEN 'view_audit_logs' THEN 'audit:view'
                                WHEN 'audit:view' THEN 'audit:view'
                                WHEN 'query' THEN 'data:read'
                                WHEN 'run_query' THEN 'data:read'
                                WHEN 'data:read' THEN 'data:read'
                                WHEN 'data:write' THEN 'data:write'
                                WHEN 'data:schema' THEN 'data:schema'
                                WHEN 'standby:manage' THEN 'standby:manage'
                                WHEN 'standby:promote' THEN 'standby:promote'
                                ELSE NULL
                            END = ANY(CASE grants.role
                                WHEN 3 THEN ARRAY['database:view', 'backup:view', 'pitr:view']
                                ELSE ARRAY['database:view', 'test_connection', 'backup:view', 'backup:trigger', 'pitr:view', 'pitr:restore', 'audit:view', 'data:read', 'data:write', 'data:schema', 'standby:manage', 'standby:promote']
                            END)) AS permissions
                    FROM raw_grants grants
                    CROSS JOIN LATERAL jsonb_array_elements_text(grants.permissions) AS permission(value)
                    GROUP BY grants.id
                )
                UPDATE database_access da
                SET permissions = COALESCE(to_jsonb(normalized.permissions), '[]'::jsonb)::text
                FROM normalized_grants normalized
                WHERE da.id = normalized.id;

                UPDATE database_access da
                SET permissions = (
                    SELECT to_jsonb(array_agg(DISTINCT permission))::text
                    FROM (
                        SELECT jsonb_array_elements_text(da.permissions::jsonb) AS permission
                        UNION
                        SELECT 'database:view'
                        WHERE jsonb_array_length(da.permissions::jsonb) > 0
                    ) effective_permissions
                )
                FROM company_members member
                WHERE member.company_id = da.company_id
                    AND member.user_id = da.user_id
                    AND member.role IN (2, 3);
                """);

            migrationBuilder.Sql(
                """
                UPDATE database_access da
                SET permissions = (
                    SELECT to_jsonb(array_agg(DISTINCT permission))::text
                    FROM (
                        SELECT jsonb_array_elements_text(da.permissions::jsonb) AS permission
                        UNION
                        SELECT unnest(CASE member.role
                            WHEN 3 THEN ARRAY['database:view', 'backup:view', 'pitr:view']
                            ELSE ARRAY['database:view', 'test_connection', 'backup:view', 'backup:trigger', 'pitr:view', 'standby:manage']
                        END) AS permission
                    ) effective_permissions
                )
                FROM company_members member
                WHERE member.company_id = da.company_id
                    AND member.user_id = da.user_id
                    AND member.role IN (2, 3)
                    AND member.access_scope = 0;

                INSERT INTO database_access
                    (id, company_id, user_id, database_instance_id, permissions, "IsActive", created_at, updated_at)
                SELECT md5(member.user_id::text || ':' || database.id::text)::uuid,
                    member.company_id,
                    member.user_id,
                    database.id,
                    to_jsonb(CASE member.role
                        WHEN 3 THEN ARRAY['database:view', 'backup:view', 'pitr:view']
                        ELSE ARRAY['database:view', 'test_connection', 'backup:view', 'backup:trigger', 'pitr:view', 'standby:manage']
                    END)::text,
                    true,
                    now(),
                    NULL
                FROM company_members member
                JOIN database_instances database ON database.company_id = member.company_id
                WHERE member.role IN (2, 3)
                    AND member.access_scope = 0
                    AND NOT EXISTS (
                        SELECT 1 FROM database_access existing
                        WHERE existing.company_id = member.company_id
                            AND existing.user_id = member.user_id
                            AND existing.database_instance_id = database.id
                            AND existing."IsActive"
                    );

                UPDATE company_members
                SET role = 2, access_scope = 1
                WHERE role IN (2, 3);

                UPDATE user_invites SET "Role" = 2 WHERE "Role" = 3;
                UPDATE api_keys SET role = 2 WHERE role = 3;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "database_access_json",
                table: "user_invites");
        }
    }
}
