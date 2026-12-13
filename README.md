# StockFlow

Inventory and warehouse management for one company with several warehouses. .NET 10, one host:
Blazor Web App (Interactive Server) + REST API `/api/v1`, EF Core 10 on SQL Server 2022, MudBlazor UI.

Specification: [docs/spec](docs/spec). Architecture: [docs/Architecture.md](docs/Architecture.md).
Decisions: [docs/adr](docs/adr). Building a module: [docs/architecture/feature-module-guide.md](docs/architecture/feature-module-guide.md).
Plan: [docs/ROADMAP.md](docs/ROADMAP.md).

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

## Prerequisites

- .NET SDK 10.0.405 (pinned in `global.json`)
- Docker Desktop (SQL Server 2022)

## First-time setup

```powershell
Copy-Item .env.example .env            # set MSSQL_SA_PASSWORD (never committed)
docker compose up -d                   # SQL Server on localhost,14333
dotnet tool restore                    # dotnet-ef 10.0.16

# Connection string in the Web project's user-secrets (never committed)
dotnet user-secrets set "ConnectionStrings:StockFlow" `
  "Server=localhost,14333;Database=StockFlow;User Id=sa;Password=<password>;TrustServerCertificate=True;Encrypt=True" `
  --project src/StockFlow.Web
```

## Run

```powershell
dotnet run --project src/StockFlow.Web --launch-profile http     # http://localhost:5168
```

In Development the app applies migrations and seeds demo users and warehouses at startup
(`Database:MigrateOnStartup`, `Seed:DemoData`). To apply migrations by hand:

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

## Test

```powershell
dotnet test                                    # unit + architecture + integration
dotnet test tests/StockFlow.UnitTests          # no database needed
```

Integration tests create a fresh database `StockFlow_Test_{guid}` with the migrations and drop it afterwards.
They use `STOCKFLOW_TEST_SQL` if set (CI), otherwise `localhost,14333` with the password from `.env`.

## Migrations

Only the backbone adds migrations (feature branches report schema needs instead):

```powershell
dotnet ef migrations add <Name> --project src/StockFlow.Infrastructure --startup-project src/StockFlow.Web --output-dir Persistence/Migrations
dotnet ef migrations has-pending-model-changes --project src/StockFlow.Infrastructure --startup-project src/StockFlow.Web
```

## Docker

```powershell
docker build -t stockflow-web .
docker run -p 8080:8080 -e ConnectionStrings__StockFlow="<connection string>" stockflow-web
```

## Secrets

Nothing secret is committed. Development: `.env` (docker) and `dotnet user-secrets` (Web). Deployed:
environment variables / Key Vault (`ConnectionStrings__StockFlow`, `Smtp__*`).
