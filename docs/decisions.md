# Architecture and Design Decisions

This document records the assumptions, defaults and implementation decisions made while building
IMS Nepal. Anything that depends on Nepali law, IRD/CBMS contracts or external accounting policy is
flagged as an open question in [`docs/open-legal-questions.md`](open-legal-questions.md) instead of
being invented in code.

## 1. Solution structure and module boundaries

- **Stack:** .NET 10 LTS (ASP.NET Core controllers), PostgreSQL 16, EF Core + Npgsql, xUnit +
  Testcontainers; React 19 + TypeScript + Vite, pnpm, TanStack Query, react-i18next (`en`/`ne`),
  `openapi-typescript` + `openapi-fetch`, Dexie (IndexedDB) and `vite-plugin-pwa`.
- **Modular monolith:** `src/Modules/{Identity,Catalog,Inventory,Sales,Purchase,Accounting,Tax,Sync,Reporting}`
  live in separate projects. Each module project references only `Ims.Shared`; implementations are
  wired in `src/Api/Program.cs` through interfaces declared in `Ims.Shared.Contracts`.
- **One `AppDbContext`:** defined in `src/Api/Data`. Each module exposes an `IEntityTypeConfiguration`
  set through a static `Apply(ModelBuilder)` called by `AppDbContext`; tables live in a schema named
  after the owning module (`identity`, `catalog`, `inventory`, `sales`, `purchase`, `accounting`,
  `sync`, `shared`, plus `reporting` views). Column names are converted to `snake_case` centrally.
- **No cross-module table access:** modules only call contracts from `Ims.Shared.Contracts` or raise
  domain events. `IDomainEventDispatcher` invokes in-process synchronous handlers inside the caller's
  transaction (for example, Accounting handles `InvoicePostedEvent`, `CreditNotePostedEvent` and
  `PurchaseBillPostedEvent`). Reporting reads SQL views/query services instead of other modules'
  entities. `tests/ArchitectureTests` enforce these rules (project references, no foreign
  `AppDbContext` usage, controllers, naming conventions).
- **Outbox:** business transactions enqueue outbox rows in the same database transaction through
  `IOutboxWriter`. `OutboxWorker` (BackgroundService) calls `OutboxDispatcher`, which claims rows per
  organisation using `SELECT ... FOR UPDATE SKIP LOCKED`, a 2-minute lease and `shared.list_org_ids()`
  (the only cross-tenant helper, a `SECURITY DEFINER` function returning org IDs only). Billing
  requests never wait for or fail because of CBMS.

## 2. Tenancy, RLS and database roles

- Every tenant table carries `org_id`; branch-scoped tables also carry `branch_id`.
- Migrations (and `scripts/db/security.sql`) enable and **force** row-level security on every table
  in the module schemas, with `USING` and `WITH CHECK` predicates:
  - `org_id = NULLIF(current_setting('app.current_org_id', true), '')::uuid`
  - when a `branch_id` column exists:
    `AND (NULLIF(current_setting('app.current_branch_id', true), '') IS NULL OR branch_id = NULLIF(current_setting('app.current_branch_id', true), '')::uuid)`
  - `identity.organizations` uses `id = ...current_org_id...`.
- Two roles:
  - `app_migrator` (owner/migrator) — used only by migrations/bootstrap (`ConnectionStrings:Migration`).
  - `app_user` (runtime API) — `NOSUPERUSER NOBYPASSRLS NOCREATEDB NOCREATEROLE`, granted DML on module
    tables and `SELECT` on reporting views by the `GrantAppUserRole` migration (the initial migration
    is left unchanged, as required by the migration policy).
- `TenantTransactionMiddleware` starts a transaction for authenticated tenant requests, and the EF
  interceptor applies `set_config('app.current_org_id', ..., true)` and
  `set_config('app.current_branch_id', ..., true)` (transaction-local, never session `SET`). A missing
  tenant setting makes RLS predicates evaluate to false, so queries fail closed. Login/refresh/logout
  and sync-push own their transaction boundaries; sync-push uses per-item transactions/savepoints.
