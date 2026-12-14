using Microsoft.Data.SqlClient;

namespace StockFlow.IntegrationTests.Infrastructure;

/// <summary>
/// Connection settings for the throw-away test database. CI sets STOCKFLOW_TEST_SQL (a connection string without a
/// database); locally it falls back to the docker container on localhost,14333 with the sa password from the
/// repository's gitignored .env file (MSSQL_SA_PASSWORD), or else the docker-compose.yml demo default.
/// </summary>
public static class TestDatabase
{
    public const string EnvironmentVariable = "STOCKFLOW_TEST_SQL";

    public static string ServerConnectionString()
    {
        var fromEnv = Environment.GetEnvironmentVariable(EnvironmentVariable);
        if (!string.IsNullOrWhiteSpace(fromEnv)) return fromEnv;

        // Same fallback as docker-compose.yml: a demo-only password for the local throwaway container.
        var password = ReadEnvFile("MSSQL_SA_PASSWORD") ?? "StockFlow_Demo_Sql_2026";
        return new SqlConnectionStringBuilder
        {
            DataSource = "localhost,14333",
            UserID = "sa",
            Password = password,
            TrustServerCertificate = true,
            Encrypt = true,
        }.ConnectionString;
    }

    public static string ForDatabase(string databaseName) =>
        new SqlConnectionStringBuilder(ServerConnectionString()) { InitialCatalog = databaseName }.ConnectionString;

    public static async Task DropAsync(string databaseName)
    {
        SqlConnection.ClearAllPools();
        await using var connection = new SqlConnection(new SqlConnectionStringBuilder(ServerConnectionString()) { InitialCatalog = "master" }.ConnectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = $"""
            IF DB_ID(N'{databaseName}') IS NOT NULL
            BEGIN
                ALTER DATABASE [{databaseName}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE;
                DROP DATABASE [{databaseName}];
            END
            """;
        await command.ExecuteNonQueryAsync();
    }

    private static string? ReadEnvFile(string key)
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            var path = Path.Combine(dir.FullName, ".env");
            if (!File.Exists(path)) continue;
            foreach (var line in File.ReadAllLines(path))
            {
                var trimmed = line.Trim();
                if (trimmed.StartsWith('#') || !trimmed.StartsWith(key + "=", StringComparison.Ordinal)) continue;
                return trimmed[(key.Length + 1)..].Trim().Trim('"');
            }
        }
        return null;
    }
}
