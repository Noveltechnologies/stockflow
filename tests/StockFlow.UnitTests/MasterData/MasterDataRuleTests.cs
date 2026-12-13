using System.Text;
using ClosedXML.Excel;
using StockFlow.Application.Exports;
using StockFlow.Application.Imports;
using StockFlow.Application.MasterData;
using StockFlow.Application.Search;

namespace StockFlow.UnitTests.MasterData;

public class MasterDataRuleTests
{
    [Theory]
    [InlineData(" bolt-m8x40 ", "BOLT-M8X40", true)]
    [InlineData("a_b.c-1", "A_B.C-1", true)]
    [InlineData("has space", "HAS SPACE", false)]
    [InlineData("slash/no", "SLASH/NO", false)]
    [InlineData("", "", false)]
    public void BR_MD_01_sku_is_trimmed_upper_cased_and_limited_to_A_Z_0_9_dash_underscore_dot(string input, string normalized, bool valid)
    {
        var sku = MasterDataRules.NormalizeSku(input);

        Assert.Equal(normalized, sku);
        Assert.Equal(valid, MasterDataRules.IsValidSku(sku));
    }

    [Fact]
    public void BR_MD_01_sku_longer_than_50_characters_is_invalid()
    {
        Assert.True(MasterDataRules.IsValidSku(new string('A', 50)));
        Assert.False(MasterDataRules.IsValidSku(new string('A', 51)));
    }

    [Theory]
    [InlineData("buyer@example.com", true)]
    [InlineData("not-an-email", false)]
    [InlineData("a@b", false)]
    public void Email_format_is_checked(string email, bool valid) => Assert.Equal(valid, MasterDataRules.IsValidEmail(email));

    [Fact]
    public void Search_combine_fills_eight_slots_fairly_in_group_order()
    {
        static List<SearchResultDto> Group(SearchResultKind kind, int n) =>
            Enumerable.Range(1, n).Select(i => new SearchResultDto(kind, $"{kind}{i}", null, "/")).ToList();

        var all = SearchService.Combine(Group(SearchResultKind.Document, 8), Group(SearchResultKind.Product, 8), Group(SearchResultKind.Partner, 8));
        Assert.Equal(8, all.Count);
        Assert.Equal(3, all.Count(r => r.Kind == SearchResultKind.Document));
        Assert.Equal(3, all.Count(r => r.Kind == SearchResultKind.Product));
        Assert.Equal(2, all.Count(r => r.Kind == SearchResultKind.Partner));
        Assert.Equal(SearchResultKind.Document, all[0].Kind);
        Assert.Equal(SearchResultKind.Partner, all[^1].Kind);

        var sparse = SearchService.Combine(Group(SearchResultKind.Document, 1), Group(SearchResultKind.Product, 10), Group(SearchResultKind.Partner, 0));
        Assert.Equal(8, sparse.Count);
        Assert.Equal(7, sparse.Count(r => r.Kind == SearchResultKind.Product));
    }
}

public class TabularExportTests
{
    private sealed record Row(string Sku, decimal Qty, string Note);

    private static readonly ExportColumn<Row>[] Columns =
    [
        new("SKU", r => r.Sku),
        new("Quantity", r => r.Qty, ExportValueKind.Quantity),
        new("Note", r => r.Note),
    ];

    [Fact]
    public void Csv_export_has_utf8_bom_header_invariant_numbers_and_escapes_formulas()
    {
        var bytes = TabularExport.ToCsv(Columns, [new Row("A-1", 1234.5m, "=HYPERLINK(\"x\")"), new Row("B,2", 0m, "plain")]);

        Assert.Equal(new byte[] { 0xEF, 0xBB, 0xBF }, bytes[..3]);
        var lines = Encoding.UTF8.GetString(bytes[3..]).Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal("SKU,Quantity,Note", lines[0]);
        Assert.StartsWith("A-1,1234.5,", lines[1]);
        Assert.Contains("'=HYPERLINK", lines[1]);
        Assert.StartsWith("\"B,2\",0,plain", lines[2]);
    }

