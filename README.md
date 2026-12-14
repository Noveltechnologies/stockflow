# StockFlow

Inventory and warehouse management for one company with several warehouses. .NET 10, one host:
Blazor Web App (Interactive Server) + REST API `/api/v1`, EF Core 10 on SQL Server 2022, MudBlazor UI,
QuestPDF documents.

- Status: [docs/ROADMAP.md](docs/ROADMAP.md) · milestone note: [docs/progress/mvp-build.md](docs/progress/mvp-build.md)
- User guide (per role): [docs/user-guide.md](docs/user-guide.md)
- Requirements (all source documents): [docs/requirements](docs/requirements) · architecture: [docs/Architecture.md](docs/Architecture.md) ·
  decisions: [docs/adr](docs/adr) · building a module: [docs/architecture/feature-module-guide.md](docs/architecture/feature-module-guide.md)

## Quick start (demo in one command)

You need only [Docker Desktop](https://www.docker.com/products/docker-desktop/) (or Docker Engine with Compose)
and Git. No .NET SDK, no configuration files.

```bash
git clone https://github.com/Noveltechnologies/stockflow.git
cd stockflow
docker compose up --build
```

The first run downloads the SQL Server and .NET images and builds the app (about 5–10 minutes, depending on
your connection); later runs start in under a minute. When the log shows `Now listening on: http://[::]:8080`,
open **http://localhost:8080** and sign in as `inventory@stockflow.local` with password `StockFlow!2026`
(all demo users are [listed below](#demo-users-development-only)).

On first start the app creates the database, applies the migrations and loads the demo data: 7 users,
3 warehouses, 40 products, suppliers, customers, opening stock and orders, transfers and adjustments in every
status. Everything stays in a Docker volume between runs.

| Command | Does |
|---|---|
| `docker compose up -d --build` | Start in the background |
| `docker compose logs -f web` | Follow the app log |
| `docker compose down` | Stop (data kept) |
| `docker compose down -v` | Stop and delete the database, to start again from fresh demo data |

**Settings** (optional): copy `.env.example` to `.env` and edit it. It lists every setting with its default,
grouped as ports, database, startup and demo data, email (SMTP), background jobs, security and logging.
For example, if port `8080` or `14333` is taken, change `WEB_PORT` or `MSSQL_PORT`. Without SMTP settings,
emails such as password-reset links are saved as files: `docker compose exec web ls App_Data/emails`.
The stack is for demos and development only: it runs in the Development environment with published demo
passwords. Never expose it to the internet.

## Features

- **Master data:** products (SKU, barcode, minimum stock, prices), two-level categories, units (whole or decimal),
  warehouses, suppliers, customers; deactivation checks; CSV/Excel export; CSV import with dry run.
- **Stock:** stock on hand per warehouse, movement ledger, low stock, in transit; moving average cost;
  reservations; negative stock is never allowed.
- **Documents and workflows:** stock adjustments (approval for decreases and above a value threshold),
  opening stock, transfers (approve, dispatch, receive, variance review), purchase orders (threshold approval),
  goods receipts, sales orders (reserve on confirm), dispatches; reversals; PDFs for PO, GRN, delivery note and
  transfer note.
- **Insight:** role-aware dashboard, reports R01–R12 with CSV/Excel export, global search, daily low-stock email.
- **Security:** six roles with a permission matrix and warehouse scope, MFA (required for administrators),
  lockout, password policy, audit log of every change, idempotent posting, rate limiting.

## Architecture

```
Browser ──(SignalR, Blazor Server)──┐
API client ──(HTTPS /api/v1)────────┤  StockFlow.Web (one ASP.NET Core host)
                                    │    Razor components · controllers (StockFlow.Api) · auth · health
                                    ▼
                         StockFlow.Application (services, DTOs, permissions, posting engine)
                                    ▼
                         StockFlow.Infrastructure (EF Core, Identity, email, PDFs, storage) ──► SQL Server
                         StockFlow.Domain (entities, workflows, calculators; no dependencies)
```

Pages and controllers call the same Application service interfaces; every call runs in its own DI scope.
Only `Application/Inventory/Posting` writes the ledger and balances (enforced by an architecture test).

## Solution layout

```
src/
  StockFlow.Domain/          Entities (30 tables), enums, workflows, calculators — no dependencies
  StockFlow.Application/     Service interfaces + implementations, DTOs, permissions, cross-cutting services
  StockFlow.Infrastructure/  DbContext, EF configurations, migrations, Identity, email, current user
  StockFlow.Api/             Thin /api/v1 controllers (class library loaded by the Web host)
  StockFlow.Web/             The only executable: Blazor UI, API hosting, auth, health, Swagger
tests/
  StockFlow.UnitTests/        Domain, calculators, workflows, architecture rules
  StockFlow.IntegrationTests/ Real SQL Server; WebApplicationFactory fixture
```

## Developer setup (run from source)

Needs the .NET SDK 10.0.405 (pinned in `global.json`) and Docker for SQL Server.

```powershell
Copy-Item .env.example .env            # optional: your own MSSQL_SA_PASSWORD (never committed)
docker compose up -d sqlserver         # only SQL Server, on localhost,14333
dotnet tool restore                    # dotnet-ef 10.0.16

# Connection string in the Web project's user-secrets (never committed)
dotnet user-secrets set "ConnectionStrings:StockFlow" `
  "Server=localhost,14333;Database=StockFlow;User Id=sa;Password=<MSSQL_SA_PASSWORD, default StockFlow_Demo_Sql_2026>;TrustServerCertificate=True;Encrypt=True" `
  --project src/StockFlow.Web
```

## Run

```powershell
dotnet run --project src/StockFlow.Web --launch-profile http     # http://localhost:5168
```

In Development the app applies migrations and seeds demo users and warehouses at startup
(`Database:MigrateOnStartup`, `Seed:DemoData`). On an empty database it then creates **demo business data through
the real services** (`StockFlow:SeedDemoData`, Development only; skipped once any product exists): 40 products,
10 suppliers, 15 customers, opening stock in all three warehouses, and 20 purchase orders, 20 sales orders,
10 transfers and 10 adjustments covering every status, with receipts and dispatches (one of each reversed).
To start again, drop the `StockFlow` database and run the app. To apply migrations by hand:

```powershell
dotnet ef database update --project src/StockFlow.Infrastructure --startup-project src/StockFlow.Web
```

| URL | Purpose |
|---|---|
| http://localhost:5168 | App (sign in at `/sign-in`) |
| http://localhost:5168/swagger | API docs (Development only) |
| http://localhost:5168/api/v1/auth/me | Current user, permissions, warehouses |
| http://localhost:5168/health/live | Liveness |
| http://localhost:5168/health/ready | Readiness (database reachable) |

## Demo users (Development only)

Password for all: `StockFlow!2026`

| Email | Name | Role | Warehouses |
|---|---|---|---|
| admin@stockflow.local | Alex Morgan | System Administrator | all |
| inventory@stockflow.local | Priya Nair | Inventory Manager | all |
| warehouse@stockflow.local | Tom Okafor | Warehouse Manager | MAIN |
| warehouse2@stockflow.local | Lena Brandt | Warehouse Manager | NORTH |
| purchasing@stockflow.local | Marcus Lee | Purchase Manager | MAIN, NORTH |
| sales@stockflow.local | Aisha Rahman | Sales Manager | MAIN, SOUTH |
| viewer@stockflow.local | Victor Hale | Viewer | all |

Warehouses: MAIN Main Warehouse, NORTH North Depot, SOUTH South Depot.

**Administrator MFA (SEC-03):** System Administrators must use an authenticator app. On the first sign-in as
`admin@stockflow.local` you are sent to `/account/mfa`: scan the QR code with an authenticator app, enter the
6-digit code and keep the recovery codes. Later sign-ins ask for a code. The other demo users have no MFA.

## Test

```powershell
dotnet test tests/StockFlow.UnitTests          # unit + architecture, no database needed (322 tests)
dotnet test tests/StockFlow.IntegrationTests   # real SQL Server (460 tests)
```

Integration tests create a fresh database `StockFlow_Test_{guid}` with the migrations and drop it afterwards.
They use `STOCKFLOW_TEST_SQL` if set (CI), otherwise `localhost,14333` with the password from `.env`, or the
compose default when there is no `.env` (start the database with `docker compose up -d sqlserver`).

## Migrations

Only the backbone adds migrations (feature branches report schema needs instead):

```powershell
dotnet ef migrations add <Name> --project src/StockFlow.Infrastructure --startup-project src/StockFlow.Web --output-dir Persistence/Migrations
dotnet ef migrations has-pending-model-changes --project src/StockFlow.Infrastructure --startup-project src/StockFlow.Web
```

## Docker image

`docker compose up` (above) is the demo. To build and run only the production image:

```powershell
docker build -t stockflow-web .
docker run -p 8080:8080 -e ConnectionStrings__StockFlow="<connection string>" stockflow-web
```

## CI

`.github/workflows/ci.yml` runs on pushes to `main` and on pull requests: restore, build with `-warnaserror`,
check that the model matches the migrations, then unit and integration tests against a SQL Server service
container; a Gitleaks secret scan of the full history; and a `docker compose up` smoke test that checks the app
starts from a fresh copy with its demo data. `main` is protected: changes land through pull requests with green CI.

## Secrets

Nothing secret is committed. Development: `.env` (docker) and `dotnet user-secrets` (Web). Deployed:
environment variables / Key Vault (`ConnectionStrings__StockFlow`, `Smtp__*`).

## Licence

[MIT](LICENSE). QuestPDF is used under its Community licence; see [docs/ROADMAP.md](docs/ROADMAP.md#known-limitations).