- `identity.authenticate_lookup(slug, email)` and `shared.list_org_ids()` are the only
  `SECURITY DEFINER` functions, with `search_path = pg_catalog`; execute is revoked from `PUBLIC` and
  granted only to `app_user`.

## 3. Append-only and immutable data

- PostgreSQL triggers (`shared.prevent_mutation`) block `UPDATE`, `DELETE` (row-level) and `TRUNCATE`
  (statement-level) on:
  - `inventory.stock_ledger`
  - `accounting.journal_entries`, `accounting.journal_lines`
  - `shared.audit_log`
  - `sales.invoices`, `sales.invoice_lines`, `sales.payments`, `sales.credit_notes`,
    `sales.credit_note_lines`
  - `purchase.purchase_bills`, `purchase.purchase_bill_lines`, `purchase.purchase_bill_payments`
- Correction documents are new rows (credit notes, reversal journals, stock adjustments).
- **Voiding an invoice** (`POST /api/v1/invoices/{id}/void`) posts a credit note for the full remaining
  creditable quantity of every line with `restock=true`; the original invoice row remains
  `status = "posted"` (there is no mutable `voided` invoice status). The UI still labels this action
  "Void invoice"; the audit log and credit note are the source of truth. Credit notes require a
  unique `originalInvoiceLineId` per line and cannot exceed remaining creditable quantity/amount.

## 4. Money, quantity and tax rounding

- C# `decimal` only. Database types: money `NUMERIC(18,2)`, quantities/unit costs `NUMERIC(18,4)`,
  tax rate `NUMERIC(5,2)`. Maximum money value is enforced in `MoneyMath`.
- All rounding uses `MidpointRounding.AwayFromZero` (`MoneyMath.RoundMoney/Quantity/Rate`).
- VAT is calculated **per line then summed** (`VatTaxCalculator`; mirrored in
  `src/Web/src/lib/vat.ts`):
  - Exclusive: `taxable = round2(qty * unitPrice - discount)`, `vat = round2(taxable * rate / 100)`,
    `lineTotal = taxable + vat`.
  - Inclusive: `lineTotal = round2(qty * unitPrice) - discount`,
    `taxable = round2(lineTotal / (1 + rate / 100))`, `vat = lineTotal - taxable`.
  - Discounts are capped at the line gross amount. Invoice totals are sums of rounded line values.

## 5. Time, BS dates and fiscal years

- All timestamps are stored as UTC `timestamptz` (microsecond precision, truncated via
  `CanonicalTime.TruncateToMicroseconds`). Nepali local time is Asia/Kathmandu, fixed UTC+05:45 with
  no DST.
- BS dates are formatted `YYYY.MM.DD` (zero-padded). BS month lengths and conversions come **only**
  from the loaded lookup `src/Api/Data/bs-calendar.json` (data from npm `nepali-date-converter@3.4.2`,
  covering BS 2000–2090). Month lengths are never generated or hard-coded. Dates outside the lookup
  return a clear validation error (`bs_date_out_of_range` / `invalid_bs_date`).
  **The lookup has not been verified against an official source** — see
  `docs/open-legal-questions.md` and `NepaliCalendar:CalendarPath` to supply a verified file.
- Fiscal year starts 1 Shrawan (BS month 4, day 1) and is displayed `YYYY/YYY` with a **three-digit**
  end year, e.g. `2082/083` (`FiscalYear.ToString()`).
- Document numbers are `{SERIES}-{FY_START}-{FY_END3}-{SEQ:000000}`, e.g. `INV-2083-084-000001`.
  `DocumentNumberFormatter.TryParse` requires the 3-digit fiscal-year end. (A local dev database
  created by an earlier 2-digit-end build should be reset; see README.)

## 6. Document numbering and offline number blocks

