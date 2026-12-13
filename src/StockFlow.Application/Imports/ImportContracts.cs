using StockFlow.Application.Security;

namespace StockFlow.Application.Imports;

/// <summary>The import entities in the required order (06-reports-quality-overview "Import templates").</summary>
public enum ImportEntity { Categories, Units, Products, Warehouses, Suppliers, Customers, OpeningStock }

/// <summary>Wizard step 1 (S-41): one importable entity with its template columns and where its list lives.</summary>
public sealed record ImportEntityInfo(
    ImportEntity Entity, string Slug, string Title, IReadOnlyList<string> Columns, IReadOnlyList<string> RequiredColumns,
    string ListUrl, string Permission, bool CommitAvailable);

/// <summary>One row-level problem: line number in the file (header = row 1), column and message.</summary>
public sealed record ImportRowError(int Row, string? Column, string Message);

/// <summary>Dry-run result (BR-MD-10): counts and every row-level error. Commit is allowed only when there are no errors.</summary>
public sealed record ImportDryRunResultDto(
    string Entity, int TotalRows, int RowsToAdd, int RowsWithErrors, IReadOnlyList<ImportRowError> Errors, bool CanCommit);

/// <summary>Commit result: records created, and the list to open.</summary>
public sealed record ImportCommitResultDto(string Entity, int Created, string ListUrl);

/// <summary>One data row of an opening-stock file, as raw text (validated by <see cref="IOpeningStockImporter"/>).</summary>
public sealed record OpeningStockImportRow(int Row, string? Sku, string? WarehouseCode, string? Quantity, string? UnitCost);

/// <summary>
/// Opening-stock import (template: Sku, WarehouseCode, Quantity, UnitCost). The import wizard calls
/// <see cref="ValidateAsync"/> for the dry run and <see cref="CommitAsync"/> for the commit, inside one transaction.
/// Commit must create one Opening Stock adjustment per warehouse and post it through the posting service
/// (BR-ADJ-06); it is implemented by the adjustments module. Until then the master-data implementation
/// (OpeningStockImportService) validates every row and its commit throws a clear "not available yet" error.
/// </summary>
public interface IOpeningStockImporter
{
    /// <summary>False until the posting engine can post opening stock; the wizard then disables Commit.</summary>
    bool CommitAvailable { get; }

    /// <summary>
    /// Validates every row: Sku exists and is active; WarehouseCode exists, is active and in the user's scope;
    /// Quantity &gt; 0 with ≤ 4 decimals and whole when the unit has no decimals; UnitCost required, ≥ 0, ≤ 4 decimals;
    /// no earlier transactions for that product and warehouse; one row per product and warehouse.
    /// </summary>
    Task<IReadOnlyList<ImportRowError>> ValidateAsync(IReadOnlyList<OpeningStockImportRow> rows, CancellationToken cancellationToken = default);

    /// <summary>Posts the (already validated) rows; returns the number of rows posted. Requires Inventory.OpeningStock.</summary>
    Task<int> CommitAsync(IReadOnlyList<OpeningStockImportRow> rows, CancellationToken cancellationToken = default);
}

/// <summary>Templates and metadata for every import entity.</summary>
public static class ImportCatalog
{
    private static readonly string[] Address = ["AddressLine1", "AddressLine2", "City", "Region", "PostalCode", "Country"];

    public static readonly IReadOnlyList<ImportEntityInfo> Entities =
    [
        new(ImportEntity.Categories, "categories", "Categories", ["Name", "ParentName"], ["Name"], "/categories", Permissions.ImportRun, true),
        new(ImportEntity.Units, "units", "Units of measure", ["Code", "Name", "AllowsDecimal"], ["Code", "Name"], "/units", Permissions.ImportRun, true),
        new(ImportEntity.Products, "products", "Products",
            ["Sku", "Name", "Category", "SubCategory", "UnitCode", "Description", "Barcode", "MinimumStock", "DefaultPurchasePrice", "DefaultSalesPrice"],
            ["Sku", "Name", "Category", "UnitCode"], "/products", Permissions.ImportRun, true),
        new(ImportEntity.Warehouses, "warehouses", "Warehouses",
            ["Code", "Name", "AddressLine1", "AddressLine2", "City", "Region", "PostalCode", "Country", "ContactPerson", "Phone", "Email"],
            ["Code", "Name", "AddressLine1", "City", "Country"], "/warehouses", Permissions.ImportRun, true),
        new(ImportEntity.Suppliers, "suppliers", "Suppliers",
            ["Code", "Name", "ContactPerson", "Phone", "Email", .. Address, "TaxIdentifier"], ["Code", "Name"], "/suppliers", Permissions.ImportRun, true),
        new(ImportEntity.Customers, "customers", "Customers",
            ["Code", "Name", "ContactPerson", "Phone", "Email", .. Address.Select(a => "Billing" + a), .. Address.Select(a => "Shipping" + a)],
            ["Code", "Name"], "/customers", Permissions.ImportRun, true),
        new(ImportEntity.OpeningStock, "opening-stock", "Opening stock", ["Sku", "WarehouseCode", "Quantity", "UnitCost"],
            ["Sku", "WarehouseCode", "Quantity", "UnitCost"], "/inventory", Permissions.InventoryOpeningStock, false),
    ];

    public static ImportEntityInfo? Find(string? slug) =>
        Entities.FirstOrDefault(e => string.Equals(e.Slug, slug?.Trim(), StringComparison.OrdinalIgnoreCase)
                                     || string.Equals(e.Entity.ToString(), slug?.Trim(), StringComparison.OrdinalIgnoreCase));
}
