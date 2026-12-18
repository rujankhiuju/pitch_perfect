CREATE SCHEMA IF NOT EXISTS reporting;

CREATE OR REPLACE FUNCTION shared.prevent_mutation()
RETURNS trigger
LANGUAGE plpgsql
AS $fn$
BEGIN
    RAISE EXCEPTION 'Table %.% is append-only/immutable; % is not allowed', TG_TABLE_SCHEMA, TG_TABLE_NAME, TG_OP
        USING ERRCODE = 'restrict_violation';
END;
$fn$;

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
          AND table_schema IN ('identity','catalog','inventory','sales','purchase','accounting','sync','shared')
        ORDER BY 1, 2
    LOOP
        EXECUTE format('ALTER TABLE %I.%I ENABLE ROW LEVEL SECURITY', r.s, r.t);
        EXECUTE format('ALTER TABLE %I.%I FORCE ROW LEVEL SECURITY', r.s, r.t);
        IF r.s = 'identity' AND r.t = 'organizations' THEN
            cond := 'id = NULLIF(current_setting(''app.current_org_id'', true), '''')::uuid';
        ELSE
            SELECT EXISTS (
                SELECT 1 FROM information_schema.columns c
                WHERE c.table_schema = r.s AND c.table_name = r.t AND c.column_name = 'branch_id'
            ) INTO has_branch;
            cond := org_cond;
            IF has_branch THEN
                cond := cond || branch_cond;
            END IF;
        END IF;
        EXECUTE format('CREATE POLICY tenant_isolation ON %I.%I USING (%s) WITH CHECK (%s)', r.s, r.t, cond, cond);
    END LOOP;
END
$do$;

DO $do$
DECLARE
    r record;
BEGIN
    FOR r IN
        SELECT * FROM (VALUES
            ('inventory','stock_ledger'),
            ('accounting','journal_entries'),
            ('accounting','journal_lines'),
            ('shared','audit_log'),
            ('sales','invoices'),
            ('sales','invoice_lines'),
            ('sales','payments'),
            ('sales','credit_notes'),
            ('sales','credit_note_lines'),
            ('purchase','purchase_bills'),
            ('purchase','purchase_bill_lines'),
            ('purchase','purchase_bill_payments')
        ) AS v(s, t)
    LOOP
        EXECUTE format('CREATE TRIGGER prevent_update_delete BEFORE UPDATE OR DELETE ON %I.%I FOR EACH ROW EXECUTE FUNCTION shared.prevent_mutation()', r.s, r.t);
        EXECUTE format('CREATE TRIGGER prevent_truncate BEFORE TRUNCATE ON %I.%I FOR EACH STATEMENT EXECUTE FUNCTION shared.prevent_mutation()', r.s, r.t);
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

CREATE OR REPLACE FUNCTION shared.list_org_ids()
RETURNS TABLE (org_id uuid)
LANGUAGE sql
STABLE
SECURITY DEFINER
SET search_path = pg_catalog
AS $fn$
    SELECT o.id FROM identity.organizations o;
$fn$;

CREATE OR REPLACE VIEW reporting.v_daily_sales
WITH (security_invoker = true)
AS
SELECT i.org_id,
       i.branch_id,
       (i.occurred_at_utc AT TIME ZONE 'Asia/Kathmandu')::date AS ad_date,
       i.bs_date,
       COUNT(*)::integer AS invoice_count,
       SUM(i.taxable_amount) AS taxable_amount,
       SUM(i.vat_amount) AS vat_amount,
       SUM(i.total_amount) AS total_amount,
       SUM(i.paid_amount) AS paid_amount,
       SUM(i.total_amount - i.paid_amount) AS credit_amount
FROM sales.invoices i
WHERE i.status = 'posted'
GROUP BY i.org_id, i.branch_id, (i.occurred_at_utc AT TIME ZONE 'Asia/Kathmandu')::date, i.bs_date;

CREATE OR REPLACE VIEW reporting.v_outstanding_credit
WITH (security_invoker = true)
AS
SELECT i.org_id,
       i.customer_id,
       c.name AS customer_name,
       SUM(i.total_amount - i.paid_amount) AS outstanding_amount
FROM sales.invoices i
JOIN sales.customers c ON c.id = i.customer_id AND c.org_id = i.org_id
WHERE i.customer_id IS NOT NULL
  AND i.status = 'posted'
  AND i.total_amount > i.paid_amount
GROUP BY i.org_id, i.customer_id, c.name;

CREATE OR REPLACE VIEW reporting.v_negative_stock
WITH (security_invoker = true)
AS
SELECT b.org_id,
       b.branch_id,
       b.warehouse_id,
       w.name AS warehouse_name,
       b.product_id,
       p.sku,
       p.name AS product_name,
       b.quantity
FROM inventory.stock_balances b
JOIN inventory.warehouses w ON w.id = b.warehouse_id AND w.org_id = b.org_id
JOIN catalog.products p ON p.id = b.product_id AND p.org_id = b.org_id
WHERE b.quantity < 0;

REVOKE ALL ON FUNCTION identity.authenticate_lookup(text, text) FROM PUBLIC;
REVOKE ALL ON FUNCTION shared.list_org_ids() FROM PUBLIC;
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
