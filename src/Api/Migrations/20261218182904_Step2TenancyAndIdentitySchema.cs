using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Ims.Api.Migrations
{
    /// <inheritdoc />
    public partial class Step2TenancyAndIdentitySchema : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("DROP FUNCTION IF EXISTS identity.authenticate_lookup(text, text);");

            migrationBuilder.DropPrimaryKey(
                name: "PK_store_settings",
                schema: "identity",
                table: "store_settings");

            migrationBuilder.DropIndex(
                name: "IX_store_settings_org_id",
                schema: "identity",
                table: "store_settings");

            migrationBuilder.RenameColumn(
                name: "is_active",
                schema: "identity",
                table: "users",
                newName: "active");

            migrationBuilder.RenameColumn(
                name: "default_branch_id",
                schema: "identity",
                table: "users",
                newName: "branch_id");

            migrationBuilder.AddColumn<bool>(
                name: "allow_negative",
                schema: "inventory",
                table: "warehouses",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.CreateTable(
                name: "devices",
                schema: "identity",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    org_id = table.Column<Guid>(type: "uuid", nullable: false),
                    branch_id = table.Column<Guid>(type: "uuid", nullable: false),
                    name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    token_hash = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_devices", x => x.id);
                    table.ForeignKey(
                        name: "FK_devices_branches_branch_id",
                        column: x => x.branch_id,
                        principalSchema: "identity",
                        principalTable: "branches",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_devices_organizations_org_id",
                        column: x => x.org_id,
                        principalSchema: "identity",
                        principalTable: "organizations",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "roles",
                schema: "identity",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    org_id = table.Column<Guid>(type: "uuid", nullable: false),
                    name = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    permissions = table.Column<string>(type: "jsonb", nullable: false, defaultValueSql: "'[]'::jsonb")
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_roles", x => x.id);
                    table.ForeignKey(
                        name: "FK_roles_organizations_org_id",
                        column: x => x.org_id,
                        principalSchema: "identity",
                        principalTable: "organizations",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.AddColumn<Guid>(
                name: "role_id",
                schema: "identity",
                table: "users",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "payment_methods",
                schema: "identity",
                table: "store_settings",
                type: "jsonb",
                nullable: false,
                defaultValueSql: "'[]'::jsonb");

            // Preserve existing role names, settings and refresh/user data when upgrading an existing database.
            migrationBuilder.Sql("""
                INSERT INTO identity.roles (id, org_id, name, permissions)
                SELECT gen_random_uuid(),
                       u.org_id,
                       u.role,
                       CASE u.role
                           WHEN 'admin' THEN '["admin.manage","catalog.read","catalog.manage","inventory.read","inventory.adjust","sales.sell","sales.read","sales.void","sales.price_override","purchase.read","purchase.manage","accounting.read","reports.read","sync.manage"]'::jsonb
                           WHEN 'manager' THEN '["catalog.read","catalog.manage","inventory.read","inventory.adjust","sales.sell","sales.read","sales.void","sales.price_override","purchase.read","purchase.manage","accounting.read","reports.read","sync.manage"]'::jsonb
                           WHEN 'cashier' THEN '["catalog.read","sales.sell","sales.read","sync.manage"]'::jsonb
                           ELSE '[]'::jsonb
                       END
                FROM (SELECT DISTINCT org_id, role FROM identity.users) AS u;

                UPDATE identity.users AS u
                SET role_id = r.id
                FROM identity.roles AS r
                WHERE r.org_id = u.org_id AND r.name = u.role;

                UPDATE identity.store_settings
                SET payment_methods = COALESCE(to_jsonb(enabled_payment_methods), '[]'::jsonb);
                """);

            migrationBuilder.AlterColumn<Guid>(
                name: "role_id",
                schema: "identity",
                table: "users",
                type: "uuid",
                nullable: false,
                oldClrType: typeof(Guid),
                oldType: "uuid",
                oldNullable: true);

            migrationBuilder.DropColumn(
                name: "role",
                schema: "identity",
                table: "users");

            migrationBuilder.DropColumn(
                name: "id",
                schema: "identity",
                table: "store_settings");

            migrationBuilder.DropColumn(
                name: "enabled_payment_methods",
                schema: "identity",
                table: "store_settings");

            migrationBuilder.AlterColumn<int>(
                name: "receipt_width_mm",
                schema: "identity",
                table: "store_settings",
                type: "integer",
                nullable: false,
                defaultValue: 80,
                oldClrType: typeof(int),
                oldType: "integer");

            migrationBuilder.AlterColumn<bool>(
                name: "allow_negative_stock",
                schema: "identity",
                table: "store_settings",
                type: "boolean",
                nullable: false,
                defaultValue: false,
                oldClrType: typeof(bool),
                oldType: "boolean");

            migrationBuilder.AlterColumn<bool>(
                name: "setup_complete",
                schema: "identity",
                table: "organizations",
                type: "boolean",
                nullable: false,
                defaultValue: false,
                oldClrType: typeof(bool),
                oldType: "boolean");

            migrationBuilder.AddPrimaryKey(
                name: "PK_store_settings",
                schema: "identity",
                table: "store_settings",
                column: "org_id");

            migrationBuilder.CreateIndex(
                name: "IX_users_branch_id",
                schema: "identity",
                table: "users",
                column: "branch_id");

            migrationBuilder.CreateIndex(
                name: "IX_users_role_id",
                schema: "identity",
                table: "users",
                column: "role_id");

            migrationBuilder.CreateIndex(
                name: "IX_refresh_tokens_user_id",
                schema: "identity",
                table: "refresh_tokens",
                column: "user_id");

            migrationBuilder.CreateIndex(
                name: "IX_devices_branch_id",
                schema: "identity",
                table: "devices",
                column: "branch_id");

            migrationBuilder.CreateIndex(
                name: "IX_devices_org_id_branch_id",
                schema: "identity",
                table: "devices",
                columns: new[] { "org_id", "branch_id" });

            migrationBuilder.CreateIndex(
                name: "IX_devices_org_id_token_hash",
                schema: "identity",
                table: "devices",
                columns: new[] { "org_id", "token_hash" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_roles_org_id_name",
                schema: "identity",
                table: "roles",
                columns: new[] { "org_id", "name" },
                unique: true);

            migrationBuilder.AddForeignKey(
                name: "FK_branches_organizations_org_id",
                schema: "identity",
                table: "branches",
                column: "org_id",
                principalSchema: "identity",
                principalTable: "organizations",
                principalColumn: "id",
                onDelete: ReferentialAction.Cascade);

            migrationBuilder.AddForeignKey(
                name: "FK_refresh_tokens_organizations_org_id",
                schema: "identity",
                table: "refresh_tokens",
                column: "org_id",
                principalSchema: "identity",
                principalTable: "organizations",
                principalColumn: "id",
                onDelete: ReferentialAction.Cascade);

            migrationBuilder.AddForeignKey(
                name: "FK_refresh_tokens_users_user_id",
                schema: "identity",
                table: "refresh_tokens",
                column: "user_id",
                principalSchema: "identity",
                principalTable: "users",
                principalColumn: "id",
                onDelete: ReferentialAction.Cascade);

            migrationBuilder.AddForeignKey(
                name: "FK_store_settings_organizations_org_id",
                schema: "identity",
                table: "store_settings",
                column: "org_id",
                principalSchema: "identity",
                principalTable: "organizations",
                principalColumn: "id",
                onDelete: ReferentialAction.Cascade);

            migrationBuilder.AddForeignKey(
                name: "FK_users_branches_branch_id",
                schema: "identity",
                table: "users",
                column: "branch_id",
                principalSchema: "identity",
                principalTable: "branches",
                principalColumn: "id",
                onDelete: ReferentialAction.SetNull);

            migrationBuilder.AddForeignKey(
                name: "FK_users_organizations_org_id",
                schema: "identity",
                table: "users",
                column: "org_id",
                principalSchema: "identity",
                principalTable: "organizations",
                principalColumn: "id",
                onDelete: ReferentialAction.Cascade);

            migrationBuilder.AddForeignKey(
                name: "FK_users_roles_role_id",
                schema: "identity",
                table: "users",
                column: "role_id",
                principalSchema: "identity",
                principalTable: "roles",
                principalColumn: "id",
                onDelete: ReferentialAction.Restrict);

            // STEP 2: every tenant table, including the new identity tables and store_settings, must
            // have ENABLE + FORCE row level security with USING and WITH CHECK org predicates.
            migrationBuilder.Sql("""
                ALTER TABLE identity.store_settings ENABLE ROW LEVEL SECURITY;
                ALTER TABLE identity.store_settings FORCE ROW LEVEL SECURITY;

                DROP POLICY IF EXISTS tenant_isolation ON identity.roles;
                DROP POLICY IF EXISTS tenant_isolation ON identity.devices;

                DO $do$
                DECLARE
                    r record;
                    has_branch boolean;
                    org_cond text := 'org_id = NULLIF(current_setting(''app.current_org_id'', true), '''')::uuid';
                    branch_cond text := ' AND (NULLIF(current_setting(''app.current_branch_id'', true), '''') IS NULL OR branch_id = NULLIF(current_setting(''app.current_branch_id'', true), '''')::uuid)';
                    cond text;
                BEGIN
                    FOR r IN
                        SELECT table_schema AS s, table_name AS t
                        FROM information_schema.tables
                        WHERE table_type = 'BASE TABLE'
                          AND table_schema = 'identity'
                          AND table_name IN ('roles', 'devices')
                        ORDER BY 1, 2
                    LOOP
                        EXECUTE format('ALTER TABLE %I.%I ENABLE ROW LEVEL SECURITY', r.s, r.t);
                        EXECUTE format('ALTER TABLE %I.%I FORCE ROW LEVEL SECURITY', r.s, r.t);
                        SELECT EXISTS (
                            SELECT 1 FROM information_schema.columns c
                            WHERE c.table_schema = r.s AND c.table_name = r.t AND c.column_name = 'branch_id'
                        ) INTO has_branch;
                        cond := org_cond;
                        IF has_branch THEN
                            cond := cond || branch_cond;
                        END IF;
                        EXECUTE format('CREATE POLICY tenant_isolation ON %I.%I USING (%s) WITH CHECK (%s)', r.s, r.t, cond, cond);
                    END LOOP;
                END
                $do$;

                CREATE OR REPLACE FUNCTION identity.authenticate_lookup(p_slug text, p_email text)
                RETURNS TABLE (
                    user_id uuid,
                    org_id uuid,
                    branch_id uuid,
                    email text,
                    full_name text,
                    role text,
                    password_hash text,
                    is_active boolean,
                    setup_complete boolean
                )
                LANGUAGE sql
                STABLE
                SECURITY DEFINER
                SET search_path = pg_catalog
                AS $fn$
                    SELECT u.id,
                           u.org_id,
                           u.branch_id,
                           u.email::text,
                           u.full_name::text,
                           r.name::text,
                           u.password_hash::text,
                           u.active,
                           o.setup_complete
                    FROM identity.users u
                    JOIN identity.organizations o ON o.id = u.org_id
                    JOIN identity.roles r ON r.id = u.role_id AND r.org_id = u.org_id
                    WHERE o.slug = lower(p_slug)
                      AND lower(u.email) = lower(p_email)
                    LIMIT 1;
                $fn$;

                REVOKE ALL ON FUNCTION identity.authenticate_lookup(text, text) FROM PUBLIC;

                DO $do$
                BEGIN
                    IF EXISTS (SELECT 1 FROM pg_roles WHERE rolname = 'app_user') THEN
                        EXECUTE 'GRANT SELECT, INSERT, UPDATE, DELETE ON identity.roles, identity.devices TO app_user';
                        EXECUTE 'GRANT EXECUTE ON FUNCTION identity.authenticate_lookup(text, text) TO app_user';
                    END IF;
                    IF EXISTS (SELECT 1 FROM pg_roles WHERE rolname = 'ims_app') THEN
                        EXECUTE 'GRANT SELECT, INSERT, UPDATE, DELETE ON identity.roles, identity.devices TO ims_app';
                        EXECUTE 'GRANT EXECUTE ON FUNCTION identity.authenticate_lookup(text, text) TO ims_app';
                    END IF;
                END
                $do$;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                DROP FUNCTION IF EXISTS identity.authenticate_lookup(text, text);
                """);

            migrationBuilder.DropForeignKey(
                name: "FK_branches_organizations_org_id",
                schema: "identity",
                table: "branches");

            migrationBuilder.DropForeignKey(
                name: "FK_refresh_tokens_organizations_org_id",
                schema: "identity",
                table: "refresh_tokens");

            migrationBuilder.DropForeignKey(
                name: "FK_refresh_tokens_users_user_id",
                schema: "identity",
                table: "refresh_tokens");

            migrationBuilder.DropForeignKey(
                name: "FK_store_settings_organizations_org_id",
                schema: "identity",
                table: "store_settings");

            migrationBuilder.DropForeignKey(
                name: "FK_users_branches_branch_id",
                schema: "identity",
                table: "users");

            migrationBuilder.DropForeignKey(
                name: "FK_users_organizations_org_id",
                schema: "identity",
                table: "users");

            migrationBuilder.DropForeignKey(
                name: "FK_users_roles_role_id",
                schema: "identity",
                table: "users");

            migrationBuilder.AddColumn<string>(
                name: "role",
                schema: "identity",
                table: "users",
                type: "character varying(30)",
                maxLength: 30,
                nullable: false,
                defaultValue: "");

            migrationBuilder.Sql("""
                UPDATE identity.users AS u
                SET role = COALESCE(r.name, '')
                FROM identity.roles AS r
                WHERE r.id = u.role_id;
                """);

            migrationBuilder.DropIndex(
                name: "IX_users_branch_id",
                schema: "identity",
                table: "users");

            migrationBuilder.DropIndex(
                name: "IX_users_role_id",
                schema: "identity",
                table: "users");

            migrationBuilder.DropIndex(
                name: "IX_refresh_tokens_user_id",
                schema: "identity",
                table: "refresh_tokens");

            migrationBuilder.DropColumn(
                name: "role_id",
                schema: "identity",
                table: "users");

            migrationBuilder.DropTable(
                name: "devices",
                schema: "identity");

            migrationBuilder.DropTable(
                name: "roles",
                schema: "identity");

            migrationBuilder.RenameColumn(
                name: "active",
                schema: "identity",
                table: "users",
                newName: "is_active");

            migrationBuilder.RenameColumn(
                name: "branch_id",
                schema: "identity",
                table: "users",
                newName: "default_branch_id");

            migrationBuilder.DropPrimaryKey(
                name: "PK_store_settings",
                schema: "identity",
                table: "store_settings");

            migrationBuilder.AddColumn<Guid>(
                name: "id",
                schema: "identity",
                table: "store_settings",
                type: "uuid",
                nullable: false,
                defaultValueSql: "gen_random_uuid()");

            migrationBuilder.AddColumn<string[]>(
                name: "enabled_payment_methods",
                schema: "identity",
                table: "store_settings",
                type: "text[]",
                nullable: false,
                defaultValue: new string[0]);

            migrationBuilder.Sql("""
                UPDATE identity.store_settings
                SET enabled_payment_methods = COALESCE(
                    ARRAY(SELECT jsonb_array_elements_text(payment_methods)),
                    ARRAY[]::text[]
                );

                ALTER TABLE identity.store_settings ALTER COLUMN id DROP DEFAULT;
                ALTER TABLE identity.store_settings ALTER COLUMN receipt_width_mm DROP DEFAULT;
                ALTER TABLE identity.store_settings ALTER COLUMN allow_negative_stock DROP DEFAULT;
                ALTER TABLE identity.organizations ALTER COLUMN setup_complete DROP DEFAULT;
                """);

            migrationBuilder.DropColumn(
                name: "payment_methods",
                schema: "identity",
                table: "store_settings");

            migrationBuilder.AddPrimaryKey(
                name: "PK_store_settings",
                schema: "identity",
                table: "store_settings",
                column: "id");

            migrationBuilder.CreateIndex(
                name: "IX_store_settings_org_id",
                schema: "identity",
                table: "store_settings",
                column: "org_id",
                unique: true);

            migrationBuilder.DropColumn(
                name: "allow_negative",
                schema: "inventory",
                table: "warehouses");

            migrationBuilder.Sql("""
                CREATE OR REPLACE FUNCTION identity.authenticate_lookup(p_slug text, p_email text)
                RETURNS TABLE (
                    user_id uuid,
                    org_id uuid,
                    branch_id uuid,
                    email text,
                    full_name text,
                    role text,
                    password_hash text,
                    is_active boolean,
                    setup_complete boolean
                )
                LANGUAGE sql
                STABLE
                SECURITY DEFINER
                SET search_path = pg_catalog
                AS $fn$
                    SELECT u.id,
                           u.org_id,
                           u.default_branch_id,
                           u.email::text,
                           u.full_name::text,
                           u.role::text,
                           u.password_hash::text,
                           u.is_active,
                           o.setup_complete
                    FROM identity.users u
                    JOIN identity.organizations o ON o.id = u.org_id
                    WHERE o.slug = lower(p_slug)
                      AND lower(u.email) = lower(p_email)
                    LIMIT 1;
                $fn$;

                REVOKE ALL ON FUNCTION identity.authenticate_lookup(text, text) FROM PUBLIC;

                DO $do$
                BEGIN
                    IF EXISTS (SELECT 1 FROM pg_roles WHERE rolname = 'app_user') THEN
                        EXECUTE 'GRANT EXECUTE ON FUNCTION identity.authenticate_lookup(text, text) TO app_user';
                    END IF;
                END
                $do$;
                """);
        }
    }
}
