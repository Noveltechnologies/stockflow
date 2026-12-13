using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace StockFlow.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class DatabaseProtections : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // SEC-09: the application's database identity (member of stockflow_app) may never update or delete
            // ledger, posting or audit rows. Migrations run under a separate identity.
            migrationBuilder.Sql("""
                IF DATABASE_PRINCIPAL_ID(N'stockflow_app') IS NULL
                    CREATE ROLE [stockflow_app];
                GRANT SELECT, INSERT, UPDATE, DELETE, EXECUTE ON SCHEMA::[identity] TO [stockflow_app];
                GRANT SELECT, INSERT, UPDATE, DELETE, EXECUTE ON SCHEMA::[setup] TO [stockflow_app];
                GRANT SELECT, INSERT, UPDATE, DELETE, EXECUTE ON SCHEMA::[catalog] TO [stockflow_app];
                GRANT SELECT, INSERT, UPDATE, DELETE, EXECUTE ON SCHEMA::[inventory] TO [stockflow_app];
                GRANT SELECT, INSERT, UPDATE, DELETE, EXECUTE ON SCHEMA::[purchasing] TO [stockflow_app];
                GRANT SELECT, INSERT, UPDATE, DELETE, EXECUTE ON SCHEMA::[sales] TO [stockflow_app];
                GRANT SELECT, INSERT ON SCHEMA::[audit] TO [stockflow_app];
                DENY UPDATE, DELETE ON OBJECT::[inventory].[StockTransaction] TO [stockflow_app];
                DENY UPDATE, DELETE ON OBJECT::[inventory].[StockPosting] TO [stockflow_app];
                DENY UPDATE, DELETE ON OBJECT::[audit].[AuditLog] TO [stockflow_app];
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                IF DATABASE_PRINCIPAL_ID(N'stockflow_app') IS NOT NULL
                BEGIN
                    REVOKE UPDATE, DELETE ON OBJECT::[inventory].[StockTransaction] FROM [stockflow_app];
                    REVOKE UPDATE, DELETE ON OBJECT::[inventory].[StockPosting] FROM [stockflow_app];
                    REVOKE UPDATE, DELETE ON OBJECT::[audit].[AuditLog] FROM [stockflow_app];
                    REVOKE SELECT, INSERT, UPDATE, DELETE, EXECUTE ON SCHEMA::[identity] FROM [stockflow_app];
                    REVOKE SELECT, INSERT, UPDATE, DELETE, EXECUTE ON SCHEMA::[setup] FROM [stockflow_app];
                    REVOKE SELECT, INSERT, UPDATE, DELETE, EXECUTE ON SCHEMA::[catalog] FROM [stockflow_app];
                    REVOKE SELECT, INSERT, UPDATE, DELETE, EXECUTE ON SCHEMA::[inventory] FROM [stockflow_app];
                    REVOKE SELECT, INSERT, UPDATE, DELETE, EXECUTE ON SCHEMA::[purchasing] FROM [stockflow_app];
                    REVOKE SELECT, INSERT, UPDATE, DELETE, EXECUTE ON SCHEMA::[sales] FROM [stockflow_app];
                    REVOKE SELECT, INSERT ON SCHEMA::[audit] FROM [stockflow_app];
                    DROP ROLE [stockflow_app];
                END
                """);
        }
    }
}
