using System.Globalization;
using System.Text;
using ClosedXML.Excel;
using StockFlow.Application.Common;

namespace StockFlow.Application.Reports;

/// <summary>CSV (UTF-8 with BOM) and Excel (ClosedXML) writers for report results and lists, capped at 100,000 rows.</summary>
public static class TabularExport
{
    /// <summary>Quality target: exports up to 100,000 rows (06 "Quality targets", S-40).</summary>
    public const int MaxExportRows = 100_000;

    public const string CapMessage = "This export has more than 100,000 rows. Narrow the filters and try again.";

    /// <summary>Throws validation_failed when a full result has more rows than an export may hold.</summary>
    public static void EnsureWithinCap(int dataRowCount, int cap = MaxExportRows)
    {
        if (dataRowCount > cap) throw AppException.Validation("export", CapMessage);
    }

    public static ExportFile Write(ReportResult result, ExportFormat format, string fileNameWithoutExtension, string title, IBusinessClock clock) =>
        format == ExportFormat.Xlsx
            ? new ExportFile(Xlsx(result, title, clock), "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", fileNameWithoutExtension + ".xlsx")
            : new ExportFile(Csv(result, clock), "text/csv; charset=utf-8", fileNameWithoutExtension + ".csv");

    public static byte[] Csv(ReportResult result, IBusinessClock clock)
    {
        var sb = new StringBuilder();
        sb.AppendJoin(',', result.Columns.Select(c => Escape(c.Label))).Append("\r\n");
        foreach (var row in result.Rows)
        {
            for (var i = 0; i < result.Columns.Count; i++)
            {
                if (i > 0) sb.Append(',');
                sb.Append(Escape(FormatInvariant(result.Columns[i].Type, i < row.Values.Length ? row.Values[i] : null, clock)));
            }
            sb.Append("\r\n");
        }
        var preamble = Encoding.UTF8.GetPreamble();
        var body = Encoding.UTF8.GetBytes(sb.ToString());
        return [.. preamble, .. body];
    }

    public static byte[] Xlsx(ReportResult result, string title, IBusinessClock clock)
    {
        using var workbook = new XLWorkbook();
        var sheetName = new string(title.Where(c => !"[]:*?/\\".Contains(c)).Take(31).ToArray());
        var ws = workbook.Worksheets.Add(string.IsNullOrWhiteSpace(sheetName) ? "Report" : sheetName);
        for (var c = 0; c < result.Columns.Count; c++)
        {
            var cell = ws.Cell(1, c + 1);
            cell.Value = result.Columns[c].Label;
            cell.Style.Font.Bold = true;
        }
        var r = 2;
        foreach (var row in result.Rows)
        {
            for (var c = 0; c < result.Columns.Count; c++)
            {
                var value = c < row.Values.Length ? row.Values[c] : null;
                if (value is null) continue;
                var cell = ws.Cell(r, c + 1);
                var type = result.Columns[c].Type;
                switch (type)
                {
                    case ReportColumnType.Integer:
                        cell.Value = Convert.ToDouble(value, CultureInfo.InvariantCulture);
                        cell.Style.NumberFormat.Format = "0";
                        break;
                    case ReportColumnType.Quantity:
                        cell.Value = Convert.ToDouble(value, CultureInfo.InvariantCulture);
                        cell.Style.NumberFormat.Format = "#,##0.####";
                        break;
                    case ReportColumnType.Money:
                        cell.Value = Convert.ToDouble(value, CultureInfo.InvariantCulture);
                        cell.Style.NumberFormat.Format = "#,##0.00";
                        break;
                    case ReportColumnType.Price:
                        cell.Value = Convert.ToDouble(value, CultureInfo.InvariantCulture);
                        cell.Style.NumberFormat.Format = "#,##0.00##";
                        break;
                    case ReportColumnType.Percent:
                        cell.Value = Convert.ToDouble(value, CultureInfo.InvariantCulture);
                        cell.Style.NumberFormat.Format = "0.##";
                        break;
                    case ReportColumnType.Date when value is DateOnly d:
                        cell.Value = d.ToDateTime(TimeOnly.MinValue);
                        cell.Style.DateFormat.Format = "yyyy-mm-dd";
                        break;
                    case ReportColumnType.DateTime when value is DateTime dt:
                        cell.Value = clock.ToBusinessTime(dt);
                        cell.Style.DateFormat.Format = "yyyy-mm-dd hh:mm";
                        break;
                    default:
                        cell.Value = Convert.ToString(value, CultureInfo.InvariantCulture);
                        break;
                }
            }
            if (row.Kind != ReportRowKind.Data) ws.Row(r).Style.Font.Bold = true;
            r++;
        }
        ws.SheetView.FreezeRows(1);
        ws.Columns(1, Math.Max(1, result.Columns.Count)).AdjustToContents(1, Math.Min(r, 500));
        using var stream = new MemoryStream();
        workbook.SaveAs(stream);
        return stream.ToArray();
    }

    /// <summary>Machine-friendly text: invariant numbers, ISO dates, business-time date-times.</summary>
    public static string FormatInvariant(ReportColumnType type, object? value, IBusinessClock clock) => value switch
    {
        null => "",
        DateTime dt => clock.ToBusinessTime(dt).ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture),
        DateOnly d => d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
        decimal m when type == ReportColumnType.Money => m.ToString("0.00", CultureInfo.InvariantCulture),
        decimal q => q.ToString("0.####", CultureInfo.InvariantCulture),
        IFormattable f => f.ToString(null, CultureInfo.InvariantCulture),
        _ => value.ToString() ?? "",
    };

    private static string Escape(string value)
    {
        // Neutralise spreadsheet formulas in text cells (CSV injection).
        if (value.Length > 0 && "=+-@\t\r".Contains(value[0]) && !decimal.TryParse(value, NumberStyles.Number, CultureInfo.InvariantCulture, out _))
            value = "'" + value;
        return value.IndexOfAny([',', '"', '\r', '\n']) >= 0 ? "\"" + value.Replace("\"", "\"\"") + "\"" : value;
    }
}
