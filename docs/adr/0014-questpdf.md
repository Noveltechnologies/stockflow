# ADR 0014: QuestPDF for printable documents

Status: Accepted (2026-12)

## Context
06-reports-quality-overview ("Printable documents") asks for server-side PDFs: purchase order, goods receipt note,
delivery note, and later transfer and adjustment notes. They need a company header, tables, totals, signature
boxes and page numbers. The PDFs must be produced in-process (one host, no headless browser), on Windows and in the
Linux container.

## Decision
Use **QuestPDF 2026.9.2** (fluent C# layout, bundled fonts, native Skia runtime for win-x64 and linux-x64).

- **Licence: QuestPDF Community.** It is free for individuals, non-profits, open-source projects and companies with
  annual gross revenue under USD 1M. Organisations above that threshold need a Professional or Enterprise licence
  (see questpdf.com/license). Whoever deploys StockFlow must check their tier before going to production and, if
  needed, buy a licence and change the one line below. Nothing else changes.
- The licence is set once, in the static constructor of
  `StockFlow.Infrastructure/Documents/QuestPdfDocumentRenderer` (`QuestPDF.Settings.License = LicenseType.Community`),
  so Program.cs stays untouched and the setting runs before the first document is generated.
- The package is referenced only by StockFlow.Infrastructure. The Application layer sees the abstraction
  `StockFlow.Application.Documents.IPdfDocumentRenderer` and the layout-neutral `PdfDocumentModel` (title, number,
  facts, party blocks, a line table, totals, notes, signature boxes, footer) plus `PdfFormat` helpers. The renderer
  is registered as a singleton in `AddInfrastructure`.
- Every document uses the same layout, so a new document (e.g. a transfer note) only builds a `PdfDocumentModel` in
  its service and calls `Render`.

## Consequences
- Delivery notes never contain prices or costs (the model simply has no price columns).
- Upgrades are deliberate: pin the version, run the PDF endpoint tests, record the new version here.
- PDF generation is CPU-bound and synchronous; documents are small (one to a few pages), so no queue is needed.
