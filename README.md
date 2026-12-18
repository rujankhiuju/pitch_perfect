# IMS Nepal — Inventory Management & Point of Sale

A Nepal-focused, offline-capable inventory management and POS system built as a modular monolith.

- **Backend:** ASP.NET Core 10 (controllers), PostgreSQL 16, EF Core + Npgsql, row-level security,
  append-only ledgers/audit log, transactional outbox for CBMS, invoice hash chain, offline sync.
- **Frontend:** React 19 + TypeScript + Vite, pnpm, TanStack Query, react-i18next (`en` + `ne`),
  `openapi-fetch` with generated types, Dexie/IndexedDB offline queue, installable PWA.
- **Tests:** xUnit unit tests, architecture tests, integration tests against a real PostgreSQL 16
  container (Testcontainers), plus Vitest + Testing Library frontend tests.
- **Docs:** [`docs/decisions.md`](docs/decisions.md) (design decisions, assumptions and defaults) and
  [`docs/open-legal-questions.md`](docs/open-legal-questions.md) (unresolved legal/tax/CBMS items).

## Repository layout

```
src/
  Api/                 ASP.NET Core host, controllers, AppDbContext, migrations, middleware, outbox worker
    Data/bs-calendar.json   BS calendar lookup (loaded at runtime; verification pending)
  Modules/             Identity, Catalog, Inventory, Sales, Purchase, Accounting, Tax, Sync, Reporting
  Shared/              Primitives, contracts, errors, money/VAT math, canonical JSON, time, events, outbox
  Web/                 React + TypeScript + Vite PWA
    openapi/openapi.json  OpenAPI spec generated from the API build
    src/api/schema.d.ts   Typed client generated from the OpenAPI spec
tests/
  UnitTests/           Domain math, calendar/time, canonical JSON/hash, identity security
  ArchitectureTests/   Module boundary, tenancy and layering rules
  IntegrationTests/    Auth/setup, RLS/immutability, posting/concurrency, offline sync, outbox/CBMS
scripts/db/            Role/database init and SQL reference for RLS, triggers, views and grants
docs/                  decisions.md, open-legal-questions.md
docker-compose.yml     PostgreSQL 16 only
```

## Prerequisites

- .NET SDK 10.0.405+ (`global.json` pins 10.0.405 with `rollForward: latestFeature`).
- PostgreSQL 16 — either Docker/Colima (`docker compose up -d postgres`) or a local PostgreSQL 16
  installation.
- Node.js 22+ and pnpm 11.15.0 (`package.json` declares `packageManager`).
- Docker daemon for the integration tests (Testcontainers pulls `postgres:16`).

## Quick start (local development)

### 1. Start PostgreSQL

Using Docker Compose (PostgreSQL only):

```bash
docker compose up -d
```

`scripts/db/init.sql` runs on a fresh volume and creates roles `app_migrator` (owner/migrator,
BYPASSRLS) and `app_user` (runtime API role, NOBYPASSRLS), plus database `ims` owned by
`app_migrator`. To reset a dev database volume:

```bash
docker compose down -v && docker compose up -d
```

Using a local PostgreSQL 16 instead, run `scripts/db/init.sql` as a superuser against the `postgres`
database (it creates the dev roles/passwords and database `ims`). Development connection strings in
`src/Api/appsettings.Development.json` assume `localhost:5432`, database `ims`, users
`app_user`/`app_user_dev` and `app_migrator`/`app_migrator_dev`; passwords and the JWT signing key
are supplied through `${IMS_*}` environment-secret placeholders (see `.env.example`; local
development fallbacks are provided in the placeholders).

### 2. Apply migrations and seed the placeholder organization

```bash
dotnet run --project src/Api -- --bootstrap
```

This uses `ConnectionStrings:Migration` (the `app_migrator` role) to apply EF migrations, which include
the schema, RLS policies/forced RLS, append-only triggers, reporting views, helper functions and
`app_user` role grants. Then (when `Seed:Enabled` is true and the org does not exist) it creates:

- Organization slug: `demo`, with `setup_complete = false` (no store identity/preferences seeded).
- Admin user: `admin@demo.local` / `DevPassword!123`, manager PIN `1234`.