- Numbers are unique per `(org_id, branch_id, series, fiscal_year)` in `sales.doc_series`.
- Online allocation inserts the series row with `ON CONFLICT DO NOTHING`, locks it `FOR UPDATE`,
  reads/increments `next_number` inside the posting transaction, so online numbers are gap-free and
  safe under concurrency.
- Offline: `POST /api/v1/sync/number-blocks` reserves a block (1–1000 numbers, TTL 1–168 hours;
  frontend defaults to 50 numbers / 24 h) and returns the preformatted numbers. Offline sales consume
  these numbers in order.
- Expired unused numbers are recorded in `sales.offline_number_cancellations` with
  `reason = "block_expired"`; cancelled or expired numbers can never be reused, and posting an offline
  sale validates that the number belongs to an active, unexpired, unused block for that
  branch/series/fiscal year. `POST /api/v1/sync/number-blocks/cancel-expired` records cancellations for
  expired blocks.
- Default series: `INV` for invoices, `CN` for credit notes, `PB` for purchase bills, `JV` for
  journals (when not supplied).

## 7. Idempotency

- `shared.idempotency_records` is unique on `(org_id, scope, key)`, storing a SHA-256 request hash
  and the original result reference. Scopes include `sales.invoice.post`,
  `sales.credit_note.post` and purchase bill posting.
- Replaying the same key with the same request hash returns the original result (no duplicate
  posting); a different payload hash returns HTTP 409 (`conflict`).
- Offline POS items use a client-generated UUID as idempotency key.

## 8. Invoice hash chain and canonical JSON

Invoices are hash-chained per `(org_id, branch_id, series, fiscal_year)` through a row-locked head in
`sales.invoice_chains`. `prevHash` for the first invoice is 64 zero characters
(`InvoiceCanonicalizer.GenesisPrevHash`). `invoiceHash = lowercase hex SHA-256(UTF-8 bytes without
BOM of the canonical JSON)`. The canonical JSON **includes the `prevHash` property**, so the hash
commits to both the document content and its predecessor. The chain head row is locked during
posting, and `GET /api/v1/invoice-chains/verify` recomputes the chain in chain order, reporting the
first broken row (`documentNumber`, `chainSequence`, `reason`, `expectedValue`, `actualValue`).

Canonical JSON rules (`src/Shared/Serialization/CanonicalJson.cs`, `InvoiceCanonicalizer.cs`):

- Object keys sorted by ordinal (UTF-16 code unit) order; compact separators (`,` and `:`) with no
  whitespace.
- Strings minimally escaped (`\"`, `\\`, `\b`, `\f`, `\n`, `\r`, `\t`; other control characters as
  lowercase `\u00xx`); non-ASCII characters emitted as UTF-8 directly. No BOM.
- Decimal numbers emitted with invariant culture and fixed scale: money `F2`, quantity `F4`, VAT
  rate `F2`. Integers as plain decimal integers. Booleans `true`/`false`; nulls `null`.
- Timestamps are UTC formatted `yyyy-MM-dd'T'HH:mm:ss.ffffff'Z'` (microseconds). UUIDs are lowercase
  hyphenated (`"D"` format); nullable UUIDs are `null`.
- Invoice object properties (sorted when written): `orgId`, `branchId`, `series`, `fiscalYear`,
  `documentNumber`, `sequence`, `chainSequence`, `status`, `source`, `bsDate`,
  `pricesVatInclusive`, `occurredAtUtc`, `postedAtUtc`, `customerId`, `warehouseId`,
  `cashierUserId`, `deviceId`, `taxableAmount`, `vatAmount`, `totalAmount`, `paidAmount`,
  `changeDue`, `flaggedForReview`, `reviewReasons` (sorted ordinal, may be empty), `notes`,
  `lines`, `payments`, `store`, `prevHash`.
- `lines` ordered by `lineNumber`: `lineNumber` (int), `productId`, `sku`, `description`,
  `unitName`, `quantity` (F4), `unitPrice` (F2), `discountAmount` (F2), `vatRate` (F2),
  `grossAmount` (F2), `taxableAmount` (F2), `vatAmount` (F2), `lineTotal` (F2).
