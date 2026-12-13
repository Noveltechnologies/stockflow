using System.Globalization;
using System.Text;
using CsvHelper;
using CsvHelper.Configuration;
using StockFlow.Application.Common;
using StockFlow.Domain.Common;

namespace StockFlow.Application.Imports;

/// <summary>One parsed data row: its line number in the file (header = row 1) and the values by template column.</summary>
public sealed class ImportCsvRow(int row, IReadOnlyDictionary<string, string?> values)
{
    public int Row { get; } = row;

    public string? this[string column] => values.TryGetValue(column, out var v) && !string.IsNullOrWhiteSpace(v) ? v.Trim() : null;
}

/// <summary>Result of reading a CSV file: rows, or file-level errors (encoding, header, size).</summary>
public sealed record ImportCsvFile(IReadOnlyList<ImportCsvRow> Rows, IReadOnlyList<ImportRowError> FileErrors);

/// <summary>Reads an import CSV with CsvHelper: UTF-8 (BOM optional), header row, ≤ 10,000 data rows (BR-MD-10).</summary>
public static class ImportCsvReader
{
    public const int MaxRows = 10_000;
    public const int MaxBytes = 10 * 1024 * 1024;

    public static ImportCsvFile Read(byte[] content, ImportEntityInfo entity)
    {
        if (content.Length == 0) return Fail(1, null, "The file is empty.");
        if (content.Length > MaxBytes) return Fail(1, null, "The file is larger than 10 MB.");
        string text;
        try
        {
            text = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true).GetString(content);
        }
        catch (DecoderFallbackException)
        {
            return Fail(1, null, "The file must be UTF-8 encoded. Save it as \"CSV UTF-8\" and try again.");
        }
        if (text.Length > 0 && text[0] == '﻿') text = text[1..];
        if (string.IsNullOrWhiteSpace(text)) return Fail(1, null, "The file is empty.");

        var config = new CsvConfiguration(CultureInfo.InvariantCulture)
        {
            HasHeaderRecord = true,
            IgnoreBlankLines = true,
            TrimOptions = TrimOptions.Trim,
            MissingFieldFound = null,
            BadDataFound = null,
            DetectDelimiter = true,
            DetectDelimiterValues = [",", ";", "\t"],
        };
        var rows = new List<ImportCsvRow>();
        try
        {
            using var reader = new StringReader(text);
            using var csv = new CsvReader(reader, config);
            if (!csv.Read() || !csv.ReadHeader() || csv.HeaderRecord is not { Length: > 0 } header)
                return Fail(1, null, "The file has no header row.");

            var map = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            for (var i = 0; i < header.Length; i++)
            {
                var name = header[i]?.Trim() ?? "";
                var canonical = entity.Columns.FirstOrDefault(c => string.Equals(c, name, StringComparison.OrdinalIgnoreCase));
                if (canonical is not null && !map.ContainsKey(canonical)) map[canonical] = i;
            }
            var missing = entity.RequiredColumns.Where(c => !map.ContainsKey(c)).ToList();
            if (missing.Count > 0)
                return new ImportCsvFile([], missing.Select(c => new ImportRowError(1, c, $"Column {c} is missing from the header row.")).ToList());

            while (csv.Read())
            {
                if (rows.Count >= MaxRows)
                    return Fail(1, null, $"The file has more than {MaxRows:N0} rows. Split it into smaller files.");
                var values = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
                var any = false;
                foreach (var (column, index) in map)
                {
                    var value = index < csv.Parser.Count ? csv.GetField(index) : null;
                    values[column] = value;
                    any |= !string.IsNullOrWhiteSpace(value);
                }
                if (!any) continue; // a row of empty cells
                rows.Add(new ImportCsvRow(csv.Parser.Row, values));
            }
        }
        catch (CsvHelperException ex)
        {
            return Fail(ex.Context?.Parser?.Row ?? 1, null, "The file is not a valid CSV file.");
        }
        if (rows.Count == 0) return Fail(1, null, "The file has a header row but no data rows.");
        return new ImportCsvFile(rows, []);
    }

    private static ImportCsvFile Fail(int row, string? column, string message) => new([], [new ImportRowError(row, column, message)]);
}

/// <summary>Cell parsing shared by the import validators.</summary>
public static class ImportValueParser
{
    /// <summary>Invariant-culture decimal ("1234.5"); empty → null. Thousands separators are not accepted.</summary>
    public static bool TryDecimal(string? text, out decimal? value)
    {
        value = null;
        if (string.IsNullOrWhiteSpace(text)) return true;
        if (decimal.TryParse(text.Trim(), NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var d))
        {
            value = d;
            return true;
        }
        return false;
    }

    /// <summary>true/false, yes/no, y/n, 1/0 (case-insensitive); empty → false.</summary>
    public static bool TryBool(string? text, out bool value)
    {
        value = false;
        if (string.IsNullOrWhiteSpace(text)) return true;
        switch (text.Trim().ToLowerInvariant())
        {
            case "true" or "yes" or "y" or "1":
                value = true;
                return true;
            case "false" or "no" or "n" or "0":
                return true;
            default:
                return false;
        }
    }

    /// <summary>The field errors a ValidationBuilder collected (without throwing to the caller).</summary>
    public static IReadOnlyList<FieldError> Errors(ValidationBuilder builder)
    {
        try
        {
            builder.ThrowIfAny();
            return [];
        }
        catch (DomainException ex)
        {
            return ex.Errors;
        }
    }
}