Override these with `Seed__*` environment variables for anything beyond local dev.

> The dev seed intentionally contains **no** business name, PAN/VAT number, address, receipt header or
> preferences. On first login the web app redirects to the setup wizard, and invoice posting fails
> with `missing_business_identity` until setup is complete.

The Step 2 reconciliation migration (`20261218182904_Step2TenancyAndIdentitySchema`) adds
`identity.roles` and `identity.devices`, aligns `identity.users` (`role_id`, `branch_id`, `active`),
keys `identity.store_settings` by `org_id` with `payment_methods jsonb`, and adds
`inventory.warehouses.allow_negative`. It backfills legacy role/settings data, applies forced RLS
with `USING`/`WITH CHECK` policies to the new tables, grants them to `app_user`, and updates
`identity.authenticate_lookup`. An EF Core transaction interceptor applies the tenant with
transaction-local `set_config(..., true)` and fails closed when `TenantContext` is empty.

### 3. Run the API

```bash
ASPNETCORE_URLS=http://localhost:5080 dotnet run --project src/Api
```

The API listens on `http://localhost:5080` (the `http` launch profile sets `ASPNETCORE_ENVIRONMENT=Development`).
Health endpoints: `GET /health` (liveness) and `GET /health/ready` (database check);
`GET /api/v1/health` remains available. OpenAPI document: `GET /openapi/v1.json`.
Logs are structured JSON on the console via Serilog, with a per-request `X-Correlation-ID` header
(accepted when valid, otherwise generated) included in every request log entry.

### 4. Run the web app

```bash
cd src/Web
pnpm install --frozen-lockfile
pnpm dev
```

Open `http://localhost:5173`. The Vite dev server proxies `/api` to `http://localhost:5080` (override
with `VITE_API_PROXY`). Log in with organization `demo`, email `admin@demo.local`, password
`DevPassword!123`, complete the setup wizard (identity, preferences, branch/warehouse defaults), then
use Products, POS, Invoices, Sync Queue and Settings. Manager PIN for void/credit note/price
override/stock adjustment is `1234` for the seeded admin.

> If your local database was created by an older development build that used a 2-digit fiscal-year
> suffix in document numbers, reset it (`docker compose down -v` or drop/recreate `ims` and run
> `scripts/db/init.sql`) and re-run bootstrap; current numbers use `{SERIES}-{YYYY}-{YYY}-{SEQ:000000}`.

## Configuration

Copy `.env.example` to `.env` and load it into your shell (`set -a; source .env; set +a`), or set the
variables in your process manager/IDE. `appsettings.Development.json` uses `${IMS_*}` placeholders
for database passwords and the JWT signing key; .NET maps `__` environment variables to
configuration sections and explicit overrides such as `ConnectionStrings__Default`,
`ConnectionStrings__Migration` or `Jwt__SigningKey` take precedence. Frontend variables go in
`src/Web/.env.local`.

Key variables:

| Variable | Purpose | Default |
| --- | --- | --- |
| `IMS_APP_DB_PASSWORD` | Password substituted into the `app_user` runtime connection placeholder | local dev fallback `app_user_dev` |
| `IMS_MIGRATOR_DB_PASSWORD` | Password substituted into the `app_migrator` migration connection placeholder | local dev fallback `app_migrator_dev` |
| `ConnectionStrings__Default` | Explicit runtime API connection override (`app_user`, RLS enforced) | `Host=localhost;Port=5432;Database=ims;Username=app_user;Password=app_user_dev` |
| `ConnectionStrings__Migration` | Explicit owner/migrator connection override for `--bootstrap` (`app_migrator`) | `...Username=app_migrator;Password=app_migrator_dev` |
| `ASPNETCORE_URLS` | API listen URL | `http://localhost:5080` via launch profile |
| `IMS_JWT_SIGNING_KEY` | Secret substituted into the JWT `SigningKey` placeholder, must be ≥ 32 bytes | dev-only fallback in `appsettings.Development.json` — **replace for non-dev** |
| `Jwt__SigningKey` | Explicit JWT signing key override | placeholder fallback |
| `Jwt__AccessTokenMinutes` / `RefreshTokenDays` / `ReauthTokenMinutes` | Token lifetimes | `15` / `30` / `5` |
| `Argon2__MemorySizeKib` / `Iterations` / `Parallelism` / `HashSize` / `SaltSize` | Argon2id parameters | `65536` / `3` / `1` / `32` / `16` |
| `Outbox__Enabled` / `IntervalSeconds` / `BatchSize` | CBMS outbox background worker | `true` / `15` / `20` |
| `RateLimiting__LoginPermitLimit` / `PinPermitLimit` / `SyncPermitLimit` | Per-minute limits | `10` / `5` / `60` |
| `Cors__AllowedOrigins__0` | Allowed web origin | `http://localhost:5173` |
| `NepaliCalendar__CalendarPath` | Optional path to BS calendar lookup file | `src/Api/Data/bs-calendar.json` |
| `Seed__*` | Placeholder org/admin seed for `--bootstrap` | see `.env.example` |
| `VITE_API_PROXY` (web) | Vite dev proxy target for `/api` | `http://localhost:5080` |
| `VITE_API_BASE_URL` (web) | Optional absolute API origin for non-proxied builds | empty (same origin) |