- `payments` ordered by `sequence`: `sequence` (int), `method`, `amount` (F2), `reference`.
- `store` is the immutable identity snapshot: `slug`, `displayName`, `legalName`, `pan`,
  `vatRegistered`, `vatNumber`, `address`, `phone`, `email`, `invoiceHeaderNote`, `logoUrl`.
- Request hashes used for idempotency also use canonical JSON (`InvoicePostingService`), with raw
  invariant decimal literals for request inputs.

## 9. CBMS outbox and credential handling

- Posting an invoice or credit note enqueues `cbms.invoice.submit` / `cbms.credit_note.submit` in the
  same transaction with payload containing document identifiers, amounts and identity snapshot. Billing
  never calls CBMS synchronously.
- `OutboxDispatcher`: per-organisation claim with `FOR UPDATE SKIP LOCKED`, 2-minute lease
  (`locked_until`), expired leases are reclaimable; attempts increment per send. On failure:
  `next_attempt_at = now + min(3600, 30 * 2^(attempt-1)) seconds` with ±20% jitter
  (`0.8 + rand*0.4`); after `max_attempts` (default 8) the row becomes `dead_letter`.
  `Outbox:Enabled` toggles the background worker.
- `request_redacted` (JSONB), `response_code`, `sent_at_utc`, `attempt_count`, redacted response are
  stored. Redaction removes property names containing password/pinhash/tokenhash/secret/credential/
  encrypted (case-insensitive) while retaining `invoiceHash`.
- `CbmsClient` is a **placeholder HTTP adapter** because the real IRD/CBMS API contract is unknown
  (see open legal questions): it sends the stored payload JSON with HTTP Basic auth to the configured
  per-organisation endpoint and treats HTTP `101` and any `2xx` as delivered with no retry.
- Per-organisation CBMS credentials are entered by an admin (`PUT /api/v1/settings/cbms`), encrypted
  at rest with ASP.NET Core Data Protection purpose `"ims.cbms.credentials.v1"`, never returned by the
  API (only `hasPassword`/`updatedAt`), and decrypted in memory only immediately before sending.
  Credentials and secrets are never logged or written to audit/outbox payloads.

## 10. Security

- **Passwords and manager PINs:** Argon2id via Konscious.Argon2 with PHC-formatted output:
  `m = 65536 KiB (64 MiB)`, `t = 3`, `p = 1`, 16-byte random salt, 32-byte hash (configurable under
  `Argon2`). Verification uses constant-time comparison. Manager PIN is hashed with the same hasher.
- **Tokens:** short-lived JWT access tokens (default 15 minutes) signed with HMAC-SHA256 (key ≥ 32
  bytes required at startup); token type claim prevents refresh/reauth tokens from authenticating API
  calls. Refresh tokens are `<orgId:N>.<random>`; only the lowercase SHA-256 hex hash is stored, with
  rotation on refresh and family revocation when a reused/revoked token is presented. Reauth tokens
  (type `reauth`, default 5 minutes) are issued by `POST /api/v1/auth/verify-pin` and required in
  `X-Reauth-Token` for void, credit note, price override and stock adjustment.
- **Rate limiting:** fixed-window per-minute limiters for login/refresh (default 10),
  manager PIN verification (default 5) and sync endpoints (default 60), configurable under
  `RateLimiting` and returning RFC 7807 `429` (`rate_limited`).
- **Audit log:** `AppDbContext` writes an audit row for every state change via the `SaveChanges`
  interceptor/hook: who/when/org/branch/device/IP/entity/action/before/after JSONB. Branch is taken
  from the entity or the audit context. Serialization redacts property names containing password/
  pinhash/tokenhash/secret/credential/encrypted. `shared.audit_log` is append-only.
- **Other:** security headers middleware (nosniff, frame deny, referrer policy, CSP, etc.), strict
  request validation with RFC 7807 `application/problem+json` for all errors (including auth
  challenge/forbid and model-state failures), camelCase JSON, CORS restricted to configured origins.
