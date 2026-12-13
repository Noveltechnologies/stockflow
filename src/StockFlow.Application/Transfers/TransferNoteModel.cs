namespace StockFlow.Application.Transfers;

/// <summary>Everything the transfer note PDF shows (06-reports "Transfer note"); texts are already formatted.</summary>
public sealed record TransferNoteModel(
    string CompanyName,
    string TransferNumber,
    string Status,
    TransferNoteParty Source,
    TransferNoteParty Destination,
    string RequestedBy,
    string RequestedOn,
    string? ApprovedBy,
    string? ApprovedOn,
    string? DispatchedBy,
    string? DispatchedOn,
    string? ReceivedBy,
    string? ReceivedOn,
    string? Notes,
    IReadOnlyList<TransferNoteLine> Lines,
    string GeneratedOn);

/// <summary>A warehouse on the note: code, name and address lines.</summary>
public sealed record TransferNoteParty(string Code, string Name, IReadOnlyList<string> AddressLines);

public sealed record TransferNoteLine(string Sku, string ProductName, string UnitCode, string Requested, string Dispatched, string Received);

/// <summary>Renders the transfer note as PDF bytes. Implemented in Infrastructure (QuestPDF, Documents/TransferNotePdf).</summary>
public interface ITransferNoteRenderer
{
    byte[] Render(TransferNoteModel model);
}
