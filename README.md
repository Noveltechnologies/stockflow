# StockFlow

Smart Inventory and Warehouse Management System — single company, multiple warehouses.
Modular monolith on .NET 10 LTS (Blazor Web App + ASP.NET Core Web API + EF Core / SQL Server).

The master requirements live in `StockFlow_Master_Project_Development_Document.pdf` (v1.0). Project plan and
progress: [docs/ROADMAP.md](docs/ROADMAP.md). Architecture: [docs/Architecture.md](docs/Architecture.md).

## Solution layout

```
src/
  StockFlow.Domain/          Entities, enums, business rules (no dependencies)
  StockFlow.Application/     Use cases, DTO contracts, ApiResponse envelope, app exceptions
  StockFlow.Infrastructure/  EF Core DbContext, migrations, identity, persistence services
  StockFlow.Api/             REST API (/api/v1), exception handling, health checks, OpenAPI
  StockFlow.Web/             Blazor Web App (talks to the API over HTTP only)
tests/
  StockFlow.UnitTests/
  StockFlow.IntegrationTests/
docs/
```

## Prerequisites

- .NET SDK 10.0.x (`dotnet --version`)
- Docker Desktop (runs SQL Server 2022 locally)

## First-time setup

```powershell
# 1. SQL Server password (never committed)
Copy-Item .env.example .env          # then edit MSSQL_SA_PASSWORD
docker compose up -d                 # SQL Server on localhost:14333

# 2. API connection string in user-secrets (never committed)
dotnet user-secrets set "ConnectionStrings:StockFlow" `
  "Server=localhost,14333;Database=StockFlow;User Id=sa;Password=<your password>;TrustServerCertificate=True;Encrypt=True" `
  --project src/StockFlow.Api

# 3. Tools + database
dotnet tool restore
dotnet ef database update --project src/StockFlow.Infrastructure --startup-project src/StockFlow.Api
```

## Run

```powershell
dotnet run --project src/StockFlow.Api --launch-profile http   # http://localhost:5273
dotnet run --project src/StockFlow.Web --launch-profile http   # http://localhost:5168
```

| URL | Purpose |
|---|---|
| http://localhost:5168 | Web UI |
| http://localhost:5273/swagger | API docs (Development only) |
| http://localhost:5273/health/live | Liveness (process up) |
| http://localhost:5273/health/ready | Readiness (database reachable) |

## Test

```powershell
dotnet test
```

## Migrations

```powershell
dotnet ef migrations add <Name> --project src/StockFlow.Infrastructure --startup-project src/StockFlow.Api --output-dir Persistence/Migrations
dotnet ef database update --project src/StockFlow.Infrastructure --startup-project src/StockFlow.Api
```

## Secrets policy

Connection strings, passwords, and keys are never committed. Development uses `.env` (gitignored) and
`dotnet user-secrets`; deployed environments use environment variables / a managed secret store
(`ConnectionStrings__StockFlow`).
