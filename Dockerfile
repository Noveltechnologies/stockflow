# StockFlow.Web — the single deployable host (Blazor Server UI + /api/v1).
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src

# Restore with only project files for better layer caching.
COPY global.json Directory.Build.props StockFlow.sln ./
COPY src/StockFlow.Domain/StockFlow.Domain.csproj src/StockFlow.Domain/
COPY src/StockFlow.Application/StockFlow.Application.csproj src/StockFlow.Application/
COPY src/StockFlow.Infrastructure/StockFlow.Infrastructure.csproj src/StockFlow.Infrastructure/
COPY src/StockFlow.Api/StockFlow.Api.csproj src/StockFlow.Api/
COPY src/StockFlow.Web/StockFlow.Web.csproj src/StockFlow.Web/
RUN dotnet restore src/StockFlow.Web/StockFlow.Web.csproj

COPY src/ src/
RUN dotnet publish src/StockFlow.Web/StockFlow.Web.csproj -c Release -o /app/publish --no-restore /p:UseAppHost=false

FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS runtime
WORKDIR /app
ENV ASPNETCORE_URLS=http://+:8080 \
    ASPNETCORE_ENVIRONMENT=Production \
    DOTNET_RUNNING_IN_CONTAINER=true
# Liveness/readiness: probe GET /health/live and /health/ready from the platform (App Service health check).
EXPOSE 8080
COPY --from=build /app/publish .
# Writable data folder for the non-root app user (logo uploads, emails saved without SMTP).
RUN mkdir -p /app/App_Data && chown $APP_UID /app/App_Data
USER $APP_UID
ENTRYPOINT ["dotnet", "StockFlow.Web.dll"]
