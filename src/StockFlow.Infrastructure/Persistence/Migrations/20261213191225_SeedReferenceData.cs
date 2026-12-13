using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

#pragma warning disable CA1814 // Prefer jagged arrays over multidimensional

namespace StockFlow.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class SeedReferenceData : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.InsertData(
                schema: "identity",
                table: "ApplicationRole",
                columns: new[] { "Id", "ConcurrencyStamp", "CreatedAt", "CreatedBy", "Description", "ModifiedAt", "ModifiedBy", "Name", "NormalizedName" },
                values: new object[,]
                {
                    { new Guid("a1000000-0000-0000-0000-000000000001"), "a1000000-0000-0000-0000-000000000001", new DateTime(2026, 12, 14, 0, 0, 0, 0, DateTimeKind.Utc), new Guid("00000000-0000-0000-0000-000000000000"), "Runs the system: users, roles, settings, master data. Does not process stock documents.", null, null, "System Administrator", "SYSTEM ADMINISTRATOR" },
                    { new Guid("a1000000-0000-0000-0000-000000000002"), "a1000000-0000-0000-0000-000000000002", new DateTime(2026, 12, 14, 0, 0, 0, 0, DateTimeKind.Utc), new Guid("00000000-0000-0000-0000-000000000000"), "Owns stock accuracy across all warehouses: approvals, adjustments, transfers, reversals.", null, null, "Inventory Manager", "INVENTORY MANAGER" },
                    { new Guid("a1000000-0000-0000-0000-000000000003"), "a1000000-0000-0000-0000-000000000003", new DateTime(2026, 12, 14, 0, 0, 0, 0, DateTimeKind.Utc), new Guid("00000000-0000-0000-0000-000000000000"), "Runs assigned warehouses: receipts, dispatches, transfers, adjustments.", null, null, "Warehouse Manager", "WAREHOUSE MANAGER" },
                    { new Guid("a1000000-0000-0000-0000-000000000004"), "a1000000-0000-0000-0000-000000000004", new DateTime(2026, 12, 14, 0, 0, 0, 0, DateTimeKind.Utc), new Guid("00000000-0000-0000-0000-000000000000"), "Buys stock for assigned warehouses: suppliers and purchase orders.", null, null, "Purchase Manager", "PURCHASE MANAGER" },
                    { new Guid("a1000000-0000-0000-0000-000000000005"), "a1000000-0000-0000-0000-000000000005", new DateTime(2026, 12, 14, 0, 0, 0, 0, DateTimeKind.Utc), new Guid("00000000-0000-0000-0000-000000000000"), "Sells from assigned warehouses: customers and sales orders.", null, null, "Sales Manager", "SALES MANAGER" },
                    { new Guid("a1000000-0000-0000-0000-000000000006"), "a1000000-0000-0000-0000-000000000006", new DateTime(2026, 12, 14, 0, 0, 0, 0, DateTimeKind.Utc), new Guid("00000000-0000-0000-0000-000000000000"), "Read-only access to stock, orders, dashboard and reports in all warehouses.", null, null, "Viewer", "VIEWER" }
                });

            migrationBuilder.InsertData(
                schema: "setup",
                table: "CompanySetting",
                columns: new[] { "Id", "AdjustmentApprovalThreshold", "BusinessTimeZone", "CompanyName", "CreatedAt", "CreatedBy", "CurrencyCode", "DefaultTaxRatePercent", "LogoBlobPath", "LowStockDigestEnabled", "LowStockDigestRecipients", "LowStockDigestTime", "ModifiedAt", "ModifiedBy", "PoApprovalThreshold", "ReceiptTolerancePercent" },
                values: new object[] { (byte)1, 1000m, "UTC", "StockFlow", new DateTime(2026, 12, 14, 0, 0, 0, 0, DateTimeKind.Utc), new Guid("00000000-0000-0000-0000-000000000000"), "USD", 0m, null, false, null, new TimeOnly(7, 0, 0), null, null, 5000m, 0m });

            migrationBuilder.InsertData(
                schema: "identity",
                table: "RolePermission",
                columns: new[] { "Permission", "RoleId", "CreatedAt", "CreatedBy", "ModifiedAt", "ModifiedBy" },
                values: new object[,]
                {
                    { "AuditLog.View", new Guid("a1000000-0000-0000-0000-000000000001"), new DateTime(2026, 12, 14, 0, 0, 0, 0, DateTimeKind.Utc), new Guid("00000000-0000-0000-0000-000000000000"), null, null },
                    { "Customers.Manage", new Guid("a1000000-0000-0000-0000-000000000001"), new DateTime(2026, 12, 14, 0, 0, 0, 0, DateTimeKind.Utc), new Guid("00000000-0000-0000-0000-000000000000"), null, null },
                    { "Dashboard.View", new Guid("a1000000-0000-0000-0000-000000000001"), new DateTime(2026, 12, 14, 0, 0, 0, 0, DateTimeKind.Utc), new Guid("00000000-0000-0000-0000-000000000000"), null, null },
                    { "Import.Run", new Guid("a1000000-0000-0000-0000-000000000001"), new DateTime(2026, 12, 14, 0, 0, 0, 0, DateTimeKind.Utc), new Guid("00000000-0000-0000-0000-000000000000"), null, null },
                    { "Inventory.View", new Guid("a1000000-0000-0000-0000-000000000001"), new DateTime(2026, 12, 14, 0, 0, 0, 0, DateTimeKind.Utc), new Guid("00000000-0000-0000-0000-000000000000"), null, null },
                    { "MasterData.View", new Guid("a1000000-0000-0000-0000-000000000001"), new DateTime(2026, 12, 14, 0, 0, 0, 0, DateTimeKind.Utc), new Guid("00000000-0000-0000-0000-000000000000"), null, null },
                    { "Products.Manage", new Guid("a1000000-0000-0000-0000-000000000001"), new DateTime(2026, 12, 14, 0, 0, 0, 0, DateTimeKind.Utc), new Guid("00000000-0000-0000-0000-000000000000"), null, null },
                    { "PurchaseOrders.Approve", new Guid("a1000000-0000-0000-0000-000000000001"), new DateTime(2026, 12, 14, 0, 0, 0, 0, DateTimeKind.Utc), new Guid("00000000-0000-0000-0000-000000000000"), null, null },
                    { "PurchaseOrders.View", new Guid("a1000000-0000-0000-0000-000000000001"), new DateTime(2026, 12, 14, 0, 0, 0, 0, DateTimeKind.Utc), new Guid("00000000-0000-0000-0000-000000000000"), null, null },
                    { "Reports.Export", new Guid("a1000000-0000-0000-0000-000000000001"), new DateTime(2026, 12, 14, 0, 0, 0, 0, DateTimeKind.Utc), new Guid("00000000-0000-0000-0000-000000000000"), null, null },
                    { "Reports.View", new Guid("a1000000-0000-0000-0000-000000000001"), new DateTime(2026, 12, 14, 0, 0, 0, 0, DateTimeKind.Utc), new Guid("00000000-0000-0000-0000-000000000000"), null, null },
                    { "Roles.Manage", new Guid("a1000000-0000-0000-0000-000000000001"), new DateTime(2026, 12, 14, 0, 0, 0, 0, DateTimeKind.Utc), new Guid("00000000-0000-0000-0000-000000000000"), null, null },
                    { "SalesOrders.View", new Guid("a1000000-0000-0000-0000-000000000001"), new DateTime(2026, 12, 14, 0, 0, 0, 0, DateTimeKind.Utc), new Guid("00000000-0000-0000-0000-000000000000"), null, null },
                    { "Settings.Manage", new Guid("a1000000-0000-0000-0000-000000000001"), new DateTime(2026, 12, 14, 0, 0, 0, 0, DateTimeKind.Utc), new Guid("00000000-0000-0000-0000-000000000000"), null, null },
                    { "Suppliers.Manage", new Guid("a1000000-0000-0000-0000-000000000001"), new DateTime(2026, 12, 14, 0, 0, 0, 0, DateTimeKind.Utc), new Guid("00000000-0000-0000-0000-000000000000"), null, null },
                    { "Users.Manage", new Guid("a1000000-0000-0000-0000-000000000001"), new DateTime(2026, 12, 14, 0, 0, 0, 0, DateTimeKind.Utc), new Guid("00000000-0000-0000-0000-000000000000"), null, null },
                    { "Warehouses.Manage", new Guid("a1000000-0000-0000-0000-000000000001"), new DateTime(2026, 12, 14, 0, 0, 0, 0, DateTimeKind.Utc), new Guid("00000000-0000-0000-0000-000000000000"), null, null },
                    { "Adjustments.Approve", new Guid("a1000000-0000-0000-0000-000000000002"), new DateTime(2026, 12, 14, 0, 0, 0, 0, DateTimeKind.Utc), new Guid("00000000-0000-0000-0000-000000000000"), null, null },
                    { "Adjustments.Create", new Guid("a1000000-0000-0000-0000-000000000002"), new DateTime(2026, 12, 14, 0, 0, 0, 0, DateTimeKind.Utc), new Guid("00000000-0000-0000-0000-000000000000"), null, null },
                    { "AuditLog.View", new Guid("a1000000-0000-0000-0000-000000000002"), new DateTime(2026, 12, 14, 0, 0, 0, 0, DateTimeKind.Utc), new Guid("00000000-0000-0000-0000-000000000000"), null, null },
                    { "Dashboard.View", new Guid("a1000000-0000-0000-0000-000000000002"), new DateTime(2026, 12, 14, 0, 0, 0, 0, DateTimeKind.Utc), new Guid("00000000-0000-0000-0000-000000000000"), null, null },
                    { "GoodsReceipts.Post", new Guid("a1000000-0000-0000-0000-000000000002"), new DateTime(2026, 12, 14, 0, 0, 0, 0, DateTimeKind.Utc), new Guid("00000000-0000-0000-0000-000000000000"), null, null },
                    { "Import.Run", new Guid("a1000000-0000-0000-0000-000000000002"), new DateTime(2026, 12, 14, 0, 0, 0, 0, DateTimeKind.Utc), new Guid("00000000-0000-0000-0000-000000000000"), null, null },
                    { "Inventory.OpeningStock", new Guid("a1000000-0000-0000-0000-000000000002"), new DateTime(2026, 12, 14, 0, 0, 0, 0, DateTimeKind.Utc), new Guid("00000000-0000-0000-0000-000000000000"), null, null },
                    { "Inventory.View", new Guid("a1000000-0000-0000-0000-000000000002"), new DateTime(2026, 12, 14, 0, 0, 0, 0, DateTimeKind.Utc), new Guid("00000000-0000-0000-0000-000000000000"), null, null },
                    { "MasterData.View", new Guid("a1000000-0000-0000-0000-000000000002"), new DateTime(2026, 12, 14, 0, 0, 0, 0, DateTimeKind.Utc), new Guid("00000000-0000-0000-0000-000000000000"), null, null },
                    { "Products.Manage", new Guid("a1000000-0000-0000-0000-000000000002"), new DateTime(2026, 12, 14, 0, 0, 0, 0, DateTimeKind.Utc), new Guid("00000000-0000-0000-0000-000000000000"), null, null },
                    { "PurchaseOrders.Approve", new Guid("a1000000-0000-0000-0000-000000000002"), new DateTime(2026, 12, 14, 0, 0, 0, 0, DateTimeKind.Utc), new Guid("00000000-0000-0000-0000-000000000000"), null, null },
                    { "PurchaseOrders.View", new Guid("a1000000-0000-0000-0000-000000000002"), new DateTime(2026, 12, 14, 0, 0, 0, 0, DateTimeKind.Utc), new Guid("00000000-0000-0000-0000-000000000000"), null, null },
                    { "Reports.Export", new Guid("a1000000-0000-0000-0000-000000000002"), new DateTime(2026, 12, 14, 0, 0, 0, 0, DateTimeKind.Utc), new Guid("00000000-0000-0000-0000-000000000000"), null, null },
                    { "Reports.View", new Guid("a1000000-0000-0000-0000-000000000002"), new DateTime(2026, 12, 14, 0, 0, 0, 0, DateTimeKind.Utc), new Guid("00000000-0000-0000-0000-000000000000"), null, null },
                    { "Reversals.Post", new Guid("a1000000-0000-0000-0000-000000000002"), new DateTime(2026, 12, 14, 0, 0, 0, 0, DateTimeKind.Utc), new Guid("00000000-0000-0000-0000-000000000000"), null, null },
                    { "SalesDispatches.Post", new Guid("a1000000-0000-0000-0000-000000000002"), new DateTime(2026, 12, 14, 0, 0, 0, 0, DateTimeKind.Utc), new Guid("00000000-0000-0000-0000-000000000000"), null, null },
                    { "SalesOrders.View", new Guid("a1000000-0000-0000-0000-000000000002"), new DateTime(2026, 12, 14, 0, 0, 0, 0, DateTimeKind.Utc), new Guid("00000000-0000-0000-0000-000000000000"), null, null },
                    { "Transfers.Approve", new Guid("a1000000-0000-0000-0000-000000000002"), new DateTime(2026, 12, 14, 0, 0, 0, 0, DateTimeKind.Utc), new Guid("00000000-0000-0000-0000-000000000000"), null, null },
                    { "Transfers.Create", new Guid("a1000000-0000-0000-0000-000000000002"), new DateTime(2026, 12, 14, 0, 0, 0, 0, DateTimeKind.Utc), new Guid("00000000-0000-0000-0000-000000000000"), null, null },
                    { "Transfers.Dispatch", new Guid("a1000000-0000-0000-0000-000000000002"), new DateTime(2026, 12, 14, 0, 0, 0, 0, DateTimeKind.Utc), new Guid("00000000-0000-0000-0000-000000000000"), null, null },
                    { "Transfers.Receive", new Guid("a1000000-0000-0000-0000-000000000002"), new DateTime(2026, 12, 14, 0, 0, 0, 0, DateTimeKind.Utc), new Guid("00000000-0000-0000-0000-000000000000"), null, null },
                    { "Warehouses.Manage", new Guid("a1000000-0000-0000-0000-000000000002"), new DateTime(2026, 12, 14, 0, 0, 0, 0, DateTimeKind.Utc), new Guid("00000000-0000-0000-0000-000000000000"), null, null },
                    { "Adjustments.Create", new Guid("a1000000-0000-0000-0000-000000000003"), new DateTime(2026, 12, 14, 0, 0, 0, 0, DateTimeKind.Utc), new Guid("00000000-0000-0000-0000-000000000000"), null, null },
                    { "Dashboard.View", new Guid("a1000000-0000-0000-0000-000000000003"), new DateTime(2026, 12, 14, 0, 0, 0, 0, DateTimeKind.Utc), new Guid("00000000-0000-0000-0000-000000000000"), null, null },
                    { "GoodsReceipts.Post", new Guid("a1000000-0000-0000-0000-000000000003"), new DateTime(2026, 12, 14, 0, 0, 0, 0, DateTimeKind.Utc), new Guid("00000000-0000-0000-0000-000000000000"), null, null },
                    { "Inventory.View", new Guid("a1000000-0000-0000-0000-000000000003"), new DateTime(2026, 12, 14, 0, 0, 0, 0, DateTimeKind.Utc), new Guid("00000000-0000-0000-0000-000000000000"), null, null },
                    { "MasterData.View", new Guid("a1000000-0000-0000-0000-000000000003"), new DateTime(2026, 12, 14, 0, 0, 0, 0, DateTimeKind.Utc), new Guid("00000000-0000-0000-0000-000000000000"), null, null },
                    { "PurchaseOrders.View", new Guid("a1000000-0000-0000-0000-000000000003"), new DateTime(2026, 12, 14, 0, 0, 0, 0, DateTimeKind.Utc), new Guid("00000000-0000-0000-0000-000000000000"), null, null },
                    { "Reports.Export", new Guid("a1000000-0000-0000-0000-000000000003"), new DateTime(2026, 12, 14, 0, 0, 0, 0, DateTimeKind.Utc), new Guid("00000000-0000-0000-0000-000000000000"), null, null },
                    { "Reports.View", new Guid("a1000000-0000-0000-0000-000000000003"), new DateTime(2026, 12, 14, 0, 0, 0, 0, DateTimeKind.Utc), new Guid("00000000-0000-0000-0000-000000000000"), null, null },
                    { "SalesDispatches.Post", new Guid("a1000000-0000-0000-0000-000000000003"), new DateTime(2026, 12, 14, 0, 0, 0, 0, DateTimeKind.Utc), new Guid("00000000-0000-0000-0000-000000000000"), null, null },
                    { "SalesOrders.View", new Guid("a1000000-0000-0000-0000-000000000003"), new DateTime(2026, 12, 14, 0, 0, 0, 0, DateTimeKind.Utc), new Guid("00000000-0000-0000-0000-000000000000"), null, null },
                    { "Transfers.Create", new Guid("a1000000-0000-0000-0000-000000000003"), new DateTime(2026, 12, 14, 0, 0, 0, 0, DateTimeKind.Utc), new Guid("00000000-0000-0000-0000-000000000000"), null, null },
                    { "Transfers.Dispatch", new Guid("a1000000-0000-0000-0000-000000000003"), new DateTime(2026, 12, 14, 0, 0, 0, 0, DateTimeKind.Utc), new Guid("00000000-0000-0000-0000-000000000000"), null, null },
                    { "Transfers.Receive", new Guid("a1000000-0000-0000-0000-000000000003"), new DateTime(2026, 12, 14, 0, 0, 0, 0, DateTimeKind.Utc), new Guid("00000000-0000-0000-0000-000000000000"), null, null },
                    { "Dashboard.View", new Guid("a1000000-0000-0000-0000-000000000004"), new DateTime(2026, 12, 14, 0, 0, 0, 0, DateTimeKind.Utc), new Guid("00000000-0000-0000-0000-000000000000"), null, null },
                    { "Inventory.View", new Guid("a1000000-0000-0000-0000-000000000004"), new DateTime(2026, 12, 14, 0, 0, 0, 0, DateTimeKind.Utc), new Guid("00000000-0000-0000-0000-000000000000"), null, null },
                    { "MasterData.View", new Guid("a1000000-0000-0000-0000-000000000004"), new DateTime(2026, 12, 14, 0, 0, 0, 0, DateTimeKind.Utc), new Guid("00000000-0000-0000-0000-000000000000"), null, null },
                    { "PurchaseOrders.Create", new Guid("a1000000-0000-0000-0000-000000000004"), new DateTime(2026, 12, 14, 0, 0, 0, 0, DateTimeKind.Utc), new Guid("00000000-0000-0000-0000-000000000000"), null, null },
                    { "PurchaseOrders.View", new Guid("a1000000-0000-0000-0000-000000000004"), new DateTime(2026, 12, 14, 0, 0, 0, 0, DateTimeKind.Utc), new Guid("00000000-0000-0000-0000-000000000000"), null, null },
                    { "Reports.Export", new Guid("a1000000-0000-0000-0000-000000000004"), new DateTime(2026, 12, 14, 0, 0, 0, 0, DateTimeKind.Utc), new Guid("00000000-0000-0000-0000-000000000000"), null, null },
                    { "Reports.View", new Guid("a1000000-0000-0000-0000-000000000004"), new DateTime(2026, 12, 14, 0, 0, 0, 0, DateTimeKind.Utc), new Guid("00000000-0000-0000-0000-000000000000"), null, null },
                    { "Suppliers.Manage", new Guid("a1000000-0000-0000-0000-000000000004"), new DateTime(2026, 12, 14, 0, 0, 0, 0, DateTimeKind.Utc), new Guid("00000000-0000-0000-0000-000000000000"), null, null },
                    { "Customers.Manage", new Guid("a1000000-0000-0000-0000-000000000005"), new DateTime(2026, 12, 14, 0, 0, 0, 0, DateTimeKind.Utc), new Guid("00000000-0000-0000-0000-000000000000"), null, null },
                    { "Dashboard.View", new Guid("a1000000-0000-0000-0000-000000000005"), new DateTime(2026, 12, 14, 0, 0, 0, 0, DateTimeKind.Utc), new Guid("00000000-0000-0000-0000-000000000000"), null, null },
                    { "Inventory.View", new Guid("a1000000-0000-0000-0000-000000000005"), new DateTime(2026, 12, 14, 0, 0, 0, 0, DateTimeKind.Utc), new Guid("00000000-0000-0000-0000-000000000000"), null, null },
                    { "MasterData.View", new Guid("a1000000-0000-0000-0000-000000000005"), new DateTime(2026, 12, 14, 0, 0, 0, 0, DateTimeKind.Utc), new Guid("00000000-0000-0000-0000-000000000000"), null, null },
                    { "Reports.Export", new Guid("a1000000-0000-0000-0000-000000000005"), new DateTime(2026, 12, 14, 0, 0, 0, 0, DateTimeKind.Utc), new Guid("00000000-0000-0000-0000-000000000000"), null, null },
                    { "Reports.View", new Guid("a1000000-0000-0000-0000-000000000005"), new DateTime(2026, 12, 14, 0, 0, 0, 0, DateTimeKind.Utc), new Guid("00000000-0000-0000-0000-000000000000"), null, null },
                    { "SalesOrders.Confirm", new Guid("a1000000-0000-0000-0000-000000000005"), new DateTime(2026, 12, 14, 0, 0, 0, 0, DateTimeKind.Utc), new Guid("00000000-0000-0000-0000-000000000000"), null, null },
                    { "SalesOrders.Create", new Guid("a1000000-0000-0000-0000-000000000005"), new DateTime(2026, 12, 14, 0, 0, 0, 0, DateTimeKind.Utc), new Guid("00000000-0000-0000-0000-000000000000"), null, null },
                    { "SalesOrders.View", new Guid("a1000000-0000-0000-0000-000000000005"), new DateTime(2026, 12, 14, 0, 0, 0, 0, DateTimeKind.Utc), new Guid("00000000-0000-0000-0000-000000000000"), null, null },
                    { "Dashboard.View", new Guid("a1000000-0000-0000-0000-000000000006"), new DateTime(2026, 12, 14, 0, 0, 0, 0, DateTimeKind.Utc), new Guid("00000000-0000-0000-0000-000000000000"), null, null },
                    { "Inventory.View", new Guid("a1000000-0000-0000-0000-000000000006"), new DateTime(2026, 12, 14, 0, 0, 0, 0, DateTimeKind.Utc), new Guid("00000000-0000-0000-0000-000000000000"), null, null },
                    { "MasterData.View", new Guid("a1000000-0000-0000-0000-000000000006"), new DateTime(2026, 12, 14, 0, 0, 0, 0, DateTimeKind.Utc), new Guid("00000000-0000-0000-0000-000000000000"), null, null },
                    { "PurchaseOrders.View", new Guid("a1000000-0000-0000-0000-000000000006"), new DateTime(2026, 12, 14, 0, 0, 0, 0, DateTimeKind.Utc), new Guid("00000000-0000-0000-0000-000000000000"), null, null },
                    { "Reports.Export", new Guid("a1000000-0000-0000-0000-000000000006"), new DateTime(2026, 12, 14, 0, 0, 0, 0, DateTimeKind.Utc), new Guid("00000000-0000-0000-0000-000000000000"), null, null },
                    { "Reports.View", new Guid("a1000000-0000-0000-0000-000000000006"), new DateTime(2026, 12, 14, 0, 0, 0, 0, DateTimeKind.Utc), new Guid("00000000-0000-0000-0000-000000000000"), null, null },
                    { "SalesOrders.View", new Guid("a1000000-0000-0000-0000-000000000006"), new DateTime(2026, 12, 14, 0, 0, 0, 0, DateTimeKind.Utc), new Guid("00000000-0000-0000-0000-000000000000"), null, null }
                });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DeleteData(
                schema: "setup",
                table: "CompanySetting",
                keyColumn: "Id",
                keyValue: (byte)1);

            migrationBuilder.DeleteData(
                schema: "identity",
                table: "RolePermission",
                keyColumns: new[] { "Permission", "RoleId" },
                keyValues: new object[] { "AuditLog.View", new Guid("a1000000-0000-0000-0000-000000000001") });

            migrationBuilder.DeleteData(
                schema: "identity",
                table: "RolePermission",
                keyColumns: new[] { "Permission", "RoleId" },
                keyValues: new object[] { "Customers.Manage", new Guid("a1000000-0000-0000-0000-000000000001") });

            migrationBuilder.DeleteData(
                schema: "identity",
                table: "RolePermission",
                keyColumns: new[] { "Permission", "RoleId" },
                keyValues: new object[] { "Dashboard.View", new Guid("a1000000-0000-0000-0000-000000000001") });

            migrationBuilder.DeleteData(
                schema: "identity",
                table: "RolePermission",
                keyColumns: new[] { "Permission", "RoleId" },
                keyValues: new object[] { "Import.Run", new Guid("a1000000-0000-0000-0000-000000000001") });

            migrationBuilder.DeleteData(
                schema: "identity",
                table: "RolePermission",
                keyColumns: new[] { "Permission", "RoleId" },
                keyValues: new object[] { "Inventory.View", new Guid("a1000000-0000-0000-0000-000000000001") });

            migrationBuilder.DeleteData(
                schema: "identity",
                table: "RolePermission",
                keyColumns: new[] { "Permission", "RoleId" },
                keyValues: new object[] { "MasterData.View", new Guid("a1000000-0000-0000-0000-000000000001") });

            migrationBuilder.DeleteData(
                schema: "identity",
                table: "RolePermission",
                keyColumns: new[] { "Permission", "RoleId" },
                keyValues: new object[] { "Products.Manage", new Guid("a1000000-0000-0000-0000-000000000001") });

            migrationBuilder.DeleteData(
                schema: "identity",
                table: "RolePermission",
                keyColumns: new[] { "Permission", "RoleId" },
                keyValues: new object[] { "PurchaseOrders.Approve", new Guid("a1000000-0000-0000-0000-000000000001") });

            migrationBuilder.DeleteData(
                schema: "identity",
                table: "RolePermission",
                keyColumns: new[] { "Permission", "RoleId" },
                keyValues: new object[] { "PurchaseOrders.View", new Guid("a1000000-0000-0000-0000-000000000001") });

            migrationBuilder.DeleteData(
                schema: "identity",
                table: "RolePermission",
                keyColumns: new[] { "Permission", "RoleId" },
                keyValues: new object[] { "Reports.Export", new Guid("a1000000-0000-0000-0000-000000000001") });

            migrationBuilder.DeleteData(
                schema: "identity",
                table: "RolePermission",
                keyColumns: new[] { "Permission", "RoleId" },
                keyValues: new object[] { "Reports.View", new Guid("a1000000-0000-0000-0000-000000000001") });

            migrationBuilder.DeleteData(
                schema: "identity",
                table: "RolePermission",
                keyColumns: new[] { "Permission", "RoleId" },
                keyValues: new object[] { "Roles.Manage", new Guid("a1000000-0000-0000-0000-000000000001") });

            migrationBuilder.DeleteData(
                schema: "identity",
                table: "RolePermission",
                keyColumns: new[] { "Permission", "RoleId" },
                keyValues: new object[] { "SalesOrders.View", new Guid("a1000000-0000-0000-0000-000000000001") });

            migrationBuilder.DeleteData(
                schema: "identity",
                table: "RolePermission",
                keyColumns: new[] { "Permission", "RoleId" },
                keyValues: new object[] { "Settings.Manage", new Guid("a1000000-0000-0000-0000-000000000001") });

            migrationBuilder.DeleteData(
                schema: "identity",
                table: "RolePermission",
                keyColumns: new[] { "Permission", "RoleId" },
                keyValues: new object[] { "Suppliers.Manage", new Guid("a1000000-0000-0000-0000-000000000001") });

            migrationBuilder.DeleteData(
                schema: "identity",
                table: "RolePermission",
                keyColumns: new[] { "Permission", "RoleId" },
                keyValues: new object[] { "Users.Manage", new Guid("a1000000-0000-0000-0000-000000000001") });

            migrationBuilder.DeleteData(
                schema: "identity",
                table: "RolePermission",
                keyColumns: new[] { "Permission", "RoleId" },
                keyValues: new object[] { "Warehouses.Manage", new Guid("a1000000-0000-0000-0000-000000000001") });

            migrationBuilder.DeleteData(
                schema: "identity",
                table: "RolePermission",
                keyColumns: new[] { "Permission", "RoleId" },
                keyValues: new object[] { "Adjustments.Approve", new Guid("a1000000-0000-0000-0000-000000000002") });

            migrationBuilder.DeleteData(
                schema: "identity",
                table: "RolePermission",
                keyColumns: new[] { "Permission", "RoleId" },
                keyValues: new object[] { "Adjustments.Create", new Guid("a1000000-0000-0000-0000-000000000002") });

            migrationBuilder.DeleteData(
                schema: "identity",
                table: "RolePermission",
                keyColumns: new[] { "Permission", "RoleId" },
                keyValues: new object[] { "AuditLog.View", new Guid("a1000000-0000-0000-0000-000000000002") });

            migrationBuilder.DeleteData(
                schema: "identity",
                table: "RolePermission",
                keyColumns: new[] { "Permission", "RoleId" },
                keyValues: new object[] { "Dashboard.View", new Guid("a1000000-0000-0000-0000-000000000002") });

            migrationBuilder.DeleteData(
                schema: "identity",
                table: "RolePermission",
                keyColumns: new[] { "Permission", "RoleId" },
                keyValues: new object[] { "GoodsReceipts.Post", new Guid("a1000000-0000-0000-0000-000000000002") });

            migrationBuilder.DeleteData(
                schema: "identity",
                table: "RolePermission",
                keyColumns: new[] { "Permission", "RoleId" },
                keyValues: new object[] { "Import.Run", new Guid("a1000000-0000-0000-0000-000000000002") });

            migrationBuilder.DeleteData(
                schema: "identity",
                table: "RolePermission",
                keyColumns: new[] { "Permission", "RoleId" },
                keyValues: new object[] { "Inventory.OpeningStock", new Guid("a1000000-0000-0000-0000-000000000002") });

            migrationBuilder.DeleteData(
                schema: "identity",
                table: "RolePermission",
                keyColumns: new[] { "Permission", "RoleId" },
                keyValues: new object[] { "Inventory.View", new Guid("a1000000-0000-0000-0000-000000000002") });

            migrationBuilder.DeleteData(
                schema: "identity",
                table: "RolePermission",
                keyColumns: new[] { "Permission", "RoleId" },
                keyValues: new object[] { "MasterData.View", new Guid("a1000000-0000-0000-0000-000000000002") });

            migrationBuilder.DeleteData(
                schema: "identity",
                table: "RolePermission",
                keyColumns: new[] { "Permission", "RoleId" },
                keyValues: new object[] { "Products.Manage", new Guid("a1000000-0000-0000-0000-000000000002") });

            migrationBuilder.DeleteData(
                schema: "identity",
                table: "RolePermission",
                keyColumns: new[] { "Permission", "RoleId" },
                keyValues: new object[] { "PurchaseOrders.Approve", new Guid("a1000000-0000-0000-0000-000000000002") });

            migrationBuilder.DeleteData(
                schema: "identity",
                table: "RolePermission",
                keyColumns: new[] { "Permission", "RoleId" },
                keyValues: new object[] { "PurchaseOrders.View", new Guid("a1000000-0000-0000-0000-000000000002") });

            migrationBuilder.DeleteData(
                schema: "identity",
                table: "RolePermission",
                keyColumns: new[] { "Permission", "RoleId" },
                keyValues: new object[] { "Reports.Export", new Guid("a1000000-0000-0000-0000-000000000002") });

            migrationBuilder.DeleteData(
                schema: "identity",
                table: "RolePermission",
                keyColumns: new[] { "Permission", "RoleId" },
                keyValues: new object[] { "Reports.View", new Guid("a1000000-0000-0000-0000-000000000002") });

            migrationBuilder.DeleteData(
                schema: "identity",
                table: "RolePermission",
                keyColumns: new[] { "Permission", "RoleId" },
                keyValues: new object[] { "Reversals.Post", new Guid("a1000000-0000-0000-0000-000000000002") });

            migrationBuilder.DeleteData(
                schema: "identity",
                table: "RolePermission",
                keyColumns: new[] { "Permission", "RoleId" },
                keyValues: new object[] { "SalesDispatches.Post", new Guid("a1000000-0000-0000-0000-000000000002") });

            migrationBuilder.DeleteData(
                schema: "identity",
                table: "RolePermission",
                keyColumns: new[] { "Permission", "RoleId" },
                keyValues: new object[] { "SalesOrders.View", new Guid("a1000000-0000-0000-0000-000000000002") });

            migrationBuilder.DeleteData(
                schema: "identity",
                table: "RolePermission",
                keyColumns: new[] { "Permission", "RoleId" },
                keyValues: new object[] { "Transfers.Approve", new Guid("a1000000-0000-0000-0000-000000000002") });

            migrationBuilder.DeleteData(
                schema: "identity",
                table: "RolePermission",
                keyColumns: new[] { "Permission", "RoleId" },
                keyValues: new object[] { "Transfers.Create", new Guid("a1000000-0000-0000-0000-000000000002") });

            migrationBuilder.DeleteData(
                schema: "identity",
                table: "RolePermission",
                keyColumns: new[] { "Permission", "RoleId" },
                keyValues: new object[] { "Transfers.Dispatch", new Guid("a1000000-0000-0000-0000-000000000002") });

            migrationBuilder.DeleteData(
                schema: "identity",
                table: "RolePermission",
                keyColumns: new[] { "Permission", "RoleId" },
                keyValues: new object[] { "Transfers.Receive", new Guid("a1000000-0000-0000-0000-000000000002") });

            migrationBuilder.DeleteData(
                schema: "identity",
                table: "RolePermission",
                keyColumns: new[] { "Permission", "RoleId" },
                keyValues: new object[] { "Warehouses.Manage", new Guid("a1000000-0000-0000-0000-000000000002") });

            migrationBuilder.DeleteData(
                schema: "identity",
                table: "RolePermission",
                keyColumns: new[] { "Permission", "RoleId" },
                keyValues: new object[] { "Adjustments.Create", new Guid("a1000000-0000-0000-0000-000000000003") });

            migrationBuilder.DeleteData(
                schema: "identity",
                table: "RolePermission",
                keyColumns: new[] { "Permission", "RoleId" },
                keyValues: new object[] { "Dashboard.View", new Guid("a1000000-0000-0000-0000-000000000003") });

            migrationBuilder.DeleteData(
                schema: "identity",
                table: "RolePermission",
                keyColumns: new[] { "Permission", "RoleId" },
                keyValues: new object[] { "GoodsReceipts.Post", new Guid("a1000000-0000-0000-0000-000000000003") });

            migrationBuilder.DeleteData(
                schema: "identity",
                table: "RolePermission",
                keyColumns: new[] { "Permission", "RoleId" },
                keyValues: new object[] { "Inventory.View", new Guid("a1000000-0000-0000-0000-000000000003") });

            migrationBuilder.DeleteData(
                schema: "identity",
                table: "RolePermission",
                keyColumns: new[] { "Permission", "RoleId" },
                keyValues: new object[] { "MasterData.View", new Guid("a1000000-0000-0000-0000-000000000003") });

            migrationBuilder.DeleteData(
                schema: "identity",
                table: "RolePermission",
                keyColumns: new[] { "Permission", "RoleId" },
                keyValues: new object[] { "PurchaseOrders.View", new Guid("a1000000-0000-0000-0000-000000000003") });

            migrationBuilder.DeleteData(
                schema: "identity",
                table: "RolePermission",
                keyColumns: new[] { "Permission", "RoleId" },
                keyValues: new object[] { "Reports.Export", new Guid("a1000000-0000-0000-0000-000000000003") });

            migrationBuilder.DeleteData(
                schema: "identity",
                table: "RolePermission",
                keyColumns: new[] { "Permission", "RoleId" },
                keyValues: new object[] { "Reports.View", new Guid("a1000000-0000-0000-0000-000000000003") });

            migrationBuilder.DeleteData(
                schema: "identity",
                table: "RolePermission",
                keyColumns: new[] { "Permission", "RoleId" },
                keyValues: new object[] { "SalesDispatches.Post", new Guid("a1000000-0000-0000-0000-000000000003") });

            migrationBuilder.DeleteData(
                schema: "identity",
                table: "RolePermission",
                keyColumns: new[] { "Permission", "RoleId" },
                keyValues: new object[] { "SalesOrders.View", new Guid("a1000000-0000-0000-0000-000000000003") });

            migrationBuilder.DeleteData(
                schema: "identity",
                table: "RolePermission",
                keyColumns: new[] { "Permission", "RoleId" },
                keyValues: new object[] { "Transfers.Create", new Guid("a1000000-0000-0000-0000-000000000003") });

            migrationBuilder.DeleteData(
                schema: "identity",
                table: "RolePermission",
                keyColumns: new[] { "Permission", "RoleId" },
                keyValues: new object[] { "Transfers.Dispatch", new Guid("a1000000-0000-0000-0000-000000000003") });

            migrationBuilder.DeleteData(
                schema: "identity",
                table: "RolePermission",
                keyColumns: new[] { "Permission", "RoleId" },
                keyValues: new object[] { "Transfers.Receive", new Guid("a1000000-0000-0000-0000-000000000003") });

            migrationBuilder.DeleteData(
                schema: "identity",
                table: "RolePermission",
                keyColumns: new[] { "Permission", "RoleId" },
                keyValues: new object[] { "Dashboard.View", new Guid("a1000000-0000-0000-0000-000000000004") });

            migrationBuilder.DeleteData(
                schema: "identity",
                table: "RolePermission",
                keyColumns: new[] { "Permission", "RoleId" },
                keyValues: new object[] { "Inventory.View", new Guid("a1000000-0000-0000-0000-000000000004") });

            migrationBuilder.DeleteData(
                schema: "identity",
                table: "RolePermission",
                keyColumns: new[] { "Permission", "RoleId" },
                keyValues: new object[] { "MasterData.View", new Guid("a1000000-0000-0000-0000-000000000004") });

            migrationBuilder.DeleteData(
                schema: "identity",
                table: "RolePermission",
                keyColumns: new[] { "Permission", "RoleId" },
                keyValues: new object[] { "PurchaseOrders.Create", new Guid("a1000000-0000-0000-0000-000000000004") });

            migrationBuilder.DeleteData(
                schema: "identity",
                table: "RolePermission",
                keyColumns: new[] { "Permission", "RoleId" },
                keyValues: new object[] { "PurchaseOrders.View", new Guid("a1000000-0000-0000-0000-000000000004") });

            migrationBuilder.DeleteData(
                schema: "identity",
                table: "RolePermission",
                keyColumns: new[] { "Permission", "RoleId" },
                keyValues: new object[] { "Reports.Export", new Guid("a1000000-0000-0000-0000-000000000004") });

            migrationBuilder.DeleteData(
                schema: "identity",
                table: "RolePermission",
                keyColumns: new[] { "Permission", "RoleId" },
                keyValues: new object[] { "Reports.View", new Guid("a1000000-0000-0000-0000-000000000004") });

            migrationBuilder.DeleteData(
                schema: "identity",
                table: "RolePermission",
                keyColumns: new[] { "Permission", "RoleId" },
                keyValues: new object[] { "Suppliers.Manage", new Guid("a1000000-0000-0000-0000-000000000004") });

            migrationBuilder.DeleteData(
                schema: "identity",
                table: "RolePermission",
                keyColumns: new[] { "Permission", "RoleId" },
                keyValues: new object[] { "Customers.Manage", new Guid("a1000000-0000-0000-0000-000000000005") });

            migrationBuilder.DeleteData(
                schema: "identity",
                table: "RolePermission",
                keyColumns: new[] { "Permission", "RoleId" },
                keyValues: new object[] { "Dashboard.View", new Guid("a1000000-0000-0000-0000-000000000005") });

            migrationBuilder.DeleteData(
                schema: "identity",
                table: "RolePermission",
                keyColumns: new[] { "Permission", "RoleId" },
                keyValues: new object[] { "Inventory.View", new Guid("a1000000-0000-0000-0000-000000000005") });

            migrationBuilder.DeleteData(
                schema: "identity",
                table: "RolePermission",
                keyColumns: new[] { "Permission", "RoleId" },
                keyValues: new object[] { "MasterData.View", new Guid("a1000000-0000-0000-0000-000000000005") });

            migrationBuilder.DeleteData(
                schema: "identity",
                table: "RolePermission",
                keyColumns: new[] { "Permission", "RoleId" },
                keyValues: new object[] { "Reports.Export", new Guid("a1000000-0000-0000-0000-000000000005") });

            migrationBuilder.DeleteData(
                schema: "identity",
                table: "RolePermission",
                keyColumns: new[] { "Permission", "RoleId" },
                keyValues: new object[] { "Reports.View", new Guid("a1000000-0000-0000-0000-000000000005") });

            migrationBuilder.DeleteData(
                schema: "identity",
                table: "RolePermission",
                keyColumns: new[] { "Permission", "RoleId" },
                keyValues: new object[] { "SalesOrders.Confirm", new Guid("a1000000-0000-0000-0000-000000000005") });

            migrationBuilder.DeleteData(
                schema: "identity",
                table: "RolePermission",
                keyColumns: new[] { "Permission", "RoleId" },
                keyValues: new object[] { "SalesOrders.Create", new Guid("a1000000-0000-0000-0000-000000000005") });

            migrationBuilder.DeleteData(
                schema: "identity",
                table: "RolePermission",
                keyColumns: new[] { "Permission", "RoleId" },
                keyValues: new object[] { "SalesOrders.View", new Guid("a1000000-0000-0000-0000-000000000005") });

            migrationBuilder.DeleteData(
                schema: "identity",
                table: "RolePermission",
                keyColumns: new[] { "Permission", "RoleId" },
                keyValues: new object[] { "Dashboard.View", new Guid("a1000000-0000-0000-0000-000000000006") });

            migrationBuilder.DeleteData(
                schema: "identity",
                table: "RolePermission",
                keyColumns: new[] { "Permission", "RoleId" },
                keyValues: new object[] { "Inventory.View", new Guid("a1000000-0000-0000-0000-000000000006") });

            migrationBuilder.DeleteData(
                schema: "identity",
                table: "RolePermission",
                keyColumns: new[] { "Permission", "RoleId" },
                keyValues: new object[] { "MasterData.View", new Guid("a1000000-0000-0000-0000-000000000006") });

            migrationBuilder.DeleteData(
                schema: "identity",
                table: "RolePermission",
                keyColumns: new[] { "Permission", "RoleId" },
                keyValues: new object[] { "PurchaseOrders.View", new Guid("a1000000-0000-0000-0000-000000000006") });

            migrationBuilder.DeleteData(
                schema: "identity",
                table: "RolePermission",
                keyColumns: new[] { "Permission", "RoleId" },
                keyValues: new object[] { "Reports.Export", new Guid("a1000000-0000-0000-0000-000000000006") });

            migrationBuilder.DeleteData(
                schema: "identity",
                table: "RolePermission",
                keyColumns: new[] { "Permission", "RoleId" },
                keyValues: new object[] { "Reports.View", new Guid("a1000000-0000-0000-0000-000000000006") });

            migrationBuilder.DeleteData(
                schema: "identity",
                table: "RolePermission",
                keyColumns: new[] { "Permission", "RoleId" },
                keyValues: new object[] { "SalesOrders.View", new Guid("a1000000-0000-0000-0000-000000000006") });

            migrationBuilder.DeleteData(
                schema: "identity",
                table: "ApplicationRole",
                keyColumn: "Id",
                keyValue: new Guid("a1000000-0000-0000-0000-000000000001"));

            migrationBuilder.DeleteData(
                schema: "identity",
                table: "ApplicationRole",
                keyColumn: "Id",
                keyValue: new Guid("a1000000-0000-0000-0000-000000000002"));

            migrationBuilder.DeleteData(
                schema: "identity",
                table: "ApplicationRole",
                keyColumn: "Id",
                keyValue: new Guid("a1000000-0000-0000-0000-000000000003"));

            migrationBuilder.DeleteData(
                schema: "identity",
                table: "ApplicationRole",
                keyColumn: "Id",
                keyValue: new Guid("a1000000-0000-0000-0000-000000000004"));

            migrationBuilder.DeleteData(
                schema: "identity",
                table: "ApplicationRole",
                keyColumn: "Id",
                keyValue: new Guid("a1000000-0000-0000-0000-000000000005"));

            migrationBuilder.DeleteData(
                schema: "identity",
                table: "ApplicationRole",
                keyColumn: "Id",
                keyValue: new Guid("a1000000-0000-0000-0000-000000000006"));
        }
    }
}
