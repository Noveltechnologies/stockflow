namespace StockFlow.Application.Documents;

/// <summary>
/// Renders a printable business document (purchase order, goods receipt note, delivery note, transfer note, …) to PDF
/// bytes. The layout is shared: company header, title and number, key facts, party blocks, a line table, totals,
/// notes, signature boxes and a footer with page numbers. Implemented with QuestPDF in
/// <c>StockFlow.Infrastructure/Documents/QuestPdfDocumentRenderer</c> (ADR-0014). Build a
/// <see cref="PdfDocumentModel"/> in the document service and call <see cref="Render"/>; format values (dates,
/// quantities, money) before passing them in, with <see cref="PdfFormat"/>.
/// </summary>
public interface IPdfDocumentRenderer
{
    byte[] Render(PdfDocumentModel model);
}

/// <summary>Content of one printable document. Everything is display text; the renderer only lays it out.</summary>
public sealed record PdfDocumentModel
{
    /// <summary>Company name from Settings, printed in the header.</summary>
    public required string CompanyName { get; init; }
    /// <summary>Document title, e.g. "Purchase order".</summary>
    public required string Title { get; init; }
    /// <summary>Document number, e.g. "PO-2026-00012".</summary>
    public required string Number { get; init; }
    /// <summary>Optional status line under the number (e.g. "Approved"); null to omit.</summary>
    public string? Status { get; init; }
    /// <summary>Label/value pairs under the header (date, references, …).</summary>
    public IReadOnlyList<PdfFact> Facts { get; init; } = [];
    /// <summary>Address-style blocks side by side (Supplier, Deliver to, Ship to, …).</summary>
    public IReadOnlyList<PdfParty> Parties { get; init; } = [];
    public PdfTable? Table { get; init; }
    /// <summary>Right-aligned totals under the table; the last one is printed bold.</summary>
    public IReadOnlyList<PdfFact> Totals { get; init; } = [];
    public string? Notes { get; init; }
    /// <summary>Captions of signature boxes at the bottom (e.g. "Received by", "Date"); empty for none.</summary>
    public IReadOnlyList<string> SignatureBoxes { get; init; } = [];
    /// <summary>Footer text (left), e.g. "Generated 14 Dec 2026 10:42 by Ines Inventory".</summary>
    public string? Footer { get; init; }
}

public sealed record PdfFact(string Label, string Value);

public sealed record PdfParty(string Heading, IReadOnlyList<string> Lines);

public enum PdfAlign { Left, Right, Center }

/// <param name="RelativeWidth">Share of the table width (e.g. 1, 2, 4).</param>
public sealed record PdfColumn(string Header, float RelativeWidth = 1, PdfAlign Align = PdfAlign.Left);

public sealed record PdfTable(IReadOnlyList<PdfColumn> Columns, IReadOnlyList<IReadOnlyList<string>> Rows);

/// <summary>Invariant display formats for PDFs (same rules as the UI: quantities up to 4 decimals, money 2, prices 2–4).</summary>
public static class PdfFormat
{
    private static readonly System.Globalization.CultureInfo Culture = System.Globalization.CultureInfo.InvariantCulture;

    public static string Qty(decimal value) => value.ToString("#,##0.####", Culture);
    public static string Money(decimal value) => value.ToString("#,##0.00", Culture);
    public static string Price(decimal value) => value.ToString("#,##0.00##", Culture);
    public static string Percent(decimal value) => value.ToString("0.##", Culture) + " %";
    public static string Date(DateOnly? value) => value?.ToString("dd MMM yyyy", Culture) ?? "-";
    public static string DateTime(System.DateTime? value) => value?.ToString("dd MMM yyyy HH:mm", Culture) ?? "-";

    /// <summary>Non-empty address parts, one per line ("City Region PostalCode" joined).</summary>
    public static IReadOnlyList<string> Address(string? line1, string? line2, string? city, string? region, string? postalCode, string? country)
    {
        var cityLine = string.Join(" ", new[] { city, region, postalCode }.Where(s => !string.IsNullOrWhiteSpace(s)));
        return new[] { line1, line2, cityLine, country }.Where(s => !string.IsNullOrWhiteSpace(s)).Select(s => s!.Trim()).ToList();
    }
}
