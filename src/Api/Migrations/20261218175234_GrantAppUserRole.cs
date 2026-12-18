using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Ims.Api.Migrations
{
    /// <inheritdoc />
    public partial class GrantAppUserRole : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                DO $do$
                BEGIN
                    IF EXISTS (SELECT 1 FROM pg_roles WHERE rolname = 'app_user') THEN
                        EXECUTE 'GRANT USAGE ON SCHEMA identity, catalog, inventory, sales, purchase, accounting, sync, shared, reporting TO app_user';
                        EXECUTE 'GRANT SELECT, INSERT, UPDATE, DELETE ON ALL TABLES IN SCHEMA identity TO app_user';
                        EXECUTE 'GRANT SELECT, INSERT, UPDATE, DELETE ON ALL TABLES IN SCHEMA catalog TO app_user';
                        EXECUTE 'GRANT SELECT, INSERT, UPDATE, DELETE ON ALL TABLES IN SCHEMA inventory TO app_user';
                        EXECUTE 'GRANT SELECT, INSERT, UPDATE, DELETE ON ALL TABLES IN SCHEMA sales TO app_user';
                        EXECUTE 'GRANT SELECT, INSERT, UPDATE, DELETE ON ALL TABLES IN SCHEMA purchase TO app_user';
                        EXECUTE 'GRANT SELECT, INSERT, UPDATE, DELETE ON ALL TABLES IN SCHEMA accounting TO app_user';
                        EXECUTE 'GRANT SELECT, INSERT, UPDATE, DELETE ON ALL TABLES IN SCHEMA sync TO app_user';
                        EXECUTE 'GRANT SELECT, INSERT, UPDATE, DELETE ON ALL TABLES IN SCHEMA shared TO app_user';
                        EXECUTE 'GRANT SELECT ON ALL TABLES IN SCHEMA reporting TO app_user';
                        EXECUTE 'GRANT USAGE, SELECT ON ALL SEQUENCES IN SCHEMA identity, catalog, inventory, sales, purchase, accounting, sync, shared TO app_user';
                        EXECUTE 'GRANT EXECUTE ON FUNCTION identity.authenticate_lookup(text, text) TO app_user';
                        EXECUTE 'GRANT EXECUTE ON FUNCTION shared.list_org_ids() TO app_user';
                    END IF;
                END
                $do$;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                DO $do$
                BEGIN
                    IF EXISTS (SELECT 1 FROM pg_roles WHERE rolname = 'app_user') THEN
                        EXECUTE 'REVOKE ALL PRIVILEGES ON ALL TABLES IN SCHEMA identity, catalog, inventory, sales, purchase, accounting, sync, shared, reporting FROM app_user';
                        EXECUTE 'REVOKE ALL PRIVILEGES ON ALL SEQUENCES IN SCHEMA identity, catalog, inventory, sales, purchase, accounting, sync, shared FROM app_user';
                        EXECUTE 'REVOKE EXECUTE ON FUNCTION identity.authenticate_lookup(text, text) FROM app_user';
                        EXECUTE 'REVOKE EXECUTE ON FUNCTION shared.list_org_ids() FROM app_user';
                        EXECUTE 'REVOKE USAGE ON SCHEMA identity, catalog, inventory, sales, purchase, accounting, sync, shared, reporting FROM app_user';
                    END IF;
                END
                $do$;
                """);
        }
    }
}