- **Permissions:** `admin.manage`, `catalog.read`, `catalog.manage`, `inventory.read`,
  `inventory.adjust`, `sales.sell`, `sales.read`, `sales.void`, `sales.price_override`,
  `purchase.read`, `purchase.manage`, `accounting.read`, `reports.read`, `sync.manage`. Admin has
  all; manager has all except `admin.manage`; cashier has `catalog.read`, `sales.sell`, `sales.read`,
  `sync.manage`.

## 11. First-run setup and business identity

- No store name, legal name, PAN, VAT number, address, logo, receipt header, payment methods or
  business preferences are hard-coded in migrations or seed data. The dev seed creates a placeholder
  organisation (`slug = demo`, `setup_complete = false`) and one admin user
  (`admin@demo.local` / `DevPassword!123`, PIN `1234` by default; configurable under `Seed`).
- Login and `/api/v1/auth/me` include `setupRequired`; the web app routes to `/setup` until setup is
  complete. Setup collects Identity (display/legal name, PAN, VAT registered + VAT number, address,
  phone, email, invoice header note, optional logo), Preferences (business type
  retail/grocery/pharmacy/hardware/electronics/other, VAT-inclusive vs exclusive prices, default VAT
  rate, enabled payment methods, receipt width 58 or 80 mm, default invoice series) and Defaults
  (branch name/code, warehouse name, allow negative stock). Branch code must match
  `^[A-Z0-9]{2,10}$`; invoice series `^[A-Za-z0-9]{1,10}$` (normalized uppercase); PAN/VAT numbers are
  3–30 characters `[A-Za-z0-9-]` (format pending legal confirmation); payment methods are 1–10 names
  of 2–30 characters; receipt width 58 or 80.
- Posting an invoice without complete identity fails with HTTP 422 `missing_business_identity` and a
  `missingFields` detail. Receipts require saved identity data as well.
- Settings changes go through audited `PUT /api/v1/settings` requiring `admin.manage`.
- **Snapshot vs live:** each posted invoice stores an immutable JSON snapshot of the identity and
  preferences in effect when it was posted. Invoice canonical JSON, hash chain, invoice detail and the
  receipt's **store identity** use that snapshot (`identityIsSnapshot = true`; the receipt shows a
  footnote explaining this). The **receipt width** on `GET /api/v1/invoices/{id}/receipt` is read live
  from current store settings, so changing settings takes effect immediately for new prints/new
  receipts; all new invoices also immediately snapshot the new identity. CBMS outbox payloads carry the
  snapshot. Changing settings never mutates posted invoices or their hashes.
- Frontend setup defaults are editable conveniences, not seeded business data: first branch
  "Main Branch"/`MAIN`, warehouse "Main Warehouse", invoice series `INV`, default VAT rate prefilled
  with `13` only when the stored value is 0/empty (the user may change it), payment method list
  initially `cash` (UI allows adding/removing methods such as card/QR). Currency is assumed NPR and
  displayed with `Rs.`/`Rs.` formatting; this is a UI assumption to revisit per business.

## 12. Offline POS and sync semantics

- IndexedDB (`ims-offline` via Dexie) stores cached products/categories/warehouses and per-branch/series
  number blocks, plus pending sales (`pendingSales`) and metadata (pull cursor, last sync, store
  snapshot).
- On login/session readiness (online, setup complete, `sync.manage`), the frontend reserves an invoice
  number block (default 50 numbers, 24 h TTL) if no usable block exists (usable = expires more than
  5 minutes ahead with remaining numbers; earliest-expiring usable block is consumed first).
- An offline sale consumes the next reserved number, records the client UUID idempotency key, the
  original device timestamp and device ID, calculates VAT locally with the same per-line rules, and is
  queued locally. A local receipt preview shows the AD date and "Pending sync" for BS date/hash until
  the server accepts it.
