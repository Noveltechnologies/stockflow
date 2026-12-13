using QuestPDF.Fluent;
using QuestPDF.Helpers;
using QuestPDF.Infrastructure;
using StockFlow.Application.Documents;

namespace StockFlow.Infrastructure.Documents;

/// <summary>
/// <see cref="IPdfDocumentRenderer"/> with QuestPDF (Community licence, ADR-0014). One shared A4 layout for every
/// printable document: company header, title/number/status, facts, party blocks, line table, totals, notes,
/// signature boxes, footer with "Page x of y". Stateless and thread-safe (registered as a singleton).
/// </summary>
public sealed class QuestPdfDocumentRenderer : IPdfDocumentRenderer
{
    private static readonly string Accent = Colors.Blue.Darken3;
    private static readonly string Rule = Colors.Grey.Lighten2;

    static QuestPdfDocumentRenderer()
    {
        // Licence: QuestPDF Community (free for organisations under the revenue threshold) — see docs/adr/0014-questpdf.md.
        QuestPDF.Settings.License = LicenseType.Community;
    }

    public byte[] Render(PdfDocumentModel model)
    {
        ArgumentNullException.ThrowIfNull(model);
        return Document.Create(container => container.Page(page =>
        {
            page.Size(PageSizes.A4);
            page.Margin(36);
            page.DefaultTextStyle(t => t.FontSize(9).FontColor(Colors.Grey.Darken4));
            page.Header().Element(c => Header(c, model));
            page.Content().PaddingVertical(12).Element(c => Content(c, model));
            page.Footer().Element(c => Footer(c, model));
        }))
        .WithMetadata(new DocumentMetadata { Title = $"{model.Title} {model.Number}", Author = model.CompanyName, Creator = "StockFlow" })
        .GeneratePdf();
    }

    private static void Header(IContainer container, PdfDocumentModel m) =>
        container.BorderBottom(1.5f).BorderColor(Accent).PaddingBottom(8).Row(row =>
        {
            row.RelativeItem().AlignBottom().Text(m.CompanyName).FontSize(16).SemiBold().FontColor(Accent);
            row.RelativeItem().AlignRight().Column(col =>
            {
                col.Item().AlignRight().Text(m.Title).FontSize(14).SemiBold();
                col.Item().AlignRight().Text(m.Number).FontSize(11);
                if (!string.IsNullOrWhiteSpace(m.Status)) col.Item().AlignRight().Text(m.Status).FontColor(Colors.Grey.Darken1);
            });
        });

    private static void Content(IContainer container, PdfDocumentModel m) => container.Column(col =>
    {
        col.Spacing(12);

        if (m.Facts.Count > 0)
            col.Item().Table(table =>
            {
                table.ColumnsDefinition(c => { c.ConstantColumn(120); c.RelativeColumn(); c.ConstantColumn(120); c.RelativeColumn(); });
                foreach (var fact in m.Facts)
                {
                    table.Cell().PaddingVertical(1).Text(fact.Label).FontColor(Colors.Grey.Darken1);
                    table.Cell().PaddingVertical(1).Text(fact.Value);
                }
            });

        if (m.Parties.Count > 0)
            col.Item().Row(row =>
            {
                row.Spacing(12);
                foreach (var party in m.Parties)
                    row.RelativeItem().Border(0.5f).BorderColor(Rule).Padding(6).Column(p =>
                    {
                        p.Item().Text(party.Heading).SemiBold().FontColor(Accent);
                        foreach (var line in party.Lines) p.Item().Text(line);
                    });
            });

        if (m.Table is { } t)
            col.Item().Table(table =>
            {
                table.ColumnsDefinition(c => { foreach (var column in t.Columns) c.RelativeColumn(column.RelativeWidth); });
                table.Header(h =>
                {
                    foreach (var column in t.Columns)
                        Align(h.Cell().Background(Colors.Grey.Lighten3).PaddingVertical(4).PaddingHorizontal(3), column.Align)
                            .Text(column.Header).SemiBold();
                });
                foreach (var cells in t.Rows)
                    for (var i = 0; i < t.Columns.Count; i++)
                        Align(table.Cell().BorderBottom(0.5f).BorderColor(Rule).PaddingVertical(3).PaddingHorizontal(3), t.Columns[i].Align)
                            .Text(i < cells.Count ? cells[i] : "");
            });

        if (m.Totals.Count > 0)
            col.Item().AlignRight().Width(240).Table(table =>
            {
                table.ColumnsDefinition(c => { c.RelativeColumn(); c.RelativeColumn(); });
                for (var i = 0; i < m.Totals.Count; i++)
                {
                    var last = i == m.Totals.Count - 1;
                    var label = table.Cell().PaddingVertical(2).Text(m.Totals[i].Label);
                    var value = table.Cell().PaddingVertical(2).AlignRight().Text(m.Totals[i].Value);
                    if (last) { label.SemiBold(); value.SemiBold(); }
                }
            });

        if (!string.IsNullOrWhiteSpace(m.Notes))
            col.Item().Column(n =>
            {
                n.Item().Text("Notes").SemiBold();
                n.Item().Text(m.Notes);
            });

        if (m.SignatureBoxes.Count > 0)
            col.Item().PaddingTop(24).Row(row =>
            {
                row.Spacing(24);
                foreach (var caption in m.SignatureBoxes)
                    row.RelativeItem().Column(s =>
                    {
                        s.Item().Height(36).BorderBottom(0.75f).BorderColor(Colors.Grey.Darken2);
                        s.Item().PaddingTop(3).Text(caption).FontColor(Colors.Grey.Darken1);
                    });
            });
    });

    private static void Footer(IContainer container, PdfDocumentModel m) =>
        container.BorderTop(0.5f).BorderColor(Rule).PaddingTop(4).Row(row =>
        {
            row.RelativeItem().Text(m.Footer ?? "").FontSize(7).FontColor(Colors.Grey.Darken1);
            row.ConstantItem(90).AlignRight().Text(t =>
            {
                t.DefaultTextStyle(s => s.FontSize(7).FontColor(Colors.Grey.Darken1));
                t.Span("Page ");
                t.CurrentPageNumber();
                t.Span(" of ");
                t.TotalPages();
            });
        });

    private static IContainer Align(IContainer c, PdfAlign align) => align switch
    {
        PdfAlign.Right => c.AlignRight(),
        PdfAlign.Center => c.AlignCenter(),
        _ => c.AlignLeft(),
    };
}