CBMS endpoint and credentials are configured per organization at runtime by an admin in
**Settings → CBMS** (stored encrypted via Data Protection, never returned in plaintext). See
`docs/open-legal-questions.md` — the CBMS adapter is a placeholder pending the official IRD API
contract.

## Commands

### Backend

```bash
dotnet build Ims.slnx
dotnet test tests/UnitTests/Ims.UnitTests.csproj --no-build
dotnet test tests/ArchitectureTests/Ims.ArchitectureTests.csproj --no-build
dotnet test tests/IntegrationTests/Ims.IntegrationTests.csproj --no-build
```

- Building the solution also generates `src/Web/openapi/openapi.json` from the API
  (`Microsoft.Extensions.ApiDescription.Server`).
- Integration tests start an ephemeral `postgres:16` container with Testcontainers and create the
  `app_migrator`/`app_user` roles inside it (connecting the API as `app_user`), applying the real
  migrations. Ensure Docker is running.
- To run a single integration test class, add `--filter FullyQualifiedName~ClassName`.
- Migrations (EF CLI, optional): install `dotnet-ef` 10.x and run with the `app_migrator` connection
  via `IMS_MIGRATION_CONNECTION` (read by the design-time factory), e.g.
  `IMS_MIGRATION_CONNECTION="Host=localhost;Port=5432;Database=ims;Username=app_migrator;Password=app_migrator_dev" dotnet ef migrations add <Name> --project src/Api --startup-project src/Api`.

### Frontend (from `src/Web`)

```bash
pnpm openapi:generate   # regenerate src/api/schema.d.ts from openapi/openapi.json
pnpm typecheck          # tsc -b --pretty false
pnpm test               # vitest run (jsdom)
pnpm build              # tsc -b && vite build, including PWA service worker
pnpm dev                # Vite dev server on http://localhost:5173
pnpm preview            # preview production build on http://localhost:4173
```

The checked-in generated OpenAPI files are `src/Web/openapi/openapi.json` (spec) and
`src/Web/src/api/schema.d.ts` (types). After changing API contracts/controllers, rebuild the API (to
regenerate `openapi.json`), run `pnpm openapi:generate`, and commit both. CI fails if either differs.
TypeScript is pinned to 5.9.3 because `openapi-typescript` 7.13.0 is incompatible with TypeScript 7.

## Features at a glance

- **First-run setup wizard** (Identity, Preferences, Defaults) with runtime-stored business profile;
  no business identity is hard-coded. Settings are editable later via an audited admin endpoint.
  Posted invoices keep an immutable identity snapshot; receipts print snapshot identity with the
  current receipt width.
- **Catalog & inventory:** products/categories, warehouses, stock balances, stock ledger, audited
  stock adjustments with manager PIN reauth, change feed with tombstones.
- **Sales/POS:** online and offline sales, VAT-inclusive/exclusive per-line VAT calculation matching
  the backend, multiple payments, credit sales with customer limits, price override with manager PIN,
  receipts, void (creates a full-remaining credit note with optional restock) and partial credit
  notes, tamper-evident invoice hash chain with verification endpoint.
