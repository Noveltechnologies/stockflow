using QuestPDF.Fluent;
using QuestPDF.Helpers;
using QuestPDF.Infrastructure;
using StockFlow.Application.Transfers;

namespace StockFlow.Infrastructure.Documents;

/// <summary>
/// Transfer note PDF (06-reports "Transfer note"; GET /stock-transfers/{id}/pdf): transfer number, source and
/// destination, lines with requested and dispatched quantities, dispatcher, signature boxes. QuestPDF Community
/// licence. Self-contained for now; styles are to be aligned with the order PDFs.
/// </summary>
public sealed class TransferNotePdf : ITransferNoteRenderer
{
    private const string Accent = "#1F4E79";

    static TransferNotePdf()
    {
        QuestPDF.Settings.License = LicenseType.Community;
    }

    public byte[] Render(TransferNoteModel model)
    {
        ArgumentNullException.ThrowIfNull(model);
        return Document.Create(container => container.Page(page =>
        {
            page.Size(PageSizes.A4);
            page.Margin(36);
            page.DefaultTextStyle(t => t.FontSize(9.5f));

            page.Header().Column(header =>
            {
                header.Item().Row(row =>
                {
                    row.RelativeItem().Column(c =>
                    {
                        c.Item().Text(model.CompanyName).FontSize(11).SemiBold();
                        c.Item().Text("Transfer note").FontSize(18).Bold().FontColor(Accent);
                    });
                    row.ConstantItem(190).AlignRight().Column(c =>
                    {
                        c.Item().AlignRight().Text(model.TransferNumber).FontSize(14).Bold();
                        c.Item().AlignRight().Text($"Status: {model.Status}");
                        c.Item().AlignRight().Text($"Printed: {model.GeneratedOn}").FontColor(Colors.Grey.Darken1);
                    });
                });
                header.Item().PaddingTop(6).LineHorizontal(1).LineColor(Accent);
            });

            page.Content().PaddingTop(12).Column(content =>
            {
                content.Spacing(12);
                content.Item().Row(row =>
                {
                    row.RelativeItem().Element(e => Party(e, "From (source)", model.Source));
                    row.ConstantItem(16);
                    row.RelativeItem().Element(e => Party(e, "To (destination)", model.Destination));
                });

                content.Item().Table(table =>
                {
                    table.ColumnsDefinition(c =>
                    {
                        c.RelativeColumn(1.1f);
                        c.RelativeColumn(1.4f);
                        c.RelativeColumn(1.1f);
                        c.RelativeColumn(1.1f);
                    });
                    Fact(table, "Requested by", Join(model.RequestedBy, model.RequestedOn));
                    Fact(table, "Approved by", Join(model.ApprovedBy, model.ApprovedOn));
                    Fact(table, "Dispatched by", Join(model.DispatchedBy, model.DispatchedOn));
                    Fact(table, "Received by", Join(model.ReceivedBy, model.ReceivedOn));
                });

                content.Item().Table(table =>
                {
                    table.ColumnsDefinition(c =>
                    {
                        c.ConstantColumn(24);
                        c.RelativeColumn(1.3f);
                        c.RelativeColumn(3);
                        c.ConstantColumn(40);
                        c.RelativeColumn(1);
                        c.RelativeColumn(1);
                        c.RelativeColumn(1);
                    });
                    table.Header(h =>
                    {
                        foreach (var (text, right) in new[] { ("#", false), ("SKU", false), ("Product", false), ("Unit", false), ("Requested", true), ("Dispatched", true), ("Received", true) })
                        {
                            var cell = h.Cell().Background(Accent).PaddingVertical(4).PaddingHorizontal(4);
                            (right ? cell.AlignRight() : cell).Text(text).FontColor(Colors.White).SemiBold();
                        }
                    });
                    var n = 0;
                    foreach (var line in model.Lines)
                    {
                        n++;
                        var background = n % 2 == 0 ? Colors.Grey.Lighten4 : Colors.White;
                        IContainer Cell() => table.Cell().Background(background).BorderBottom(0.5f).BorderColor(Colors.Grey.Lighten2).PaddingVertical(3).PaddingHorizontal(4);
                        Cell().Text(n.ToString(System.Globalization.CultureInfo.InvariantCulture));
                        Cell().Text(line.Sku);
                        Cell().Text(line.ProductName);
                        Cell().Text(line.UnitCode);
                        Cell().AlignRight().Text(line.Requested);
                        Cell().AlignRight().Text(line.Dispatched);
                        Cell().AlignRight().Text(line.Received);
                    }
                });

                if (!string.IsNullOrWhiteSpace(model.Notes))
                    content.Item().Column(c =>
                    {
                        c.Item().Text("Notes").SemiBold();
                        c.Item().Text(model.Notes);
                    });

                content.Item().PaddingTop(18).Row(row =>
                {
                    row.RelativeItem().Element(e => SignatureBox(e, "Dispatched by", model.DispatchedBy));
                    row.ConstantItem(16);
                    row.RelativeItem().Element(e => SignatureBox(e, "Received by", model.ReceivedBy));
                });
            });

            page.Footer().AlignCenter().Text(t =>
            {
                t.Span($"{model.TransferNumber} · page ").FontColor(Colors.Grey.Darken1);
                t.CurrentPageNumber().FontColor(Colors.Grey.Darken1);
                t.Span(" of ").FontColor(Colors.Grey.Darken1);
                t.TotalPages().FontColor(Colors.Grey.Darken1);
            });
        })).GeneratePdf();
    }

    private static void Party(IContainer container, string title, TransferNoteParty party) =>
        container.Border(0.75f).BorderColor(Colors.Grey.Lighten1).Padding(8).Column(c =>
        {
            c.Item().Text(title).FontSize(8).FontColor(Colors.Grey.Darken1);
            c.Item().Text($"{party.Name} ({party.Code})").SemiBold();
            foreach (var line in party.AddressLines) c.Item().Text(line);
        });

    private static void Fact(TableDescriptor table, string label, string value)
    {
        table.Cell().PaddingVertical(2).Text(label).FontColor(Colors.Grey.Darken1);
        table.Cell().PaddingVertical(2).Text(value);
    }

    private static string Join(string? who, string? when) =>
        who is null ? "—" : when is null ? who : $"{who}, {when}";

    private static void SignatureBox(IContainer container, string title, string? name) =>
        container.Border(0.75f).BorderColor(Colors.Grey.Darken1).Height(80).Padding(8).Column(c =>
        {
            c.Item().Text(title).SemiBold();
            c.Item().Text(name is null ? "Name: ______________________" : $"Name: {name}");
            c.Item().PaddingTop(18).Text("Signature: ______________________   Date: __________");
        });
}
