namespace StockFlow.Web.Components.Pages.MasterData.Common;

/// <summary>The six address columns used by warehouses, suppliers and customers (billing / shipping).</summary>
public sealed class AddressModel
{
    public string? Line1 { get; set; }
    public string? Line2 { get; set; }
    public string? City { get; set; }
    public string? Region { get; set; }
    public string? PostalCode { get; set; }
    public string? Country { get; set; }

    public string Snapshot() => $"{Line1}|{Line2}|{City}|{Region}|{PostalCode}|{Country}";

    public void CopyFrom(AddressModel other)
    {
        Line1 = other.Line1;
        Line2 = other.Line2;
        City = other.City;
        Region = other.Region;
        PostalCode = other.PostalCode;
        Country = other.Country;
    }

    /// <summary>Multi-line text for detail pages.</summary>
    public static string Format(params string?[] parts) =>
        string.Join(Environment.NewLine, parts.Where(p => !string.IsNullOrWhiteSpace(p)));
}