- **Offline-first PWA:** login reserves an invoice number block; offline sales consume reserved
  numbers, preserve device timestamp and idempotency key, queue in IndexedDB and push when online.
  Offline sales post even with insufficient stock/over credit limit but are flagged for review with
  explicit reasons. Failed items stay visible in both local and server failure queues for retry.
  Master data is pulled incrementally with pagination and tombstones.
- **Purchases & accounting:** suppliers, purchase bills (immutable, domain-event journals, series
  `PB`), accounts/chart, journals (`JV`), trial balance, default accounting mappings (see
  `docs/decisions.md`).
- **Reporting:** dashboard, sales summary, daily sales, outstanding credit, negative stock.
- **CBMS outbox:** invoice/credit-note submission payloads enqueued in the same transaction; worker
  with lease, exponential backoff + jitter, max attempts/dead-letter, redacted request/response, and
  per-org encrypted credentials decrypted only at send. HTTP 101/2xx is treated as delivered.
- **Security & audit:** Argon2id passwords/PIN, short JWT access tokens, rotating hashed refresh
  tokens with reuse detection/family revocation, rate limits on login/PIN/sync, security headers, RLS
  with fail-closed tenant context, append-only audit log capturing who/when/org/branch/device/IP and
  before/after JSON (secrets redacted), RFC 7807 errors throughout.
- **Nepali localization:** en/ne UI dictionaries, BS dates from the loaded lookup only (`YYYY.MM.DD`),
  fiscal year `YYYY/YYY` starting 1 Shrawan, Asia/Kathmandu (UTC+05:45) timezone handling.

## API overview (`/api/v1`)

Representative routes (the generated OpenAPI spec is authoritative):

- `POST /auth/login`, `/auth/refresh`, `/auth/logout`, `GET /auth/me`, `POST /auth/verify-pin`
- `GET /setup`, `POST /setup/complete`, `GET/PUT /settings`, `GET/PUT /settings/cbms`,
  `GET /store`, `GET /branches`, `GET/POST/PUT /warehouses`
- `GET/POST/PUT/DELETE /products`, `GET/POST/PUT/DELETE /categories`, `GET /catalog/changes`
- `GET /stock/balances`, `GET /stock/ledger`, `POST /stock/adjustments`
- `POST/GET /invoices`, `GET /invoices/{id}`, `GET /invoices/{id}/receipt`,
  `POST /invoices/{id}/void`, `POST /credit-notes`, `POST /credit-notes/{id}/void`,
  `GET /invoice-chains/verify`, `GET/POST/PUT /customers`
- `POST/GET /purchase-bills`, `GET /purchase-bills/{id}`, `GET/POST/PUT /suppliers`
- `GET /accounts`, `POST /accounts/system`, `GET/POST /journals`, `GET /journals/{id}`,
  `GET /trial-balance`
- `GET /reports/dashboard`, `GET /reports/sales-summary`
- `POST /sync/number-blocks`, `POST /sync/number-blocks/cancel-expired`, `POST/GET /sync/push`,
  `POST/GET /sync/pull`, `GET /sync/failures`, `POST /sync/failures/{id}/retry`
- `GET /health`

## CI

`.github/workflows/ci.yml` runs two jobs:

1. **Backend** — restores, builds (generating OpenAPI), checks `src/Web/openapi/openapi.json` has no
   drift, runs unit, architecture and integration tests (Testcontainers PostgreSQL 16).
2. **Frontend** — installs with pnpm 11.15.0/Node 22, regenerates the typed client and checks both
   generated OpenAPI files for drift, then runs typecheck, Vitest and production build (including PWA
   service worker generation).

## Open questions / assumptions

Before production use, review [`docs/open-legal-questions.md`](docs/open-legal-questions.md) —
especially official BS calendar verification, PAN/VAT formats, VAT rates/rounding, legal invoice
content/numbering, IRD reporting and the real CBMS API contract. Implementation assumptions and
defaults (accounting mapping, currency display, setup defaults, snapshot-vs-live receipt behaviour,
void-as-credit-note semantics, offline sync rules) are documented in
[`docs/decisions.md`](docs/decisions.md).
