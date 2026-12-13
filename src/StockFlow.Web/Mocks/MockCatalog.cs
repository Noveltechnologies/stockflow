using StockFlow.Application.Lookups;
using StockFlow.Application.Sales.Contracts;

namespace StockFlow.Web.Mocks;

public sealed record MockProduct(int Id, string Sku, string Name, string Unit, bool AllowsDecimal, decimal PurchasePrice, decimal SalesPrice, bool IsActive = true);

public sealed record MockPartner(int Id, string Code, string Name, string? Contact = null, string? Email = null, string? Phone = null, ShippingAddressDto? Address = null);

/// <summary>
/// Master data used by the order mocks (UI-R6): the mockups' products, suppliers and customers. Ids sit in a reserved
/// range (9000+) so they never clash with real rows. Warehouses are the real seeded MAIN / NORTH / SOUTH.
/// </summary>
public sealed class MockCatalog
{
    public const int ProductIdBase = 9000;
    public const int SupplierIdBase = 9100;
    public const int CustomerIdBase = 9200;

    public MockCatalog(IReadOnlyList<WarehouseRefDto> warehouses)
    {
        Warehouses = warehouses;
        Main = ByCode("MAIN");
        North = ByCode("NORTH");
        South = ByCode("SOUTH");
    }

    /// <summary>Default warehouses when the database cannot be read (ids as created by the demo seed).</summary>
    public static IReadOnlyList<WarehouseRefDto> DefaultWarehouses { get; } =
    [
        new(1, "MAIN", "Main Warehouse"),
        new(2, "NORTH", "North Depot"),
        new(3, "SOUTH", "South Depot"),
    ];

    public IReadOnlyList<WarehouseRefDto> Warehouses { get; }
    public WarehouseRefDto Main { get; }
    public WarehouseRefDto North { get; }
    public WarehouseRefDto South { get; }

    private WarehouseRefDto ByCode(string code) =>
        Warehouses.FirstOrDefault(w => w.Code == code) ?? DefaultWarehouses.First(w => w.Code == code);

    public WarehouseRefDto? Warehouse(int id) => Warehouses.FirstOrDefault(w => w.WarehouseId == id);

    public static bool IsMockProduct(int id) => id > ProductIdBase && id < SupplierIdBase;
    public static bool IsMockSupplier(int id) => id > SupplierIdBase && id < CustomerIdBase;
    public static bool IsMockCustomer(int id) => id > CustomerIdBase && id < CustomerIdBase + 100;

    public static readonly IReadOnlyList<MockProduct> Products =
    [
        new(9001, "SKU-1001", "Steel bolt M8 × 40", "PCS", false, 0.40m, 0.75m),
        new(9002, "SKU-1188", "Hex nut M8", "PCS", false, 0.14m, 0.29m),
        new(9003, "SKU-1210", "Washer M8 zinc", "PCS", false, 0.05m, 0.12m),
        new(9004, "SKU-2040", "Packing tape 48 mm", "ROLL", false, 2.80m, 4.20m),
        new(9005, "SKU-2201", "Cable tie 200 mm", "PCS", false, 0.055m, 0.12m),
        new(9006, "SKU-3310", "Pallet wrap 500 mm", "ROLL", false, 17.90m, 26.50m),
        new(9007, "SKU-4105", "Safety gloves, size L", "PAIR", false, 3.10m, 5.90m),
        new(9008, "SKU-4410", "Hi-vis vest, size XL", "PCS", false, 6.75m, 12.50m),
        new(9009, "SKU-5002", "Lubricant spray 400 ml", "CAN", false, 5.40m, 8.90m),
        new(9010, "SKU-5150", "Degreaser 5 L", "CAN", false, 14.20m, 22.00m, IsActive: false),
        new(9011, "SKU-1305", "Threaded rod M8 × 1 m", "PCS", false, 1.85m, 3.20m),
        new(9012, "SKU-1420", "Wood screw 4 × 40, box of 200", "BOX", false, 4.60m, 7.90m),
        new(9013, "SKU-2105", "Stretch film 23 µm", "ROLL", false, 9.80m, 15.50m),
        new(9014, "SKU-2310", "Corrugated box 400 × 300 × 300", "PCS", false, 0.95m, 1.80m),
        new(9015, "SKU-3120", "Bubble wrap 1 m × 50 m", "ROLL", false, 12.40m, 19.90m),
        new(9016, "SKU-4220", "Safety glasses, clear", "PCS", false, 2.10m, 4.50m),
        new(9017, "SKU-4630", "Ear plugs, pair", "PAIR", false, 0.18m, 0.45m),
        new(9018, "SKU-5310", "Grease cartridge 400 g", "CAN", false, 3.90m, 6.80m),
        new(9019, "SKU-6010", "Cable 3 × 1.5 mm²", "M", true, 0.62m, 1.10m),
        new(9020, "SKU-6120", "Electrical tape 19 mm", "ROLL", false, 0.48m, 1.10m),
    ];

