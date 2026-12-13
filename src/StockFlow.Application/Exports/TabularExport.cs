using System.Globalization;
using System.Text;
using ClosedXML.Excel;
using CsvHelper;
using CsvHelper.Configuration;

namespace StockFlow.Application.Exports;

/// <summary>File format of a list or report export (UI spec: CSV and Excel where Reports.Export allows).</summary>
public enum ExportFormat { Csv, Xlsx }

/// <summary>A generated file: name, MIME type and bytes. Pages download it; controllers return it with File(...).</summary>
public sealed record ExportFile(string FileName, string ContentType, byte[] Content);

/// <summary>Kind of cell value: drives the Excel number format.</summary>
public enum ExportValueKind { Text, Quantity, Money, Price, Date, DateTime, Boolean }

/// <summary>One export column: header text and how to read the value from a row.</summary>
public sealed record ExportColumn<T>(string Header, Func<T, object?> Value, ExportValueKind Kind = ExportValueKind.Text);

/// <summary>
/// Reusable CSV / Excel writer for list exports and reports (master data lists now, R01–R12 later).
/// CSV: UTF-8 with BOM, comma separated, RFC 4180 quoting, invariant numbers. XLSX (ClosedXML, MIT): bold frozen
/// header, auto filter, number formats per <see cref="ExportValueKind"/>. Text cells starting with = + - @ are
/// prefixed with an apostrophe in CSV so spreadsheet programs do not run them as formulas (CSV injection).
/// </summary>
public static class TabularExport
{
    public const int MaxRows = 100_000;

    public const string CsvContentType = "text/csv";
    public const string XlsxContentType = "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet";

    public static ExportFormat ParseFormat(string? value) =>
        string.Equals(value, "xlsx", StringComparison.OrdinalIgnoreCase) || string.Equals(value, "excel", StringComparison.OrdinalIgnoreCase)
            ? ExportFormat.Xlsx
            : ExportFormat.Csv;

    /// <summary>Builds the file "{baseName}-{yyyyMMdd-HHmm}.csv|xlsx". <paramref name="timestamp"/> is used only for the name.</summary>
    public static ExportFile Build<T>(string baseName, ExportFormat format, IReadOnlyList<ExportColumn<T>> columns, IEnumerable<T> rows,
        DateTime? timestamp = null, string? sheetName = null)
    {
        var stamp = (timestamp ?? DateTime.UtcNow).ToString("yyyyMMdd-HHmm", CultureInfo.InvariantCulture);
        var list = rows.Take(MaxRows).ToList();
        return format == ExportFormat.Xlsx
            ? new ExportFile($"{baseName}-{stamp}.xlsx", XlsxContentType, ToXlsx(columns, list, sheetName ?? baseName))
            : new ExportFile($"{baseName}-{stamp}.csv", CsvContentType, ToCsv(columns, list));
    }

    public static byte[] ToCsv<T>(IReadOnlyList<ExportColumn<T>> columns, IEnumerable<T> rows)
    {
        using var stream = new MemoryStream();
        using (var writer = new StreamWriter(stream, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true), leaveOpen: true))
        using (var csv = new CsvWriter(writer, new CsvConfiguration(CultureInfo.InvariantCulture) { InjectionOptions = InjectionOptions.None }))
        {
            foreach (var c in columns) csv.WriteField(c.Header);
            csv.NextRecord();
            foreach (var row in rows)
            {
                foreach (var c in columns) csv.WriteField(CsvValue(c.Value(row), c.Kind));
                csv.NextRecord();
            }
        }
        return stream.ToArray();
    }

    /// <summary>A CSV of just a header row (import templates).</summary>
    public static byte[] HeaderOnlyCsv(IEnumerable<string> headers) =>
        ToCsv(headers.Select(h => new ExportColumn<object>(h, _ => null)).ToList(), Array.Empty<object>());

    public static byte[] ToXlsx<T>(IReadOnlyList<ExportColumn<T>> columns, IEnumerable<T> rows, string sheetName)
    {
        using var workbook = new XLWorkbook();
        var sheet = workbook.Worksheets.Add(SafeSheetName(sheetName));
        for (var c = 0; c < columns.Count; c++)
        {
            var cell = sheet.Cell(1, c + 1);
            cell.Value = columns[c].Header;
            cell.Style.Font.Bold = true;
        }
        var r = 2;
        foreach (var row in rows)
        {
            for (var c = 0; c < columns.Count; c++)
            {
                var cell = sheet.Cell(r, c + 1);
                var value = columns[c].Value(row);
                SetCell(cell, value, columns[c].Kind);
            }
            r++;
        }
        sheet.SheetView.FreezeRows(1);
        if (columns.Count > 0) sheet.Range(1, 1, Math.Max(1, r - 1), columns.Count).SetAutoFilter();
        sheet.Columns(1, Math.Max(1, columns.Count)).AdjustToContents(1, Math.Min(r, 500), 8, 60);
        using var stream = new MemoryStream();
        workbook.SaveAs(stream);
        return stream.ToArray();
    }

    private static void SetCell(IXLCell cell, object? value, ExportValueKind kind)
    {
        switch (value)
        {
            case null:
                return;
            case decimal d:
                cell.Value = d;
                cell.Style.NumberFormat.Format = kind switch
                {
                    ExportValueKind.Money => "#,##0.00",
                    ExportValueKind.Price => "#,##0.00##",
                    _ => "#,##0.####",
                };
                return;
            case int i:
                cell.Value = i;
                return;
            case long l:
                cell.Value = l;
                return;
            case double dbl:
                cell.Value = dbl;
                return;
            case bool b:
                cell.Value = b ? "Yes" : "No";
                return;
            case DateOnly date:
                cell.Value = date.ToDateTime(TimeOnly.MinValue);
                cell.Style.NumberFormat.Format = "d mmm yyyy";
                return;
            case DateTime dt:
                cell.Value = dt;
                cell.Style.NumberFormat.Format = kind == ExportValueKind.Date ? "d mmm yyyy" : "d mmm yyyy hh:mm";
                return;
            default:
                cell.Value = value.ToString();
                return;
        }
    }

    private static string CsvValue(object? value, ExportValueKind kind) => value switch
    {
        null => "",
        decimal d => d.ToString(kind == ExportValueKind.Money ? "0.00" : "0.####", CultureInfo.InvariantCulture),
        int or long or double => Convert.ToString(value, CultureInfo.InvariantCulture) ?? "",
        bool b => b ? "Yes" : "No",
        DateOnly date => date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
        DateTime dt => kind == ExportValueKind.Date
            ? dt.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)
            : dt.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture),
        _ => EscapeFormula(value.ToString() ?? ""),
    };

    /// <summary>Neutralises spreadsheet formulas in text (OWASP CSV injection).</summary>
    public static string EscapeFormula(string text) =>
        text.Length > 0 && text[0] is '=' or '+' or '-' or '@' or '\t' or '\r' ? "'" + text : text;

    private static string SafeSheetName(string name)
    {
        var cleaned = new string(name.Where(ch => ch is not ('[' or ']' or ':' or '*' or '?' or '/' or '\\')).ToArray());
        if (string.IsNullOrWhiteSpace(cleaned)) cleaned = "Export";
        return cleaned.Length > 31 ? cleaned[..31] : cleaned;
    }
}