    [Fact]
    public void Build_names_the_file_with_timestamp_and_content_type()
    {
        var at = new DateTime(2026, 3, 4, 5, 6, 0);
        var csv = TabularExport.Build("products", ExportFormat.Csv, Columns, [], at);
        var xlsx = TabularExport.Build("products", ExportFormat.Xlsx, Columns, [new Row("A", 1, "")], at);

        Assert.Equal("products-20260304-0506.csv", csv.FileName);
        Assert.Equal("text/csv", csv.ContentType);
        Assert.Equal("products-20260304-0506.xlsx", xlsx.FileName);
        using var book = new XLWorkbook(new MemoryStream(xlsx.Content));
        var sheet = book.Worksheets.First();
        Assert.Equal("SKU", sheet.Cell(1, 1).GetString());
        Assert.Equal(1m, sheet.Cell(2, 2).GetValue<decimal>());
    }

    [Theory]
    [InlineData(null, ExportFormat.Csv)]
    [InlineData("xlsx", ExportFormat.Xlsx)]
    [InlineData("EXCEL", ExportFormat.Xlsx)]
    [InlineData("csv", ExportFormat.Csv)]
    public void Format_parsing_defaults_to_csv(string? value, ExportFormat expected) => Assert.Equal(expected, TabularExport.ParseFormat(value));
}

public class ImportCsvReaderTests
{
    private static readonly ImportEntityInfo Units = ImportCatalog.Find("units")!;

    private static byte[] Utf8(string text, bool bom = false) =>
        bom ? [0xEF, 0xBB, 0xBF, .. Encoding.UTF8.GetBytes(text)] : Encoding.UTF8.GetBytes(text);

    [Fact]
    public void Reads_rows_with_header_as_row_1_case_insensitive_columns_and_bom()
    {
        var file = ImportCsvReader.Read(Utf8("code,NAME,AllowsDecimal\r\nPCS,Pieces,false\r\n,,\r\nKG, Kilogram ,true\r\n", bom: true), Units);

        Assert.Empty(file.FileErrors);
        Assert.Equal(2, file.Rows.Count);
        Assert.Equal(2, file.Rows[0].Row);
        Assert.Equal("PCS", file.Rows[0]["Code"]);
        Assert.Equal("Kilogram", file.Rows[1]["Name"]);
        Assert.Equal(4, file.Rows[1].Row);
    }

    [Fact]
    public void Semicolon_delimited_files_are_detected()
    {
        var file = ImportCsvReader.Read(Utf8("Code;Name\nBOX;Box\n"), Units);

        Assert.Empty(file.FileErrors);
        Assert.Equal("Box", Assert.Single(file.Rows)["Name"]);
    }

    [Fact]
    public void Missing_required_column_is_a_file_error()
    {
        var file = ImportCsvReader.Read(Utf8("Code,Label\nPCS,Pieces\n"), Units);

        var error = Assert.Single(file.FileErrors);
        Assert.Equal("Name", error.Column);
        Assert.Empty(file.Rows);
    }

    [Fact]
    public void Non_utf8_and_empty_files_are_rejected()
    {
        var latin1 = new byte[] { (byte)'C', (byte)'o', (byte)'d', (byte)'e', (byte)',', (byte)'N', (byte)'a', (byte)'m', (byte)'e', 10, (byte)'X', (byte)',', 0xE9, 10 };

        Assert.Contains("UTF-8", Assert.Single(ImportCsvReader.Read(latin1, Units).FileErrors).Message);
        Assert.Contains("empty", Assert.Single(ImportCsvReader.Read([], Units).FileErrors).Message);
        Assert.Contains("no data rows", Assert.Single(ImportCsvReader.Read(Utf8("Code,Name\n"), Units).FileErrors).Message);
    }

    [Theory]
    [InlineData("12.5", true, 12.5)]
    [InlineData("1,000", false, null)]
    [InlineData("", true, null)]
    [InlineData("abc", false, null)]
    public void Decimals_are_parsed_with_invariant_culture(string text, bool ok, double? expected)
    {
        Assert.Equal(ok, ImportValueParser.TryDecimal(text, out var value));
        Assert.Equal(expected is null ? null : (decimal)expected.Value, value);
    }
}