    public static readonly IReadOnlyList<MockPartner> Suppliers =
    [
        new(9101, "SUP-001", "Northline Fasteners Ltd", "Dana Whitfield", "orders@northline.example", "+1 555 0101"),
        new(9102, "SUP-002", "Pack-Right Supplies", "Owen Price", "sales@packright.example", "+1 555 0102"),
        new(9103, "SUP-003", "SafeGuard PPE Co.", "Mira Kowalski", "trade@safeguard.example", "+1 555 0103"),
        new(9104, "SUP-004", "Delta Industrial Lubricants", "Sam Ortega", "orders@deltalube.example", "+1 555 0104"),
        new(9105, "SUP-005", "Cablecraft Electrical", "Ruth Adeyemi", "sales@cablecraft.example", "+1 555 0105"),
        new(9106, "SUP-006", "Meridian Packaging", "Leo Fischer", "hello@meridianpack.example", "+1 555 0106"),
        new(9107, "SUP-007", "Ironclad Hardware", "Gwen Hart", "orders@ironclad.example", "+1 555 0107"),
        new(9108, "SUP-008", "Polar Films Ltd", "Ivan Petrov", "sales@polarfilms.example", "+1 555 0108"),
        new(9109, "SUP-009", "Summit Safety Wear", "Nora Quinn", "orders@summitsafety.example", "+1 555 0109"),
        new(9110, "SUP-010", "Riverside Tools & Supply", "Ken Mori", "trade@riversidetools.example", "+1 555 0110"),
    ];

    public static readonly IReadOnlyList<MockPartner> Customers =
    [
        new(9201, "CUS-001", "Harbour Logistics Ltd", "Elena Marsh", "purchasing@harbourlogistics.example", "+1 555 0201",
            Address("Unit 4, Quay Road", "Port District", "Springfield", "IL", "62701", "United States")),
        new(9202, "CUS-002", "Brightside Construction", "Ahmed Saleh", "buying@brightside.example", "+1 555 0202",
            Address("88 Foundry Lane", null, "Riverton", "WY", "82501", "United States")),
        new(9203, "CUS-003", "Kestrel Engineering", "Fiona Grant", "stores@kestrel.example", "+1 555 0203",
            Address("Kestrel House", "12 Mill Street", "Lakeside", "CA", "92040", "United States")),
        new(9204, "CUS-004", "Lakeside Facilities Management", "Pedro Alves", "fm@lakesidefm.example", "+1 555 0204",
            Address("3 Shore Drive", null, "Lakeside", "CA", "92040", "United States")),
        new(9205, "CUS-005", "Northgate Retail Group", "Hannah Cole", "supply@northgate.example", "+1 555 0205",
            Address("Distribution Centre 2", "Northgate Park", "Riverton", "WY", "82501", "United States")),
        new(9206, "CUS-006", "Oakridge Manufacturing", "Victor Lin", "procurement@oakridge.example", "+1 555 0206",
            Address("400 Oakridge Way", null, "Springfield", "IL", "62702", "United States")),
        new(9207, "CUS-007", "Pinecrest Builders", "Grace Obi", "site@pinecrest.example", "+1 555 0207",
            Address("17 Timber Road", null, "Springfield", "IL", "62703", "United States")),
        new(9208, "CUS-008", "Quayside Marine Services", "Tomas Berg", "parts@quayside.example", "+1 555 0208",
            Address("Berth 9", "Harbour Estate", "Springfield", "IL", "62701", "United States")),
        new(9209, "CUS-009", "Redwood Distribution", "Alicia Reyes", "inbound@redwood.example", "+1 555 0209",
            Address("55 Redwood Avenue", null, "Lakeside", "CA", "92041", "United States")),
        new(9210, "CUS-010", "Silverline Fit-Out", "Jonas Weber", "orders@silverline.example", "+1 555 0210",
            Address("9 Silver Street", null, "Riverton", "WY", "82502", "United States")),
        new(9211, "CUS-011", "Thornbury Automotive", "Keisha Brown", "workshop@thornbury.example", "+1 555 0211",
            Address("Thornbury Garage", "2 Station Road", "Springfield", "IL", "62704", "United States")),
        new(9212, "CUS-012", "Upland Farm Supplies", "Rory Doyle", "shop@upland.example", "+1 555 0212",
            Address("Upland Farm", "County Road 7", "Riverton", "WY", "82503", "United States")),
        new(9213, "CUS-013", "Vantage Warehousing", "Mei Tan", "ops@vantage.example", "+1 555 0213",
            Address("Bay 3, Vantage Park", null, "Lakeside", "CA", "92042", "United States")),
        new(9214, "CUS-014", "Westfield Property Services", "Callum Reid", "maintenance@westfield.example", "+1 555 0214",
            Address("21 Westfield Road", null, "Springfield", "IL", "62705", "United States")),
        new(9215, "CUS-015", "Yardley Electrical Contractors", "Ines Duarte", "stores@yardley.example", "+1 555 0215",
            Address("6 Volt Yard", null, "Riverton", "WY", "82504", "United States")),
    ];

    private static ShippingAddressDto Address(string l1, string? l2, string city, string region, string postal, string country) =>
        new() { AddressLine1 = l1, AddressLine2 = l2, City = city, Region = region, PostalCode = postal, Country = country };

    public static MockProduct? Product(int id) => Products.FirstOrDefault(p => p.Id == id);
    public static MockProduct ProductBySku(string sku) => Products.First(p => p.Sku == sku);
    public static MockPartner? Supplier(int id) => Suppliers.FirstOrDefault(p => p.Id == id);
    public static MockPartner SupplierNamed(string name) => Suppliers.First(p => p.Name == name);
    public static MockPartner? Customer(int id) => Customers.FirstOrDefault(p => p.Id == id);
    public static MockPartner CustomerNamed(string name) => Customers.First(p => p.Name == name);

    public static PartnerLookupDto ToLookup(MockPartner p) => new(p.Id, p.Code, p.Name, p.Contact, p.Email, p.Phone);
}