- Sync push (`POST /api/v1/sync/push`, max 200 items) posts each item in its own transaction/savepoint.
  Offline items keep their reserved document number and original `occurredAtUtc` even if stock is
  insufficient or credit limits are exceeded; such invoices post with `flaggedForReview = true` and
  review reasons: `price_override` (offline price differs from catalog), `inactive_product`,
  `pricing_mode_changed`, `payment_method_not_enabled`, `credit_sale`,
  `credit_sale_without_customer`, `credit_limit_exceeded`, `oversell`. Online posting instead rejects
  insufficient stock unless `AllowNegativeStock`, and rejects credit sales without customer or over
  credit limit (offline never fails for these; it flags them).
- Items that cannot be accepted (validation/auth/idempotency conflict) are stored server-side in
  `sync.failed_items` and remain visible in `GET /api/v1/sync/failures` (default hides resolved).
  `POST /api/v1/sync/failures/{id}/retry` accepts an optional corrected `OfflineSaleSyncItem` body
  (overriding the idempotency key with the failed row's key); when omitted it replays the stored
  payload. A failed row is marked `resolved` only when a push/retry succeeds for the same idempotency
  key. Failed local rows stay visible in the local queue with retry/discard actions; discarding only
  removes the local row.
- `GET/POST /api/v1/sync/pull` returns changed master data (catalog products/categories, warehouses)
  since a cursor, with tombstones for deletions, paginated with a `nextCursor` and `hasMore`.
- PWA (`vite-plugin-pwa`, `autoUpdate`) precaches the app shell; `/api/*` requests are excluded from
  navigation fallback. Auth session (`ims.session.v1`) and device ID (`ims.device.v1`) are stored in
  `localStorage`. On network failures the frontend does not clear the session; only rejected refresh
  tokens (non-5xx) clear it.
- Server-side exception: `TenantTransactionMiddleware` skips `/api/v1/sync/push` so `SyncService` can
  own per-item transactions and savepoints.

## 13. Accounting mapping (implementation default)

The following default chart of accounts and mappings are implementation defaults used for automatic
journal entries; they are not a statement of statutory accounting requirements and should be reviewed
by an accountant (see open questions):

| Code | Account | Used for |
| --- | --- | --- |
| 1000 | Cash | Cash payments |
| 1010 | Bank | Card/QR/bank payments |
| 1100 | Accounts Receivable | Credit sales / credit notes |
| 1200 | Input VAT | Purchase bills |
| 2000 | Accounts Payable | Unpaid purchase bills |
| 2100 | VAT Payable | Sales VAT / credit notes |
| 4000 | Sales Revenue | Invoice taxable amount |
| 4100 | Sales Returns | Credit note taxable amount |
| 5000 | Purchases | Purchase bill taxable amount |

- Invoice: debit payment accounts for payments applied up to the invoice total (cash method `"cash"`
  maps to 1000 Cash; any other method maps to 1010 Bank), debit Accounts Receivable for any unpaid
  remainder, credit Sales Revenue for taxable amount and VAT Payable for VAT. Change due is treated
  as cash returned to the customer: only the amount applied to the invoice total is debited, so the
  journal balances and change is not recorded as a separate receivable/payable.
- Credit note: debit Sales Returns (taxable amount) and VAT Payable (VAT), credit Accounts
  Receivable for the total amount, regardless of how the original invoice was paid. Refund payout
  accounting is therefore an open policy question.
- Purchase bill: debit Purchases and Input VAT, credit Cash/Bank for the paid amount (again `"cash"`
  to 1000, other methods to 1010) and Accounts Payable for the remainder.
- System accounts are provisioned lazily with `ON CONFLICT DO NOTHING`; journals default to series
  `JV`. Journal entries/lines are immutable.

## 14. API conventions

- All routes under `/api/v1`, JSON camelCase (snake_case DB columns), RFC 7807
  `application/problem+json` for every error with stable `code` and `traceId`; validation failures use
  HTTP 400 with `errors` map (domain validation errors may use 422).
- Pagination is `page`/`pageSize` with `items`, `page`, `pageSize`, `totalCount`, `totalPages`.
  Filtering/sorting parameters are documented by the generated OpenAPI spec
  (`src/Web/openapi/openapi.json`). Sorting uses `field` / `-field` conventions where supported.
- OpenAPI is generated from the API project at build time
  (`Microsoft.Extensions.ApiDescription.Server`, output `src/Web/openapi/openapi.json`), and the typed
  web client is regenerated with `pnpm openapi:generate` into `src/Web/src/api/schema.d.ts`; both are
  committed and checked for drift in CI.
- Frontend uses `openapi-fetch` with a custom `authFetch` that adds `Authorization` and
  `X-Device-Id`, proactively refreshes access tokens, performs one refresh+replay on 401 with a cloned
  request, and treats 5xx/network failures during refresh as transient (keeping the session for
  offline use).

## 15. Frontend/UX assumptions

- Currency assumed NPR, formatted with `Rs.`; amounts use two decimals and quantities up to four.
- BS dates shown in the UI always come from API-provided strings; the frontend does not compute BS
  conversions or month lengths. Offline local receipts show AD timestamp plus "Pending sync" until
  the server returns BS date/hash.
- i18n: `en` and `ne` dictionaries have identical key sets; validation errors prefer server `detail`
  for validation/domain error codes, then translated `errors.<code>`, then detail/title/code.
- Route home redirect picks the first permitted landing page (dashboard → POS → invoices → sync →
  products).
- The web app's dev server proxies `/api` to `http://localhost:5080` by default
  (`VITE_API_PROXY` overrides); `VITE_API_BASE_URL` can point directly at an API origin.
- The receipt UI shows snapshot identity from the API and live receipt width; posted invoice data is
  never edited in place.
- Users with `admin.manage` can configure CBMS credentials in Settings; passwords are never displayed
  and submitting an empty password retains the stored credential.
- Chain verification UI is under Settings; the fiscal year input is prefilled from the dashboard BS
  date when available.

## 16. Local development defaults

- `docker-compose.yml` runs PostgreSQL 16 only (with `scripts/db/init.sql` creating roles
  `app_migrator` and `app_user` and database `ims`). The API/web are run locally.
- Dev seed placeholder: organisation slug `demo`, admin `admin@demo.local`, password
  `DevPassword!123`, manager PIN `1234` (override with `Seed__*` env vars). Seeded
  `setup_complete = false`, so first login enters the setup wizard; no business data is seeded.
- Migrations run explicitly via `dotnet run --project src/Api -- --bootstrap` (or `IMS_BOOTSTRAP=1`),
  which uses the migration/migrator connection and then seeds the placeholder org/user when
  `Seed:Enabled` is true and the org does not exist.
- Development secrets in `appsettings.Development.json` use `${IMS_APP_DB_PASSWORD:-...}`,
  `${IMS_MIGRATOR_DB_PASSWORD:-...}` and `${IMS_JWT_SIGNING_KEY:-...}` placeholders expanded from
  environment variables (with local-only fallbacks); production must supply real values through
  environment variables/secret store (`ConnectionStrings__*`, `Jwt__SigningKey`, etc.).
- NuGet restore may emit warning NU1903 for a transitive `Microsoft.Bcl.Cryptography` 10.0.2 advisory;
  it is a warning, not an error.

## 17. Scaffold/Step 1 alignment notes

- The repository already contains the full modular-monolith implementation described in the master
  specification. The Step 1 scaffold requirements were reconciled without deleting business tables or
  weakening existing tests: the role names are `app_migrator`/`app_user`, `Program.cs` uses Serilog
  structured JSON console logging with `CorrelationIdMiddleware` (`X-Correlation-ID` accepted/generated
  and pushed into the Serilog `LogContext` + `UseSerilogRequestLogging`), and root health endpoints
  `GET /health` (liveness) and `GET /health/ready` (database connectivity) are mapped anonymously
  alongside the existing `/api/v1/health`.
- `TenantContext(OrgId, BranchId, UserId)` is a scoped Shared/Security record populated from validated
  JWT claims via `ICurrentUser`; `TenantTransactionMiddleware` consumes it. Development/tests can
  substitute a stub registration because the type is DI-resolved. No development header-based auth
  bypass was added.
- The existing SQL migration `20261216142403_InitialCreate` was not edited. A new migration
  `20261218175234_GrantAppUserRole` grants runtime privileges to `app_user` on fresh databases.
- `TenantTransactionMiddleware` skips `/health` (including `/health/ready`), `/openapi`, auth
  login/refresh/logout and sync-push; those endpoints manage their own transactions. `/health/ready`
  uses EF `CanConnectAsync` as the runtime `app_user` role.

## 18. Step 2 tenancy and identity schema reconciliation

- `20261218182904_Step2TenancyAndIdentitySchema` (new migration; earlier migrations are untouched)
  aligns the identity schema with the Step 2 contract while preserving all existing business modules:
  - `identity.roles(id, org_id, name, permissions jsonb)` and
    `identity.devices(id, org_id, branch_id, name, token_hash)` are new tables.
  - `identity.users` now uses `role_id` (FK to `roles`), `branch_id` (renamed from
    `default_branch_id`) and `active` (renamed from `is_active`; mapped from the `User.IsActive`
    property). `full_name`, `pin_hash`, `last_login_at`, timestamps and the unique
    `(org_id, email)` index are retained for the existing API. Existing `role` strings are
    backfilled into per-org `roles` rows (with the standard role permissions) before the legacy
    column is dropped, so upgrades from `InitialCreate` preserve users.
  - `identity.store_settings` is now keyed by `org_id` (PK + FK to `organizations`) and stores
    `payment_methods` as `jsonb`; existing `enabled_payment_methods` arrays are converted with
    `to_jsonb` before the old column is dropped. `receipt_width_mm` defaults to 80. The existing
    `allow_negative_stock` preference is retained because setup exposes it.
  - `inventory.warehouses` gains `allow_negative boolean not null default false`, propagated from
    the setup preference.
  - `identity.refresh_tokens` keeps its existing `id`, `org_id`, `user_id`, `token_hash`,
    `family_id`, `expires_at`, `created_at`, `created_by_ip`, `revoked_at`,
    `replaced_by_token_id` and `reused_at` columns; these provide the hashed token, family, expiry,
    revocation and replacement chain required by Step 2.
- `roles` and `devices` receive `ENABLE` + `FORCE ROW LEVEL SECURITY` and `tenant_isolation`
  policies with both `USING` and `WITH CHECK`; `devices` also enforces branch scope. Every table in
  the module schemas (including `store_settings`) has forced RLS and both policy clauses.
  `app_user` receives DML grants on the new tables and EXECUTE on the updated
  `identity.authenticate_lookup` (which now joins `roles` and reads `users.active`).
- `TenantContextInterceptor` is a scoped EF Core `DbTransactionInterceptor` registered on
  `AppDbContext`. On every transaction start it executes transaction-local
  `set_config('app.current_org_id', ..., true)` / `set_config('app.current_branch_id', ..., true)`.
  When `TenantContext` has no organization it writes an empty string so RLS evaluates false and
  queries return zero rows; it never issues session-level `SET`. Login/refresh/logout, sync and
  outbox paths still call `ITenantContextSetter` inside their transactions after they resolve the
  tenant from credentials or payload, overriding the initial empty setting.
- Existing rows and tests were preserved: an upgrade test applied `InitialCreate` + seed-like legacy
  rows, then this migration, and verified role/user/settings backfill, forced RLS and login lookup.
  No business identity or preferences are seeded by the migration or bootstrap (only dev placeholder
  org/admin credentials); setup remains the only source of display name, PAN/VAT, address, receipt
  note/logo and store preferences.
