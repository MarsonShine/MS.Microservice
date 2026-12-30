using Microsoft.EntityFrameworkCore.Migrations;

namespace MS.Microservice.Persistence.EFCore.Migrations.Activation;

public partial class AddRolePermissionRevision : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        // 运维脚本和 EF 都可能修改授权。版本和变更一起提交，回滚后不能复用未提交的缓存键。
        migrationBuilder.Sql("""
            CREATE TABLE fz_platform_activation."RolePermissionRevision" (
                "Singleton" boolean PRIMARY KEY DEFAULT true CHECK ("Singleton"),
                "Revision" uuid NOT NULL DEFAULT gen_random_uuid()
            );
            INSERT INTO fz_platform_activation."RolePermissionRevision" DEFAULT VALUES;

            CREATE FUNCTION fz_platform_activation.refresh_role_permissions()
            RETURNS trigger LANGUAGE plpgsql AS $refresh$
            BEGIN
                UPDATE fz_platform_activation."RolePermissionRevision" SET "Revision" = gen_random_uuid();
                RETURN NULL;
            END;
            $refresh$;

            CREATE TRIGGER refresh_role_permissions
            AFTER INSERT OR UPDATE OR DELETE OR TRUNCATE ON fz_platform_activation."RoleActions"
            FOR EACH STATEMENT EXECUTE FUNCTION fz_platform_activation.refresh_role_permissions();

            CREATE TRIGGER refresh_action_paths
            AFTER UPDATE OF "Path" OR DELETE OR TRUNCATE ON fz_platform_activation."Actions"
            FOR EACH STATEMENT EXECUTE FUNCTION fz_platform_activation.refresh_role_permissions();
            """);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            DROP TRIGGER refresh_action_paths ON fz_platform_activation."Actions";
            DROP TRIGGER refresh_role_permissions ON fz_platform_activation."RoleActions";
            DROP FUNCTION fz_platform_activation.refresh_role_permissions();
            DROP TABLE fz_platform_activation."RolePermissionRevision";
            """);
    }
}
